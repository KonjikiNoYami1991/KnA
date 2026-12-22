#pragma once
// What foo_kna needs from the system: the local connection KnA uses, and starting KnA's program.
// Windows: a named pipe. macOS: the Unix socket .NET's NamedPipeClientStream opens for a pipe name
// ("CoreFxPipe_<name>" in the user's temporary folder: PipeStream.Unix.cs in dotnet/runtime).
#include <cstdint>
#include <cstdlib>
#include <string>
#include <vector>

#ifdef _WIN32
#include <windows.h>
#else
#include <dlfcn.h>
#include <pwd.h>
#include <spawn.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/un.h>
#include <sys/wait.h>
#include <unistd.h>
#include <cerrno>
#include <cstring>
#include <thread>
extern char** environ;
#endif

namespace platform {

#ifdef _WIN32

using Conn = HANDLE;
inline const Conn kNone = INVALID_HANDLE_VALUE;

inline size_t ReadSome(Conn h, void* data, size_t size) {
    DWORD got = 0;
    return ReadFile(h, data, static_cast<DWORD>(size), &got, nullptr) ? got : 0;
}

inline size_t WriteSome(Conn h, const void* data, size_t size) {
    DWORD done = 0;
    return WriteFile(h, data, static_cast<DWORD>(size), &done, nullptr) ? done : 0;
}

// Waits until KnA has read everything, then disconnects; CloseConn frees the handle.
inline void Finish(Conn h) { FlushFileBuffers(h); DisconnectNamedPipe(h); }
inline void CloseConn(Conn h) { CloseHandle(h); }
inline void Cancel(Conn h) { CancelIoEx(h, nullptr); }

inline std::wstring PipeName() {
    std::wstring name = L"\\\\.\\pipe\\kna-foobar2000-";
    wchar_t user[257];
    DWORD n = 257;
    if (GetUserNameW(user, &n))
        for (DWORD i = 0; i + 1 < n; ++i) {
            wchar_t c = user[i];
            bool keep = (c >= L'a' && c <= L'z') || (c >= L'A' && c <= L'Z') || (c >= L'0' && c <= L'9');
            name += keep ? c : L'_';
        }
    return name;
}

// The next connection from KnA, or kNone (try again after a moment).
inline Conn Accept() {
    HANDLE pipe = CreateNamedPipeW(PipeName().c_str(), PIPE_ACCESS_DUPLEX,
        PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
        PIPE_UNLIMITED_INSTANCES, 1 << 20, 4096, 0, nullptr);
    if (pipe == INVALID_HANDLE_VALUE) return kNone;
    if (ConnectNamedPipe(pipe, nullptr) || GetLastError() == ERROR_PIPE_CONNECTED) return pipe;
    CloseHandle(pipe);
    return kNone;
}

// Makes a blocked Accept return.
inline void Wake() {
    HANDLE wake = CreateFileW(PipeName().c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
    if (wake != INVALID_HANDLE_VALUE) CloseHandle(wake);
}

inline void StopListening() {}

inline std::wstring Wide(const char* utf8) {
    int n = MultiByteToWideChar(CP_UTF8, 0, utf8, -1, nullptr, 0);
    std::wstring w(n > 0 ? n - 1 : 0, L'\0');
    if (n > 1) MultiByteToWideChar(CP_UTF8, 0, utf8, -1, w.data(), n);
    return w;
}

// The text of "kna<suffix>" next to this component (".txt", "-menu.txt"), written by KnA.
inline std::string SideFile(const char* suffix) {
    static const int here = 0;
    HMODULE self = nullptr;
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCWSTR>(&here), &self)) return {};
    wchar_t dll[MAX_PATH * 4];
    DWORD n = GetModuleFileNameW(self, dll, static_cast<DWORD>(std::size(dll)));
    if (n == 0 || n >= std::size(dll)) return {};
    std::wstring txt(dll, n);
    txt = txt.substr(0, txt.find_last_of(L"\\/") + 1) + L"kna" + Wide(suffix);
    HANDLE f = CreateFileW(txt.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
    if (f == INVALID_HANDLE_VALUE) return {};
    std::string text;
    char buf[4096];
    DWORD got = 0;
    while (text.size() < (1u << 18) && ReadFile(f, buf, sizeof buf, &got, nullptr) && got > 0) text.append(buf, got);
    CloseHandle(f);
    return text;
}

inline bool Exists(const std::string& path) { return GetFileAttributesW(Wide(path.c_str()).c_str()) != INVALID_FILE_ATTRIBUTES; }

inline bool Launch(const std::string& exe, const std::vector<std::string>& args) {
    const std::wstring program = Wide(exe.c_str());
    std::wstring cmd = L"\"" + program + L"\"";
    for (auto& a : args) cmd += L" \"" + Wide(a.c_str()) + L"\"";
    STARTUPINFOW si{};
    si.cb = sizeof si;
    PROCESS_INFORMATION pi{};
    if (!CreateProcessW(program.c_str(), cmd.data(), nullptr, nullptr, FALSE, 0, nullptr, nullptr, &si, &pi)) return false;
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return true;
}

constexpr size_t kMaxArguments = 30000;   // characters: the command line's limit is 32767

#else

using Conn = int;
inline const Conn kNone = -1;

inline size_t ReadSome(Conn h, void* data, size_t size) {
    ssize_t n;
    do n = recv(h, data, size, 0); while (n < 0 && errno == EINTR);
    return n > 0 ? static_cast<size_t>(n) : 0;
}

inline size_t WriteSome(Conn h, const void* data, size_t size) {
    ssize_t n;
    do n = send(h, data, size, 0); while (n < 0 && errno == EINTR);
    return n > 0 ? static_cast<size_t>(n) : 0;
}

inline void Finish(Conn h) { shutdown(h, SHUT_WR); }   // what was sent stays readable for KnA
inline void CloseConn(Conn h) { close(h); }
inline void Cancel(Conn h) { shutdown(h, SHUT_RDWR); }

inline std::string SocketPath() {
    std::string dir;
    if (const char* t = getenv("TMPDIR")) dir = t;   // what .NET's Path.GetTempPath reads
    if (dir.empty()) {
        char buf[1024];
        size_t n = confstr(_CS_DARWIN_USER_TEMP_DIR, buf, sizeof buf);
        dir = n > 0 && n <= sizeof buf ? buf : "/tmp/";
    }
    if (dir.back() != '/') dir += '/';
    std::string name = dir + "CoreFxPipe_kna-foobar2000-";
    if (const passwd* pw = getpwuid(geteuid()))
        for (const char* p = pw->pw_name; *p; ++p) {
            const unsigned char c = static_cast<unsigned char>(*p);
            if ((c & 0xC0) == 0x80) continue;   // the rest of one character
            name += (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ? *p : '_';
        }
    return name;
}

inline int& Listening() { static int fd = -1; return fd; }

inline bool Address(sockaddr_un& a) {
    const std::string path = SocketPath();
    a = {};
    a.sun_family = AF_UNIX;
    if (path.size() >= sizeof a.sun_path) return false;
    memcpy(a.sun_path, path.c_str(), path.size() + 1);
    return true;
}

inline Conn Accept() {
    int& fd = Listening();
    if (fd < 0) {
        sockaddr_un a;
        if (!Address(a)) return kNone;
        fd = socket(AF_UNIX, SOCK_STREAM, 0);
        if (fd < 0) return kNone;
        unlink(a.sun_path);   // left by a foobar2000 that crashed: only one runs per user
        if (bind(fd, reinterpret_cast<sockaddr*>(&a), sizeof a) != 0 || chmod(a.sun_path, S_IRUSR | S_IWUSR) != 0 || listen(fd, 16) != 0) {
            close(fd);
            fd = -1;
            return kNone;
        }
    }
    const int c = accept(fd, nullptr, nullptr);
    if (c < 0) return kNone;
    int on = 1;
    setsockopt(c, SOL_SOCKET, SO_NOSIGPIPE, &on, sizeof on);   // KnA going away must not end foobar2000
    return c;
}

inline void Wake() {
    sockaddr_un a;
    if (!Address(a)) return;
    const int s = socket(AF_UNIX, SOCK_STREAM, 0);
    if (s < 0) return;
    connect(s, reinterpret_cast<sockaddr*>(&a), sizeof a);
    close(s);
}

inline void StopListening() {
    if (Listening() < 0) return;
    close(Listening());
    Listening() = -1;
    unlink(SocketPath().c_str());
}

// "foo_kna<suffix>" in the folder that holds foo_kna.component (inside the bundle it would break its signature).
inline std::string SideFile(const char* suffix) {
    static const int here = 0;
    Dl_info info{};
    if (!dladdr(&here, &info) || !info.dli_fname) return {};
    std::string path = info.dli_fname;   // …/foo_kna.component/Contents/MacOS/foo_kna
    const size_t bundle = path.rfind("/foo_kna.component/");
    if (bundle == std::string::npos) return {};
    path = path.substr(0, bundle) + "/foo_kna" + suffix;
    FILE* f = fopen(path.c_str(), "rb");
    if (!f) return {};
    std::string text;
    char buf[4096];
    size_t got;
    while (text.size() < (1u << 18) && (got = fread(buf, 1, sizeof buf, f)) > 0) text.append(buf, got);
    fclose(f);
    return text;
}

inline bool Exists(const std::string& path) { return access(path.c_str(), F_OK) == 0; }

inline bool Launch(const std::string& exe, const std::vector<std::string>& args) {
    std::vector<char*> argv{ const_cast<char*>(exe.c_str()) };
    for (auto& a : args) argv.push_back(const_cast<char*>(a.c_str()));
    argv.push_back(nullptr);
    pid_t pid = 0;
    if (posix_spawn(&pid, exe.c_str(), nullptr, nullptr, argv.data(), environ) != 0) return false;
    std::thread([pid] { int status; waitpid(pid, &status, 0); }).detach();   // no zombie left behind
    return true;
}

constexpr size_t kMaxArguments = 200000;   // bytes: ARG_MAX is 1 MB with the environment

#endif

}  // namespace platform
