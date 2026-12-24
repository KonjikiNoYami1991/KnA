// foo_kna: KnA's companion component for the user's own foobar2000 (KnA, point 7).
// It decodes any file foobar2000 can play, through the user's input components, and streams it to KnA over a local
// named pipe. Protocol: docs/foo_kna-protocol.md in KnA's repository. Built against the foobar2000 SDK (BSD-style
// licence, sdk-license.txt); the SDK is downloaded by the build, never committed.
#include <SDK/foobar2000.h>

#include "platform.h"

#include <atomic>
#include <chrono>
#include <cstdint>
#include <cstring>
#include <future>
#include <map>
#include <memory>
#include <mutex>
#include <set>
#include <stdexcept>
#include <string>
#include <thread>
#include <vector>

#define KNA_COMPONENT_VERSION "1.4.0"

DECLARE_COMPONENT_VERSION("KnA companion", KNA_COMPONENT_VERSION,
    "Lets KnA (https://github.com/KonjikiNoYami1991/KnA) decode files and write tags through foobar2000's own input components.\n"
    "It only answers KnA running as the same user on this computer.");
#ifdef _WIN32
VALIDATE_COMPONENT_FILENAME("foo_kna.dll");
#endif

namespace {

#if defined(_M_ARM64EC)
constexpr const char* kArch = "arm64ec";
#elif defined(_M_X64)
constexpr const char* kArch = "x64";
#elif defined(_M_IX86)
constexpr const char* kArch = "x86";
#elif defined(__APPLE__) && defined(__arm64__)
constexpr const char* kArch = "macos-arm64";
#elif defined(__APPLE__)
constexpr const char* kArch = "macos-x64";
#else
constexpr const char* kArch = "unknown";
#endif

using platform::Conn;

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

void WriteAll(Conn h, const void* data, size_t size) {
    auto p = static_cast<const char*>(data);
    while (size > 0) {
        const size_t done = platform::WriteSome(h, p, size > (1u << 20) ? (1u << 20) : size);
        if (done == 0) throw PipeGone();
        p += done; size -= done;
    }
}

void WriteLine(Conn h, const std::string& line) {
    std::string l = line + "\n";
    WriteAll(h, l.data(), l.size());
}

bool ReadLine(Conn h, std::string& line) {
    line.clear();
    char c;
    for (;;) {
        if (platform::ReadSome(h, &c, 1) == 0) return false;
        if (c == '\n') return true;
        if (line.size() > (1u << 20)) return false;
        line += c;
    }
}

std::string Error(const char* why) { return std::string("{\"ok\":false,\"error\":\"") + Escape(why) + "\"}"; }

// ------------------------------------------------------------------ the server

// created in on_init: its constructor asks foobar2000 for a service, which does not exist while the DLL loads
abort_callback_impl* g_abort = nullptr;
std::atomic<bool> g_quit{ false };
std::atomic<int> g_active{ 0 };
std::mutex g_lock;
std::set<Conn> g_pipes;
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

std::vector<unsigned char> Base64(const std::string& text) {
    static const std::string kDigits = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    std::vector<unsigned char> out;
    unsigned value = 0;
    int bits = 0;
    for (char c : text) {
        if (c == '=') break;
        const auto digit = kDigits.find(c);
        if (digit == std::string::npos) throw std::runtime_error("bad DSP chain");
        value = (value << 6 | static_cast<unsigned>(digit)) & 0xFFFFFF;
        bits += 6;
        if (bits >= 8) { bits -= 8; out.push_back(static_cast<unsigned char>(value >> bits & 0xFF)); }
    }
    return out;
}

// "playback": the chain playback uses now; "chain:<base64>": the chain itself, as foobar2000's converter presets store it
// (dsp_chain_config::contents_to_stream); any other name: the DSP preset with that name.
void DspChain(const std::string& which, dsp_chain_config_impl& out) {
    if (which.compare(0, 6, "chain:") == 0) {
        const auto data = Base64(which.substr(6));
        stream_reader_memblock_ref reader(data.data(), data.size());
        out.contents_from_stream(&reader, *g_abort);
        for (t_size i = 0; i < out.get_count(); ++i) {   // foobar2000 would skip a missing one without a word
            dsp_entry::ptr entry;
            if (!dsp_entry::g_get_interface(entry, out.get_item(i).get_owner()))
                throw std::runtime_error("a DSP of this chain is not installed in foobar2000");
        }
        return;
    }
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
void Tags(Conn pipe, const std::string& request, bool write) {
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

void Decode(Conn pipe, const std::string& request) {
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
                header += std::string(",\"lossless\":") + (encoding && stricmp_utf8(encoding, "lossy") == 0 ? "false" : "true");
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

void Serve(Conn pipe) {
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
    platform::Finish(pipe);
    {
        std::lock_guard<std::mutex> g(g_lock);
        g_pipes.erase(pipe);
    }
    platform::CloseConn(pipe);
    --g_active;
}

void Listen() {
    while (!g_quit) {
        Conn pipe = platform::Accept();
        if (g_quit) { if (pipe != platform::kNone) platform::CloseConn(pipe); break; }
        if (pipe == platform::kNone) { std::this_thread::sleep_for(std::chrono::milliseconds(200)); continue; }
        {
            std::lock_guard<std::mutex> g(g_lock);
            g_pipes.insert(pipe);
        }
        ++g_active;
        std::thread(Serve, pipe).detach();
    }
    platform::StopListening();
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
        platform::Wake();   // the listener waits for a connection
        if (g_listener.joinable()) g_listener.join();
        {
            std::lock_guard<std::mutex> g(g_lock);
            for (Conn h : g_pipes) platform::Cancel(h);
        }
        for (int i = 0; i < 100 && g_active > 0; ++i) std::this_thread::sleep_for(std::chrono::milliseconds(50));
    }
};

FB2K_SERVICE_FACTORY(kna_initquit);

// ------------------------------------------------------------------ "Send to KnA" (context menu)

// A text file KnA wrote next to the component, without a BOM.
std::string SideText(const char* suffix) {
    std::string text = platform::SideFile(suffix);
    if (text.size() >= 3 && static_cast<unsigned char>(text[0]) == 0xEF) text = text.substr(3);
    return text;
}

// KnA's desktop program, or "" when it is not known (or gone).
std::string KnaProgram() {
    std::string path = SideText(".txt");
    while (!path.empty() && (path.back() == '\n' || path.back() == '\r' || path.back() == ' ')) path.pop_back();
    return !path.empty() && platform::Exists(path) ? path : std::string();
}

struct Destination { std::string id, name; };

// KnA's music destinations ("id<TAB>name" lines), read once: the menu's items stay the same while foobar2000 runs.
const std::vector<Destination>& Destinations() {
    static const std::vector<Destination> all = [] {
        std::vector<Destination> out;
        const std::string text = SideText("-menu.txt");
        for (size_t at = 0; at < text.size();) {
            size_t end = text.find('\n', at);
            if (end == std::string::npos) end = text.size();
            std::string line = text.substr(at, end - at);
            at = end + 1;
            if (!line.empty() && line.back() == '\r') line.pop_back();
            const size_t tab = line.find('\t');
            if (tab != std::string::npos && tab > 0 && tab + 1 < line.size()) out.push_back({ line.substr(0, tab), line.substr(tab + 1) });
        }
        return out;
    }();
    return all;
}

// The same id gives the same GUID at every start: keyboard shortcuts and toolbar buttons keep working (FNV-1a, twice).
GUID GuidOf(const std::string& id) {
    uint64_t h[2] = { 0xcbf29ce484222325ull, 0x9e3779b97f4a7c15ull };
    for (auto& x : h)
        for (unsigned char c : "kna-destination:" + id) { x ^= c; x *= 0x100000001b3ull; }
    GUID g{};
    static_assert(sizeof g == sizeof h, "a GUID is 16 bytes");
    memcpy(&g, h, sizeof g);
    return g;
}

// Starts KnA with the files. "--music=<destination>" first ("" = KnA's own music settings); after a file played as
// several tracks (a CUE sheet, an image with one inside), "--tracks=1,3": those that were selected.
void SendToKna(const std::string& destination, metadb_handle_list_cref data) {
    const std::string exe = KnaProgram();
    if (exe.empty()) {
        popup_message::g_show("KnA's desktop program was not found. Install foo_kna again from KnA (Settings -> foobar2000) "
            "on this computer, so the component knows where KnA is.", "KnA");
        return;
    }
    std::vector<std::string> order;
    std::map<std::string, std::set<t_uint32>> files;
    size_t skipped = 0;
    for (t_size i = 0; i < data.get_count(); ++i) {
        std::string path = data[i]->get_path();
        if (path.rfind("file://", 0) != 0) { ++skipped; continue; }   // archives, streams: KnA cannot read them
        path = path.substr(7);
        if (files.find(path) == files.end()) order.push_back(path);
        files[path].insert(data[i]->get_subsong_index());
    }
    const std::string first = "--music=" + destination;
    std::vector<std::string> args{ first };
    size_t length = first.size() + 3;
    bool started = true;
    for (auto& path : order) {
        std::string tracks;
        const auto& picked = files[path];
        if (picked.size() > 1 || *picked.begin() != 0)
            for (t_uint32 n : picked) tracks += (tracks.empty() ? "--tracks=" : ",") + std::to_string(n);
        const size_t size = path.size() + 3 + (tracks.empty() ? 0 : tracks.size() + 3);
        if (length + size > platform::kMaxArguments && args.size() > 1) {
            started = platform::Launch(exe, args) && started;
            args = { first };
            length = first.size() + 3;
        }
        args.push_back(path);
        if (!tracks.empty()) args.push_back(tracks);
        length += size;
    }
    if (args.size() > 1) started = platform::Launch(exe, args) && started;
    if (!started) popup_message::g_show("KnA could not be started.", "KnA");
    if (skipped > 0)
        popup_message::g_show((std::to_string(skipped) + " item(s) are not plain files (archives, streams…) and were not sent to KnA.").c_str(), "KnA");
}

// {3C9E1F52-8B47-4D6A-9E21-5A7F0C4B8D13}
constexpr GUID kSendGuid = { 0x3c9e1f52, 0x8b47, 0x4d6a, { 0x9e, 0x21, 0x5a, 0x7f, 0x0c, 0x4b, 0x8d, 0x13 } };
// {A1D4C7E0-52B3-4F68-8C19-3E7B60D92F45}
constexpr GUID kSendForGroup = { 0xa1d4c7e0, 0x52b3, 0x4f68, { 0x8c, 0x19, 0x3e, 0x7b, 0x60, 0xd9, 0x2f, 0x45 } };

class kna_send : public contextmenu_item_simple {
public:
    GUID get_parent() override { return contextmenu_groups::root; }
    unsigned get_num_items() override { return 1; }
    void get_item_name(unsigned, pfc::string_base& out) override { out = "Send to KnA"; }
    GUID get_item_guid(unsigned) override { return kSendGuid; }
    bool get_item_description(unsigned, pfc::string_base& out) override {
        out = "Converts the selected tracks with KnA (its music settings).";
        return true;
    }
    void context_command(unsigned, metadb_handle_list_cref data, const GUID&) override { SendToKna("", data); }
};

// "Send to KnA for" > phone, car stereo, archive...: KnA's quick destinations.
class kna_send_for : public contextmenu_item_simple {
public:
    GUID get_parent() override { return kSendForGroup; }
    unsigned get_num_items() override { return static_cast<unsigned>(Destinations().size()); }
    void get_item_name(unsigned i, pfc::string_base& out) override { out = Destinations()[i].name.c_str(); }
    GUID get_item_guid(unsigned i) override { return GuidOf(Destinations()[i].id); }
    bool get_item_description(unsigned i, pfc::string_base& out) override {
        out = ("Converts the selected tracks with KnA for: " + Destinations()[i].name).c_str();
        return true;
    }
    void context_command(unsigned i, metadb_handle_list_cref data, const GUID&) override { SendToKna(Destinations()[i].id, data); }
};

contextmenu_group_popup_factory g_send_for_group(kSendForGroup, contextmenu_groups::root, "Send to KnA for");
FB2K_SERVICE_FACTORY(kna_send);
FB2K_SERVICE_FACTORY(kna_send_for);

}  // namespace
