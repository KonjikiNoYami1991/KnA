#!/usr/bin/env python3
"""
KnA's server against the real Navidrome and gonic (their own Docker images), each as it is installed: no option changed, so
Navidrome gives paths made up from the tags. Run by .github/workflows/subsonic.yml.

  python3 tests/subsonic/e2e.py <kna-server.dll> [navidrome] [gonic]
"""
import hashlib, json, os, shutil, subprocess, sys, time, traceback, urllib.error, urllib.parse, urllib.request

DLL, APPS = sys.argv[1], sys.argv[2:] or ["navidrome", "gonic"]
W = "/tmp/kna-subsonic"
IMAGE = {"navidrome": "deluan/navidrome:latest", "gonic": "sentriz/gonic:latest"}
PORT = {"navidrome": (4533, 4533), "gonic": (4747, 80)}
MOUNTS = {"navidrome": ["data", "music"], "gonic": ["data", "music", "podcasts", "cache", "playlists"]}
PASSWORD = {"navidrome": "s3cret & più", "gonic": "admin"}
KNA = "http://localhost:8585/"
failures = []
#        folder on disk, artist, album, songs (disc, track, title, file name)
ALBUMS = [("AC-DC/1980 bib", "AC/DC", "Back in Black: Deluxe?", [(1, 1, "Hells Bells", "a1.flac"), (1, 2, "Shoot to Thrill", "a2.flac"), (2, 1, "What Do You Do for Money Honey", "b1.flac")]),
          ("Musica italiana [FLAC]", "Lucio Dalla", "Com'è profondo il mare", [(1, 1, "Com'è profondo il mare", "Dalla 01.flac"), (1, 2, "Treno a vela", "Dalla 02.flac")])]


def sh(*c, check=True):
    r = subprocess.run(c, text=True, capture_output=True)
    if check and r.returncode: raise RuntimeError(f"{c}: {r.stderr[-1500:]}")
    return r.stdout


def http(method, url, body=None):
    req = urllib.request.Request(url, method=method, data=None if body is None else json.dumps(body).encode(), headers={"Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(req, timeout=120) as r: return json.loads(r.read() or b"null")
    except urllib.error.HTTPError as e: raise RuntimeError(f"{method} {url.split('?')[0]} -> {e.code} {e.read().decode()[:800]}") from None


def kna(method, path, body=None): return http(method, KNA + path, body)


def api(app, method, **args):
    """The server itself, as another client would use it."""
    q = urllib.parse.urlencode({"u": "admin", "p": "enc:" + PASSWORD[app].encode().hex(), "v": "1.16.1", "c": "test", "f": "json", **args}, doseq=True)
    r = http("GET", f"http://localhost:{PORT[app][0]}/rest/{method}?{q}")["subsonic-response"]
    if r["status"] != "ok": raise RuntimeError(f"{app} {method}: {r}")
    return r


def until(what, test, seconds=60):
    end, last = time.time() + seconds, None
    while time.time() < end:
        try:
            if r := test(): return r
        except (RuntimeError, OSError, KeyError, IndexError, StopIteration) as e: last = e
        time.sleep(1)
    raise RuntimeError(f"timed out: {what} ({last!r})")


def expect(what, ok, detail=""):
    print(("  ok    " if ok else "  FAIL  ") + what + ("" if ok else f"   {detail}"), flush=True)
    if not ok: failures.append(what)


def files(folder): return sorted(os.path.relpath(os.path.join(r, f), folder) for r, _, fs in os.walk(folder) for f in fs)
def sums(folder): return {f: hashlib.md5(open(os.path.join(folder, f), "rb").read()).hexdigest() for f in files(folder) if f.endswith(".flac")}
def tags(path):
    p = json.loads(sh("ffprobe", "-v", "error", "-show_format", "-show_streams", "-of", "json", path))
    return {k.lower(): v for k, v in {**p["format"].get("tags", {}), **p["streams"][0].get("tags", {})}.items()}


def browse(app, view, **a): return kna("GET", f"api/subsonic/{app}/browse?" + urllib.parse.urlencode({"view": view, **a}))


def finished(ids):
    kna("POST", "api/queue/start", {})
    def look():
        jobs = [j for j in kna("GET", "api/state")["jobs"] if j["id"] in ids]
        return len(jobs) == len(ids) and all(j["status"] in ("Done", "Warning", "Error", "Stopped") for j in jobs) and jobs
    return until("the jobs end", look, 120)


def said(jobs): return [(j["status"], j.get("message"), [(t.get("status"), t.get("message")) for t in (j.get("music") or {}).get("tracks", [])]) for j in jobs]


def library(folder):
    for sub, artist, album, songs in ALBUMS:
        os.makedirs(f"{folder}/{sub}")
        for i, (disc, track, title, name) in enumerate(songs):
            sh("ffmpeg", "-y", "-loglevel", "error", "-f", "lavfi", "-i", f"anoisesrc=d={4 + i}:seed={i + 7}:a=0.2", "-i", W + "/cover.png", "-map", "0", "-map", "1", "-c:v", "copy",
               "-disposition:v", "attached_pic", "-ac", "2", "-metadata", f"title={title}", "-metadata", f"artist={artist}", "-metadata", f"album_artist={artist}", "-metadata", f"album={album}",
               "-metadata", f"track={track}", "-metadata", f"disc={disc}", "-metadata", "date=1980", "-metadata", "genre=Rock", f"{folder}/{sub}/{name}")


def test(app):
    music, out = f"{W}/{app}/music", f"{W}/{app}/out"
    before = sums(music)
    until("the library is read", lambda: len(api(app, "getAlbumList2", type="newest")["albumList2"]["album"]) == 2, 90)
    account = {"id": app, "name": app, "url": f"http://localhost:{PORT[app][0]}", "user": "admin", "auth": "Password", "secret": PASSWORD[app], "writeFolder": music}
    kna("PUT", "api/subsonic", {"accounts": kna("GET", "api/subsonic")["accounts"] + [account]})
    r = kna("POST", "api/subsonic/test", {**account, "secret": None})
    print("  test:", r["message"], r.get("notes"))
    expect("the test signs in with the kept password", r["ok"], r)

    artists = browse(app, "artists")["artists"]
    expect("artists", {"AC/DC", "Lucio Dalla"} <= {a["name"] for a in artists}, artists)
    acdc = browse(app, "artist", id=next(a["id"] for a in artists if a["name"] == "AC/DC"))["albums"]
    expect("an artist's albums", [a["name"] for a in acdc] == [ALBUMS[0][2]], acdc)
    one = browse(app, "album", id=acdc[0]["id"])
    expect("an album's songs, in order", [s["title"] for s in one["songs"]] == [s[2] for s in ALBUMS[0][3]], one["songs"])
    print("  paths:", [s.get("path") for s in one["songs"]])
    found = browse(app, "search", q="Dalla")
    expect("search", any(a["name"] == ALBUMS[1][2] for a in found["albums"]) or any(a["name"] == "Lucio Dalla" for a in found["artists"]), found)
    dalla = browse(app, "artist", id=next(a["id"] for a in artists if a["name"] == "Lucio Dalla"))["albums"][0]
    treno = next(s for s in browse(app, "album", id=dalla["id"])["songs"] if s["title"] == "Treno a vela")
    api(app, "star", id=treno["id"])
    expect("starred", [s["title"] for s in browse(app, "starred")["songs"]] == ["Treno a vela"])
    api(app, "createPlaylist", name="Serata / 1", songId=[treno["id"], one["songs"][0]["id"]])
    lists = browse(app, "playlists")["playlists"]
    expect("playlists", [p["name"] for p in lists] == ["Serata / 1"], lists)

    opus = {"format": "Opus", "outputFolder": out}
    jobs = finished(kna("POST", f"api/subsonic/{app}/convert", {"kind": "album", "ids": [acdc[0]["id"]], "settings": opus})["jobs"])
    got = [f for f in files(out) if f.endswith(".opus")]
    expect("an album downloaded and converted", len(got) == 3 and all(j["status"] == "Done" for j in jobs), (got, said(jobs)))
    t = [tags(f"{out}/{f}") for f in got]
    expect("titles, album and artist kept", sorted(x.get("title") for x in t) == sorted(s[2] for s in ALBUMS[0][3]) and all(x.get("album") == ALBUMS[0][2] and x.get("artist") == "AC/DC" for x in t), t)

    jobs = finished(kna("POST", f"api/subsonic/{app}/convert", {"kind": "playlist", "ids": [lists[0]["id"]], "settings": opus})["jobs"])
    m3u = [f for f in files(out) if f.endswith(".m3u8")]
    entries = [l for l in open(f"{out}/{m3u[0]}", encoding="utf-8").read().splitlines() if l and l[0] != "#"] if m3u else []
    expect("a playlist, in its order, with its .m3u8", len(entries) == 2 and "Treno a vela" in entries[0] and all(os.path.exists(os.path.join(out, os.path.dirname(m3u[0]), e)) for e in entries), (m3u, entries, said(jobs)))

    jobs = finished(kna("POST", f"api/subsonic/{app}/convert", {"kind": "album", "ids": [acdc[0]["id"]], "settings": {"format": "Opus"}, "delivery": "WriteBack"})["jobs"])
    beside = [f for f in files(f"{music}/{ALBUMS[0][0]}") if f.endswith(".opus")]
    expect("written back next to the originals", len(beside) == 3 and all(j["status"] == "Done" for j in jobs), (files(music), said(jobs)))
    expect("the server read the new files", until("rescan", lambda: len(api(app, "getAlbum", id=acdc[0]["id"])["album"]["song"]) == 6, 60))

    rule = {"id": "rule-" + app, "name": "Opus " + app, "accountId": app, "enabled": True, "includeExisting": True, "formats": ["flac"], "artist": "dalla", "delivery": "WriteBack", "destinationId": "phone"}
    dry = kna("POST", "api/subsonic/rules/dryrun", rule)
    expect("a rule's dry run", [a["name"] for a in dry["albums"]] == [ALBUMS[1][2]], dry)
    kna("PUT", "api/subsonic/rules", {"rules": kna("GET", "api/subsonic/rules")["rules"] + [rule]})
    kna("POST", f"api/subsonic/rules/{rule['id']}/run", {})
    until("the rule's album", lambda: len([f for f in files(f"{music}/{ALBUMS[1][0]}") if not f.endswith(".flac")]) == 2, 90)
    n = len(kna("GET", "api/state")["jobs"])
    time.sleep(8)
    again = kna("POST", f"api/subsonic/rules/{rule['id']}/run", {})
    expect("the rule does not do it twice", again["queued"] == 0 and len(kna("GET", "api/state")["jobs"]) == n, again)
    expect("the originals are untouched", sums(music) == before, files(music))
    expect("no temporary files left", all(f.endswith((".flac", ".opus", ".m4a", ".mp3")) for f in files(music)), files(music))


def main():
    shutil.rmtree(W, ignore_errors=True)
    os.makedirs(W)
    sh("ffmpeg", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=s=300x300", "-frames:v", "1", W + "/cover.png")
    for a in APPS:
        for d in MOUNTS[a] + ["out"]: os.makedirs(f"{W}/{a}/{d}")
        library(f"{W}/{a}/music")
        until("the image of " + a, lambda: sh("docker", "pull", "-q", IMAGE[a]) or True, 180)
        sh("docker", "run", "-d", "--name", "kna-e2e-" + a, "--user", f"{os.getuid()}:{os.getgid()}" if a == "navidrome" else "0:0", "-p", "{}:{}".format(*PORT[a]),
           *[x for d in MOUNTS[a] for x in ("-v", f"{W}/{a}/{d}:/{d}" + (":ro" if d == "music" else ""))], IMAGE[a])
    out = open(W + "/kna.log", "w")
    server = subprocess.Popen(["dotnet", DLL], stdout=out, stderr=out, env={**os.environ, "KNA_AUTH": "off", "KNA_URLS": "http://0.0.0.0:8585", "KNA_DATA_DIR": W + "/kna",
                                                                          "KNA_MEDIA_ROOTS": ";".join(f"{W}/{a}/{d}" for a in APPS for d in ("music", "out"))})
    try:
        until("KnA", lambda: kna("GET", "api/state"), 60)
        for a in APPS:
            print(f"\n=== {a}", flush=True)
            try:
                if a == "navidrome": until("the first user", lambda: http("POST", "http://localhost:4533/auth/createAdmin", {"username": "admin", "password": PASSWORD[a]}), 60)
                v = until(a, lambda: api(a, "ping"), 60)
                print("  version", v.get("serverVersion"))
                if a == "gonic": api(a, "startScan")
                test(a)
            except Exception as e:
                traceback.print_exc(file=sys.stdout)
                expect(f"{a}: {e!r}", False)
                print(sh("docker", "logs", "--tail", "40", "kna-e2e-" + a, check=False))
        text = open(W + "/kna.log").read()
        expect("no password in KnA's output", PASSWORD["navidrome"] not in text and "&t=" not in text)
        crash = [os.path.join(r, f) for r, _, fs in os.walk(W + "/kna") for f in fs if f.startswith("crash-")]
        expect("no crash logs", not crash, [open(f).read()[:1500] for f in crash])
        expect("no downloads left behind", not (d := [f for f in files(W + "/kna") if f.endswith(".flac")]), d)
    finally:
        server.terminate()
        for a in APPS: sh("docker", "rm", "-f", "kna-e2e-" + a, check=False)
    print("\nFAILED:\n  " + "\n  ".join(failures) if failures else "\nall good")
    sys.exit(bool(failures))


main()
