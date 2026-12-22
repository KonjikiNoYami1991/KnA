"""A real check of foo_kna on macOS (CI only): foobar2000 for Mac has loaded it; KnA's protocol through its socket.
usage: smoke_mac.py <folder for the test files>"""
import json, math, os, pwd, re, socket, struct, sys, time, wave

work = sys.argv[1]
user = re.sub(r"[^A-Za-z0-9]", "_", pwd.getpwuid(os.geteuid()).pw_name)
path = os.path.join(os.environ.get("TMPDIR", "/tmp/"), "CoreFxPipe_kna-foobar2000-" + user)


def connect(seconds=2):
    end = time.time() + seconds
    while True:
        s = socket.socket(socket.AF_UNIX)
        try:
            s.connect(path)
            return s.makefile("rwb")
        except OSError as e:
            s.close()
            if time.time() > end:
                raise SystemExit(f"foo_kna did not answer on {path}: {e}")
            time.sleep(1)


def ask(request, seconds=2):
    f = connect(seconds)
    f.write((json.dumps(request) + "\n").encode())
    f.flush()
    line = f.readline().decode()
    print(request["op"], "->", line.strip())
    return json.loads(line), f


def check(ok, what):
    if not ok:
        raise SystemExit("FAILED: " + what)


wav = os.path.join(work, "sine.wav")
n = 44100
expected = [round(math.sin(i * 2 * math.pi * 440 / n) * 16000) for i in range(n)]
with wave.open(wav, "wb") as w:
    w.setparams((2, 2, n, 0, "NONE", ""))
    w.writeframes(b"".join(struct.pack("<hh", v, -v) for v in expected))

hello, _ = ask({"op": "hello", "v": 1}, 60)
check(hello["ok"], "hello")
for dsp in (None, "playback"):
    request = {"op": "decode", "v": 1, "path": wav, "subsong": 0}
    if dsp:
        request["dsp"] = dsp
    h, f = ask(request)
    check(h["ok"] and (h["rate"], h["channels"], h["bits"]) == (n, 2, 16), "header")
    data = b""
    while (size := struct.unpack("<i", f.read(4))[0]) != 0:
        data += f.read(size)
    check(json.loads(f.readline())["ok"], "trailer")
    got = [round(x * 32768) for x in struct.unpack(f"<{len(data) // 4}f", data)]
    check(got == [x for v in expected for x in (v, -v)], f"samples (dsp {dsp})")
    print("frames:", len(got) // 2, "identical")
check(not ask({"op": "decode", "v": 1, "path": wav, "subsong": 0, "dsp": "No such preset"})[0]["ok"], "unknown preset")

title = 'Perché "no" ♫'
r, _ = ask({"op": "settags", "v": 1, "path": wav, "subsong": 0, "meta": {"TITLE": [title], "ARTIST": ["A", "B"], "TRACKNUMBER": ["3"]}})
r, _ = ask({"op": "tags", "v": 1, "path": wav, "subsong": 0})
tags = {k.upper(): v for k, v in r["meta"].items()}
check(tags["TITLE"] == [title] and tags["ARTIST"] == ["A", "B"] and tags["TRACKNUMBER"] == ["3"], "tags")
r, _ = ask({"op": "settags", "v": 1, "path": wav, "subsong": 0, "meta": {"ARTIST": []}})
tags = {k.upper(): v for k, v in r["meta"].items()}
check("ARTIST" not in tags and tags["TITLE"] == [title] and abs(r["length"] - 1) < 0.01, "removing a field")
print("foo_kna works in foobar2000 for Mac.")
