// foo_kna: KnA's companion component for the user's own foobar2000 (KnA, point 7).
// It decodes any file foobar2000 can play, through the user's input components, and streams it to KnA over a local
// named pipe. Protocol: docs/foo_kna-protocol.md in KnA's repository. Built against the foobar2000 SDK (BSD-style
// licence, sdk-license.txt); the SDK is downloaded by the build, never committed.
#include <SDK/foobar2000.h>

#include <windows.h>

#include <atomic>
#include <chrono>
#include <cstdint>
#include <cstring>
#include <mutex>
#include <set>
#include <stdexcept>
#include <string>
#include <thread>
#include <vector>

#define KNA_COMPONENT_VERSION "1.0.0"

DECLARE_COMPONENT_VERSION("KnA companion", KNA_COMPONENT_VERSION,
    "Lets KnA (https://github.com/KonjikiNoYami1991/KnA) decode files through foobar2000's own input components.\n"
    "It only answers KnA running as the same user on this computer.");
VALIDATE_COMPONENT_FILENAME("foo_kna.dll");

namespace {

#if defined(_M_ARM64EC)
constexpr const char* kArch = "arm64ec";
#elif defined(_M_X64)
constexpr const char* kArch = "x64";
#elif defined(_M_IX86)
constexpr const char* kArch = "x86";
#else
constexpr const char* kArch = "unknown";
#endif

struct PipeGone : std::runtime_error { PipeGone() : std::runtime_error("KnA closed the connection") {} };

// ------------------------------------------------------------------ JSON (only what the protocol needs)

std::string Escape(const char* s) {
    std::string out;
    for (const unsigned char* p = reinterpret_cast<const unsigned char*>(s ? s : ""); *p; ++p) {
        switch (*p) {
        case '"': out += "\\\""; break;
        case '\\': out += "\\\\"; break;
        case '\n': out += "\\n"; break;
        case '\r': out += "\\r"; break;
        case '\t': out += "\\t"; break;
        default:
            if (*p < 0x20) { char b[8]; snprintf(b, sizeof b, "\\u%04x", *p); out += b; }
            else out += static_cast<char>(*p);
        }
    }
    return out;
}

void AppendUtf8(std::string& out, uint32_t cp) {
    if (cp < 0x80) out += static_cast<char>(cp);
    else if (cp < 0x800) { out += static_cast<char>(0xC0 | (cp >> 6)); out += static_cast<char>(0x80 | (cp & 0x3F)); }
    else if (cp < 0x10000) { out += static_cast<char>(0xE0 | (cp >> 12)); out += static_cast<char>(0x80 | ((cp >> 6) & 0x3F)); out += static_cast<char>(0x80 | (cp & 0x3F)); }
    else { out += static_cast<char>(0xF0 | (cp >> 18)); out += static_cast<char>(0x80 | ((cp >> 12) & 0x3F)); out += static_cast<char>(0x80 | ((cp >> 6) & 0x3F)); out += static_cast<char>(0x80 | (cp & 0x3F)); }
}

// Finds "key": in a flat object and returns the position after the colon (and spaces), or npos.
size_t ValueAt(const std::string& j, const char* key) {
    const std::string k = std::string("\"") + key + "\"";
    for (size_t at = j.find(k); at != std::string::npos; at = j.find(k, at + 1)) {
        size_t p = at + k.size();
        while (p < j.size() && (j[p] == ' ' || j[p] == '\t')) ++p;
        if (p < j.size() && j[p] == ':') {
            ++p;
            while (p < j.size() && (j[p] == ' ' || j[p] == '\t')) ++p;
            return p;
        }
    }
    return std::string::npos;
}

uint32_t Hex4(const std::string& j, size_t p) {
    if (p + 4 > j.size()) throw std::runtime_error("bad escape");
    return static_cast<uint32_t>(std::stoul(j.substr(p, 4), nullptr, 16));
}

bool JsonString(const std::string& j, const char* key, std::string& out) {
    size_t p = ValueAt(j, key);
    if (p == std::string::npos || j[p] != '"') return false;
    out.clear();
    for (++p; p < j.size(); ++p) {
        char c = j[p];
        if (c == '"') return true;
        if (c != '\\') { out += c; continue; }
        if (++p >= j.size()) return false;
        switch (j[p]) {
        case 'n': out += '\n'; break;
        case 'r': out += '\r'; break;
        case 't': out += '\t'; break;
        case 'b': out += '\b'; break;
        case 'f': out += '\f'; break;
        case 'u': {
            uint32_t cp = Hex4(j, p + 1); p += 4;
            if (cp >= 0xD800 && cp < 0xDC00 && p + 6 < j.size() && j[p + 1] == '\\' && j[p + 2] == 'u') {
                uint32_t lo = Hex4(j, p + 3);
                if (lo >= 0xDC00 && lo < 0xE000) { cp = 0x10000 + ((cp - 0xD800) << 10) + (lo - 0xDC00); p += 6; }
            }
            AppendUtf8(out, cp);
            break;
        }
        default: out += j[p];   // \" \\ \/
        }
    }
    return false;
}

bool JsonInt(const std::string& j, const char* key, long long& out) {
    size_t p = ValueAt(j, key);
    if (p == std::string::npos) return false;
    try { out = std::stoll(j.substr(p)); return true; } catch (...) { return false; }
}

// ------------------------------------------------------------------ pipe I/O

void WriteAll(HANDLE h, const void* data, size_t size) {
    auto p = static_cast<const char*>(data);
    while (size > 0) {
        DWORD chunk = static_cast<DWORD>(size > (1u << 20) ? (1u << 20) : size), done = 0;
        if (!WriteFile(h, p, chunk, &done, nullptr) || done == 0) throw PipeGone();
        p += done; size -= done;
    }
}

void WriteLine(HANDLE h, const std::string& line) {
    std::string l = line + "\n";
    WriteAll(h, l.data(), l.size());
}

bool ReadLine(HANDLE h, std::string& line) {
    line.clear();
    char c;
    for (;;) {
        DWORD got = 0;
        if (!ReadFile(h, &c, 1, &got, nullptr) || got == 0) return false;
        if (c == '\n') return true;
        if (line.size() > (1u << 20)) return false;
        line += c;
    }
}

std::string Error(const char* why) { return std::string("{\"ok\":false,\"error\":\"") + Escape(why) + "\"}"; }

// ------------------------------------------------------------------ the server

std::wstring PipeName() {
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

// created in on_init: its constructor asks foobar2000 for a service, which does not exist while the DLL loads
abort_callback_impl* g_abort = nullptr;
std::atomic<bool> g_quit{ false };
std::atomic<int> g_active{ 0 };
std::mutex g_lock;
std::set<HANDLE> g_pipes;
std::thread g_listener;

void Decode(HANDLE pipe, const std::string& request) {
    std::string path;
    long long subsong = 0;
    if (!JsonString(request, "path", path)) { WriteLine(pipe, Error("no path")); return; }
    JsonInt(request, "subsong", subsong);
    if (path.find("://") == std::string::npos) path = "file://" + path;
    bool streaming = false;
    try {
        input_decoder::ptr dec;
        input_entry::g_open_for_decoding(dec, nullptr, path.c_str(), *g_abort);
        file_info_impl info;
        dec->get_info(static_cast<t_uint32>(subsong), info, *g_abort);
        dec->initialize(static_cast<t_uint32>(subsong), input_flag_simpledecode, *g_abort);

        audio_chunk_impl chunk;
        bool have = dec->run(chunk, *g_abort);
        unsigned rate = have ? chunk.get_sample_rate() : static_cast<unsigned>(info.info_get_int("samplerate"));
        unsigned channels = have ? chunk.get_channels() : static_cast<unsigned>(info.info_get_int("channels"));
        unsigned mask = have ? chunk.get_channel_config() : audio_chunk::g_guess_channel_config(channels);
        if (rate == 0 || channels == 0) { WriteLine(pipe, Error("no audio")); return; }

        const char* encoding = info.info_get("encoding");
        const char* extra = info.info_get("bitspersample_extra");
        std::string header = "{\"ok\":true";
        header += ",\"rate\":" + std::to_string(rate);
        header += ",\"channels\":" + std::to_string(channels);
        header += ",\"mask\":" + std::to_string(mask);
        header += ",\"bits\":" + std::to_string(info.info_get_int("bitspersample"));
        header += std::string(",\"float\":") + (extra && strstr(extra, "floating") ? "true" : "false");
        header += std::string(",\"lossless\":") + (encoding && _stricmp(encoding, "lossy") == 0 ? "false" : "true");
        char len[64];
        snprintf(len, sizeof len, "%.6f", info.get_length() > 0 ? info.get_length() : 0.0);
        header += std::string(",\"length\":") + len;
        if (const char* codec = info.info_get("codec")) header += ",\"codec\":\"" + Escape(codec) + "\"";
        header += ",\"meta\":{";
        for (t_size i = 0; i < info.meta_get_count(); ++i) {
            if (i) header += ",";
            header += "\"" + Escape(info.meta_enum_name(i)) + "\":[";
            for (t_size v = 0; v < info.meta_enum_value_count(i); ++v) {
                if (v) header += ",";
                header += "\"" + Escape(info.meta_enum_value(i, v)) + "\"";
            }
            header += "]";
        }
        header += "}}";
        WriteLine(pipe, header);
        streaming = true;

        std::vector<float> block;
        while (have) {
            if (chunk.get_sample_rate() != rate || chunk.get_channels() != channels) throw std::runtime_error("format changed");
            size_t n = chunk.get_sample_count() * channels;
            if (n > 0) {
                block.resize(n);
                const audio_sample* data = chunk.get_data();
                for (size_t i = 0; i < n; ++i) block[i] = static_cast<float>(data[i]);
                int32_t bytes = static_cast<int32_t>(n * sizeof(float));
                WriteAll(pipe, &bytes, 4);
                WriteAll(pipe, block.data(), static_cast<size_t>(bytes));
            }
            have = dec->run(chunk, *g_abort);
        }
        int32_t end = 0;
        WriteAll(pipe, &end, 4);
        WriteLine(pipe, "{\"ok\":true}");
    } catch (const PipeGone&) {
    } catch (const std::exception& e) {
        try {
            if (streaming) { int32_t end = 0; WriteAll(pipe, &end, 4); }
            WriteLine(pipe, Error(e.what()));
        } catch (...) {}
    }
}

void Serve(HANDLE pipe) {
    try {
        std::string request, op;
        if (ReadLine(pipe, request) && JsonString(request, "op", op)) {
            if (op == "hello")
                WriteLine(pipe, std::string("{\"ok\":true,\"v\":1,\"component\":\"" KNA_COMPONENT_VERSION "\",\"foobar2000\":\"")
                    + Escape(core_version_info::g_get_version_string()) + "\",\"arch\":\"" + kArch + "\"}");
            else if (op == "decode") Decode(pipe, request);
            else WriteLine(pipe, Error("unknown request"));
        }
    } catch (...) {}
    FlushFileBuffers(pipe);
    DisconnectNamedPipe(pipe);
    {
        std::lock_guard<std::mutex> g(g_lock);
        g_pipes.erase(pipe);
    }
    CloseHandle(pipe);
    --g_active;
}

void Listen() {
    const std::wstring name = PipeName();
    while (!g_quit) {
        HANDLE pipe = CreateNamedPipeW(name.c_str(), PIPE_ACCESS_DUPLEX,
            PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
            PIPE_UNLIMITED_INSTANCES, 1 << 20, 4096, 0, nullptr);
        if (pipe == INVALID_HANDLE_VALUE) { std::this_thread::sleep_for(std::chrono::seconds(1)); continue; }
        BOOL ok = ConnectNamedPipe(pipe, nullptr) ? TRUE : (GetLastError() == ERROR_PIPE_CONNECTED);
        if (!ok || g_quit) { CloseHandle(pipe); continue; }
        {
            std::lock_guard<std::mutex> g(g_lock);
            g_pipes.insert(pipe);
        }
        ++g_active;
        std::thread(Serve, pipe).detach();
    }
}

class kna_initquit : public initquit {
public:
    void on_init() override {
        g_abort = new abort_callback_impl();   // kept until the process ends: decode threads may still hold it
        g_listener = std::thread(Listen);
    }

    void on_quit() override {
        g_quit = true;
        if (g_abort) g_abort->abort();
        // wake the listener blocked in ConnectNamedPipe
        HANDLE wake = CreateFileW(PipeName().c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
        if (wake != INVALID_HANDLE_VALUE) CloseHandle(wake);
        if (g_listener.joinable()) g_listener.join();
        {
            std::lock_guard<std::mutex> g(g_lock);
            for (HANDLE h : g_pipes) CancelIoEx(h, nullptr);
        }
        for (int i = 0; i < 100 && g_active > 0; ++i) std::this_thread::sleep_for(std::chrono::milliseconds(50));
    }
};

FB2K_SERVICE_FACTORY(kna_initquit);

}  // namespace
