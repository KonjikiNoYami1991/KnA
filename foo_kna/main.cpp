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
#include <future>
#include <memory>
#include <mutex>
#include <set>
#include <stdexcept>
#include <string>
#include <thread>
#include <vector>

#define KNA_COMPONENT_VERSION "1.2.0"

DECLARE_COMPONENT_VERSION("KnA companion", KNA_COMPONENT_VERSION,
    "Lets KnA (https://github.com/KonjikiNoYami1991/KnA) decode files and write tags through foobar2000's own input components.\n"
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

// The string starting at p (its opening quote); p ends after the closing one.
bool ParseString(const std::string& j, size_t& p, std::string& out) {
    if (p >= j.size() || j[p] != '"') return false;
    out.clear();
    for (++p; p < j.size(); ++p) {
        char c = j[p];
        if (c == '"') { ++p; return true; }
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

bool JsonString(const std::string& j, const char* key, std::string& out) {
    size_t p = ValueAt(j, key);
    return p != std::string::npos && ParseString(j, p, out);
}

using Fields = std::vector<std::pair<std::string, std::vector<std::string>>>;

// "key":{"NAME":["value",...],...}: the only nested value of the protocol.
bool JsonFields(const std::string& j, const char* key, Fields& out) {
    size_t p = ValueAt(j, key);
    auto next = [&] {
        while (p < j.size() && (j[p] == ' ' || j[p] == '\t')) ++p;
        return p < j.size() ? j[p] : '\0';
    };
    auto take = [&](char c) { if (next() != c) return false; ++p; return true; };
    if (p == std::string::npos || !take('{')) return false;
    if (take('}')) return true;
    do {
        std::string name;
        next();
        if (!ParseString(j, p, name) || !take(':') || !take('[')) return false;
        std::vector<std::string> values;
        if (!take(']')) {
            do {
                std::string v;
                next();
                if (!ParseString(j, p, v)) return false;
                values.push_back(v);
            } while (take(','));
            if (!take(']')) return false;
        }
        out.emplace_back(name, values);
    } while (take(','));
    return take('}');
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

// Runs f on foobar2000's main thread (the DSP preset API is valid there only) and waits for it, at most 10 s.
template <typename F> void OnMainThread(F f) {
    auto done = std::make_shared<std::promise<void>>();
    auto future = done->get_future();
    fb2k::inMainThread([f, done] {
        try { f(); done->set_value(); } catch (...) { done->set_exception(std::current_exception()); }
    });
    if (future.wait_for(std::chrono::seconds(10)) != std::future_status::ready) throw std::runtime_error("foobar2000 is busy");
    future.get();
}

// The user's DSP presets (Preferences -> Playback -> DSP Manager), by name.
std::vector<std::string> DspPresets() {
    std::vector<std::string> names;
    OnMainThread([&] {
        auto m = dsp_config_manager_v2::get();
        for (size_t i = 0; i < m->get_preset_count(); ++i) {
            pfc::string8 n;
            m->get_preset_name(i, n);
            names.emplace_back(n.c_str());
        }
    });
    return names;
}

// "playback": the chain playback uses now; any other name: the DSP preset with that name.
void DspChain(const std::string& which, dsp_chain_config_impl& out) {
    bool found = false;
    OnMainThread([&] {
        auto m = dsp_config_manager_v2::get();
        if (which == "playback") { m->get_core_settings(out); found = true; return; }
        for (size_t i = 0; i < m->get_preset_count(); ++i) {
            pfc::string8 n;
            m->get_preset_name(i, n);
            if (which == n.c_str()) { m->get_preset_data(i, out); found = true; return; }
        }
    });
    if (!found) throw std::runtime_error(("no DSP preset named \"" + which + "\"").c_str());
}

// "meta":{...}: every field with all its values.
std::string MetaJson(const file_info& info) {
    std::string out = "\"meta\":{";
    for (t_size i = 0; i < info.meta_get_count(); ++i) {
        if (i) out += ",";
        out += "\"" + Escape(info.meta_enum_name(i)) + "\":[";
        for (t_size v = 0; v < info.meta_enum_value_count(i); ++v) {
            if (v) out += ",";
            out += "\"" + Escape(info.meta_enum_value(i, v)) + "\"";
        }
        out += "]";
    }
    return out + "}";
}

std::string TagsAnswer(const char* path, t_uint32 subsong) {
    input_info_reader::ptr reader;
    input_entry::g_open_for_info_read(reader, nullptr, path, *g_abort);
    file_info_impl info;
    reader->get_info(subsong, info, *g_abort);
    char len[64];
    snprintf(len, sizeof len, "%.6f", info.get_length() > 0 ? info.get_length() : 0.0);
    return std::string("{\"ok\":true,\"length\":") + len + "," + MetaJson(info) + "}";
}

// "tags" reads a file's fields, "settags" changes the ones named (no values: removed) and answers what the file has then.
void Tags(HANDLE pipe, const std::string& request, bool write) {
    std::string path;
    long long subsong = 0;
    if (!JsonString(request, "path", path)) { WriteLine(pipe, Error("no path")); return; }
    JsonInt(request, "subsong", subsong);
    if (path.find("://") == std::string::npos) path = "file://" + path;
    const t_uint32 index = static_cast<t_uint32>(subsong);
    std::string answer;
    try {
        if (write) {
            Fields fields;
            if (!JsonFields(request, "meta", fields)) { WriteLine(pipe, Error("no meta")); return; }
            input_info_writer::ptr writer;
            input_entry::g_open_for_info_write(writer, nullptr, path.c_str(), *g_abort);
            file_info_impl info;
            writer->get_info(index, info, *g_abort);
            for (auto& f : fields) {
                info.meta_remove_field(f.first.c_str());
                for (auto& v : f.second) info.meta_add(f.first.c_str(), v.c_str());
            }
            writer->set_info(index, info, *g_abort);
            writer->commit(*g_abort);
        }
        answer = TagsAnswer(path.c_str(), index);
    } catch (const std::exception& e) { answer = Error(e.what()); }
    WriteLine(pipe, answer);
}

void Decode(HANDLE pipe, const std::string& request) {
    std::string path, dspName;
    long long subsong = 0;
    if (!JsonString(request, "path", path)) { WriteLine(pipe, Error("no path")); return; }
    JsonInt(request, "subsong", subsong);
    JsonString(request, "dsp", dspName);
    if (path.find("://") == std::string::npos) path = "file://" + path;
    bool streaming = false;
    try {
        input_decoder::ptr dec;
        input_entry::g_open_for_decoding(dec, nullptr, path.c_str(), *g_abort);
        file_info_impl info;
        dec->get_info(static_cast<t_uint32>(subsong), info, *g_abort);
        dec->initialize(static_cast<t_uint32>(subsong), input_flag_simpledecode, *g_abort);

        std::unique_ptr<dsp_manager> dsp;
        metadb_handle_ptr track;
        if (!dspName.empty()) {
            dsp_chain_config_impl chain;
            DspChain(dspName, chain);
            dsp = std::make_unique<dsp_manager>();
            dsp->set_config(chain);
            playable_location_impl loc(path.c_str(), static_cast<t_uint32>(subsong));
            metadb::get()->handle_create(track, loc);
        }

        unsigned rate = 0, channels = 0;
        std::vector<float> block;
        // Sends one chunk; the header goes before the first (after the DSP, whose output format is what KnA gets).
        auto emit = [&](const audio_chunk& c) {
            if (c.get_sample_count() == 0) return;
            if (!streaming) {
                rate = c.get_sample_rate();
                channels = c.get_channels();
                const char* encoding = info.info_get("encoding");
                const char* extra = info.info_get("bitspersample_extra");
                std::string header = "{\"ok\":true";
                header += ",\"rate\":" + std::to_string(rate);
                header += ",\"channels\":" + std::to_string(channels);
                header += ",\"mask\":" + std::to_string(c.get_channel_config());
                header += ",\"bits\":" + std::to_string(info.info_get_int("bitspersample"));
                header += std::string(",\"float\":") + (extra && strstr(extra, "floating") ? "true" : "false");
                header += std::string(",\"lossless\":") + (encoding && _stricmp(encoding, "lossy") == 0 ? "false" : "true");
                char len[64];
                snprintf(len, sizeof len, "%.6f", info.get_length() > 0 ? info.get_length() : 0.0);
                header += std::string(",\"length\":") + len;
                if (const char* codec = info.info_get("codec")) header += ",\"codec\":\"" + Escape(codec) + "\"";
                if (dsp) header += ",\"dsp\":\"" + Escape(dspName.c_str()) + "\"";
                header += "," + MetaJson(info) + "}";
                WriteLine(pipe, header);
                streaming = true;
            }
            if (c.get_sample_rate() != rate || c.get_channels() != channels) throw std::runtime_error("format changed");
            size_t n = c.get_sample_count() * channels;
            block.resize(n);
            const audio_sample* data = c.get_data();
            for (size_t i = 0; i < n; ++i) block[i] = static_cast<float>(data[i]);
            int32_t bytes = static_cast<int32_t>(n * sizeof(float));
            WriteAll(pipe, &bytes, 4);
            WriteAll(pipe, block.data(), static_cast<size_t>(bytes));
        };

        audio_chunk_impl chunk;
        dsp_chunk_list_impl list;
        while (dec->run(chunk, *g_abort)) {
            if (!dsp) { emit(chunk); continue; }
            list.remove_all();
            list.add_chunk(&chunk);
            dsp->run(&list, track, 0, *g_abort);
            for (t_size i = 0; i < list.get_count(); ++i) emit(*list.get_item(i));
        }
        if (dsp) {   // what the DSPs still hold (resamplers, delays)
            list.remove_all();
            dsp->run(&list, track, dsp::END_OF_TRACK | dsp::FLUSH, *g_abort);
            for (t_size i = 0; i < list.get_count(); ++i) emit(*list.get_item(i));
        }
        if (!streaming) { WriteLine(pipe, Error("no audio")); return; }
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
            {
                std::string presets;
                try { for (auto& n : DspPresets()) presets += (presets.empty() ? "\"" : ",\"") + Escape(n.c_str()) + "\""; } catch (...) {}
                WriteLine(pipe, std::string("{\"ok\":true,\"v\":1,\"component\":\"" KNA_COMPONENT_VERSION "\",\"foobar2000\":\"")
                    + Escape(core_version_info::g_get_version_string()) + "\",\"arch\":\"" + kArch + "\",\"dspPresets\":[" + presets + "]}");
            }
            else if (op == "decode") Decode(pipe, request);
            else if (op == "tags" || op == "settags") Tags(pipe, request, op == "settags");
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

// ------------------------------------------------------------------ "Send to KnA" (context menu)

std::wstring Wide(const char* utf8) {
    int n = MultiByteToWideChar(CP_UTF8, 0, utf8, -1, nullptr, 0);
    std::wstring w(n > 0 ? n - 1 : 0, L'\0');
    if (n > 1) MultiByteToWideChar(CP_UTF8, 0, utf8, -1, w.data(), n);
    return w;
}

// KnA's desktop program, written by KnA next to this DLL ("kna.txt", UTF-8) when it installs the component.
std::wstring KnaProgram() {
    HMODULE self = nullptr;
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCWSTR>(&KnaProgram), &self)) return {};
    wchar_t dll[MAX_PATH * 4];
    DWORD n = GetModuleFileNameW(self, dll, static_cast<DWORD>(std::size(dll)));
    if (n == 0 || n >= std::size(dll)) return {};
    std::wstring txt(dll, n);
    txt = txt.substr(0, txt.find_last_of(L"\\/") + 1) + L"kna.txt";
    HANDLE f = CreateFileW(txt.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
    if (f == INVALID_HANDLE_VALUE) return {};
    char buf[4096];
    DWORD got = 0;
    BOOL ok = ReadFile(f, buf, sizeof buf - 1, &got, nullptr);
    CloseHandle(f);
    if (!ok) return {};
    buf[got] = 0;
    std::string path(buf);
    if (path.size() >= 3 && static_cast<unsigned char>(path[0]) == 0xEF) path = path.substr(3);   // BOM
    while (!path.empty() && (path.back() == '\n' || path.back() == '\r' || path.back() == ' ')) path.pop_back();
    std::wstring exe = Wide(path.c_str());
    return GetFileAttributesW(exe.c_str()) != INVALID_FILE_ATTRIBUTES ? exe : std::wstring();
}

bool Launch(const std::wstring& exe, const std::wstring& args) {
    std::wstring cmd = L"\"" + exe + L"\"" + args;
    STARTUPINFOW si{};
    si.cb = sizeof si;
    PROCESS_INFORMATION pi{};
    if (!CreateProcessW(exe.c_str(), cmd.data(), nullptr, nullptr, FALSE, 0, nullptr, nullptr, &si, &pi)) return false;
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return true;
}

// {3C9E1F52-8B47-4D6A-9E21-5A7F0C4B8D13}
constexpr GUID kSendGuid = { 0x3c9e1f52, 0x8b47, 0x4d6a, { 0x9e, 0x21, 0x5a, 0x7f, 0x0c, 0x4b, 0x8d, 0x13 } };

class kna_send : public contextmenu_item_simple {
public:
    GUID get_parent() override { return contextmenu_groups::root; }
    unsigned get_num_items() override { return 1; }
    void get_item_name(unsigned, pfc::string_base& out) override { out = "Send to KnA"; }
    GUID get_item_guid(unsigned) override { return kSendGuid; }
    bool get_item_description(unsigned, pfc::string_base& out) override {
        out = "Converts the selected files with KnA (its music settings).";
        return true;
    }

    void context_command(unsigned, metadb_handle_list_cref data, const GUID&) override {
        const std::wstring exe = KnaProgram();
        if (exe.empty()) {
            popup_message::g_show("KnA's desktop program was not found. Install foo_kna again from KnA (Settings -> foobar2000) "
                "on this computer, so the component knows where KnA is.", "KnA");
            return;
        }
        std::set<std::string> seen;
        std::wstring args;
        size_t skipped = 0;
        for (t_size i = 0; i < data.get_count(); ++i) {
            std::string path = data[i]->get_path();
            if (path.rfind("file://", 0) != 0) { ++skipped; continue; }   // archives, streams: KnA cannot read them
            path = path.substr(7);
            if (!seen.insert(path).second) continue;
            std::wstring quoted = L" \"" + Wide(path.c_str()) + L"\"";
            if (args.size() + quoted.size() > 30000) { Launch(exe, args); args.clear(); }   // the command line's limit
            args += quoted;
        }
        if (!args.empty() && !Launch(exe, args))
            popup_message::g_show("KnA could not be started.", "KnA");
        if (skipped > 0)
            popup_message::g_show((std::to_string(skipped) + " item(s) are not plain files (archives, streams…) and were not sent to KnA.").c_str(), "KnA");
    }
};

FB2K_SERVICE_FACTORY(kna_send);

}  // namespace
