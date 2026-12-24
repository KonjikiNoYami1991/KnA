#!/usr/bin/env python3
"""
KnA's server against the real Radarr, Sonarr and Lidarr (Docker images of linuxserver.io), as a user has them: each app with its
own /media and /downloads, which KnA sees under other paths. Run by .github/workflows/arr.yml.

  python3 tests/arr/e2e.py <kna-server.dll> [radarr] [sonarr] [lidarr]
"""
import json, os, re, shutil, subprocess, sys, time, traceback, urllib.error, urllib.parse, urllib.request

DLL, APPS = sys.argv[1], sys.argv[2:] or ["radarr", "sonarr", "lidarr"]
W = "/tmp/kna-arr"
PORT = {"radarr": 7878, "sonarr": 8989, "lidarr": 8686}
KNA = "http://localhost:8585/"
KEY, failures = {}, []


def sh(*c, check=True):
    r = subprocess.run(c, text=True, capture_output=True)
    if check and r.returncode: raise RuntimeError(f"{c}: {r.stderr[-1500:]}")
    return r.stdout


def http(method, url, body=None, headers=None, quiet=False):
    data = None if body is None else json.dumps(body).encode()
    req = urllib.request.Request(url, method=method, data=data, headers={"Content-Type": "application/json", **(headers or {})})
    try:
        with urllib.request.urlopen(req, timeout=120) as r: return json.loads(r.read() or b"null")
    except urllib.error.HTTPError as e:
        if quiet: return None
        raise RuntimeError(f"{method} {url} -> {e.code} {e.read().decode()[:800]}") from None


def arr(app, method, path, body=None, quiet=False):
    return http(method, f"http://localhost:{PORT[app]}/api/{'v1' if app == 'lidarr' else 'v3'}/{path}", body, {"X-Api-Key": KEY[app]}, quiet)


def kna(method, path, body=None): return http(method, KNA + path, body)


def until(what, test, seconds=60):
    end = time.time() + seconds
    while time.time() < end:
        try:
            if r := test(): return r
        except (RuntimeError, OSError, KeyError, IndexError): pass
        time.sleep(1.5)
    raise RuntimeError("timed out: " + what)


def converted(app, said, seconds=300):
    """Waits for a line of KnA's log for the app; an error there ends the wait at once."""
    def look():
        l = log(app)
        if said not in l and "\u2715" in l: return "error"
        return said in l and "ok"
    if until(said, look, seconds) == "error": raise RuntimeError("KnA says an error")


def expect(what, ok, detail=""):
    print(("  ok    " if ok else "  FAIL  ") + what + ("" if ok else f"   {detail}"), flush=True)
    if not ok: failures.append(what)


def command(app, body):
    c = arr(app, "POST", "command", body)
    def ended():
        s = arr(app, "GET", f"command/{c['id']}")["status"]
        return s if s in ("completed", "failed") else None
    s = until(body["name"], ended)
    if s != "completed": raise RuntimeError(f"{app}: {body['name']} {s}")


def card(app): return next(c for c in kna("GET", "api/arr")["instances"] if c["instance"]["id"] == app)
def log(app): return "\n".join((card(app)["state"] or {}).get("log", []))
def idle(app): return not card(app)["pending"]


def rules(app, *rs):
    i = card(app)["instance"]
    i["rules"] = [{"enabled": True, **r} for r in rs]
    kna("PUT", "api/arr", {"instance": i})


def connect(app):
    """As a person does: address and key, test, the webhook with one click."""
    kind = app.capitalize()
    kna("PUT", "api/arr", {"instance": {"id": app, "kind": kind, "name": "", "url": f"localhost:{PORT[app]}", "apiKey": KEY[app], "enabled": True, "rules": [], "paths": []}})
    print(app, "test:", kna("POST", f"api/arr/{app}/test", {}))
    kna("POST", f"api/arr/{app}/connect", {"address": "http://host.docker.internal:8585"})
    expect(f"{kind} reached KnA through the webhook KnA made", bool(until("webhook test", lambda: "webhook works" in log(app), 30)))
    kna("POST", f"api/arr/{app}/connect", {"address": "http://host.docker.internal:8585"})
    expect("made once, updated the second time", len(arr(app, "GET", "notification")) == 1)


def following(app):
    kna("POST", f"api/arr/{app}/check", {})
    until("following", lambda: "Following what" in log(app), 30)


def video(path, seconds=6):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    sh("ffmpeg", "-y", "-loglevel", "error", "-f", "lavfi", "-i", f"testsrc2=s=320x180:r=24:d={seconds},noise=alls=12:allf=t", "-f", "lavfi", "-i", f"sine=d={seconds}",
       "-c:v", "libx264", "-preset", "ultrafast", "-crf", "16", "-pix_fmt", "yuv420p", "-c:a", "ac3", "-metadata:s:a:0", "language=eng", path)
    os.chmod(path, 0o666)


def codec(path): return json.loads(sh("ffprobe", "-v", "error", "-show_streams", "-of", "json", path))["streams"][0]["codec_name"]


def here(app, remote): return f"{W}/{app}" + remote
def leftovers(app): return [os.path.join(r, d) for r, ds, fs in os.walk(f"{W}/{app}/media") for d in ds + fs if d.startswith((".kna-arr", "KnA import"))]


# ------------------------------------------------------------------ films and episodes

def test_video(app):
    kind = app.capitalize()
    film = app == "radarr"
    arr(app, "POST", "rootfolder", {"path": "/media"})
    arr(app, "POST", "tag", {"label": "kna-skip"})
    tag = arr(app, "GET", "tag")[0]["id"]

    def add(term, tags):
        m = until("lookup " + term, lambda: arr(app, "GET", ("movie" if film else "series") + "/lookup?term=" + urllib.parse.quote(term)))[0]
        profile = next(p["id"] for p in arr(app, "GET", "qualityprofile") if p["name"] in ("Any", "HD-1080p"))
        m.update(qualityProfileId=profile, rootFolderPath="/media", monitored=True, tags=tags, addOptions={"searchForMovie": False, "searchForMissingEpisodes": False, "monitor": "movieOnly" if film else "all"})
        m = arr(app, "POST", "movie" if film else "series", m)
        if not film: until("episodes", lambda: arr(app, "GET", f"episode?seriesId={m['id']}"))
        return arr(app, "GET", ("movie/" if film else "series/") + str(m["id"]))

    def bring(item, name, n=1, quality="Bluray-1080p", ext="mkv"):
        """A finished download, imported by the app itself (hard linked, as when it is still being seeded)."""
        folder = f"/downloads/{name}"
        video(here(app, f"{folder}/{name}.{ext}"))
        os.chmod(here(app, folder), 0o777)
        q = next(d["quality"] for d in arr(app, "GET", "qualitydefinition") if d["quality"]["name"] == quality)
        f = {"path": f"{folder}/{name}.{ext}", "folderName": name, "quality": {"quality": q, "revision": {"version": 1, "real": 0, "isRepack": False}},
             "languages": [{"id": 1, "name": "English"}], "releaseGroup": "GRP", "indexerFlags": 0}
        if film: f["movieId"] = item["id"]
        else: f.update(seriesId=item["id"], episodeIds=[e["id"] for e in arr(app, "GET", f"episode?seriesId={item['id']}") if e["seasonNumber"] == 1 and e["episodeNumber"] == n])
        command(app, {"name": "ManualImport", "importMode": "copy", "files": [f]})
        until("import of " + name, lambda: [x for x in files(item) if x.get("releaseGroup") == "GRP"], 60)
        return here(app, f"{folder}/{name}.{ext}")

    def files(item): return arr(app, "GET", f"moviefile?movieId={item['id']}" if film else f"episodefile?seriesId={item['id']}")
    def monitored(item): return arr(app, "GET", f"movie/{item['id']}")["monitored"] if film else all(e["monitored"] for e in arr(app, "GET", f"episode?seriesId={item['id']}") if e["episodeFileId"])
    def history(item): return [e["eventType"] for e in arr(app, "GET", (f"history/movie?movieId={item['id']}" if film else f"history/series?seriesId={item['id']}"))]

    one = add("tmdb:10331" if film else "tvdb:78874", [])
    kept = add("tmdb:19" if film else "tvdb:73255", [tag])
    # the hard case: "Unmonitor Deleted ..." on, the app stops following what disappears
    mm = arr(app, "GET", "config/mediamanagement")
    mm["autoUnmonitorPreviouslyDownloaded" + ("Movies" if film else "Episodes")] = True
    arr(app, "PUT", f"config/mediamanagement/{mm['id']}", mm)
    rules(app, {"name": "Skip", "action": "Leave", "tags": ["kna-skip"]},
          {"name": "HEVC", "action": "Convert", "target": "quick:archive", "videoCodecs": ["h264"], "files": "Replace"})
    following(app)

    name = ("Night.of.the.Living.Dead.1968" if film else "Firefly.S01E01") + ".Some.Words-GRP"
    # an MP4: its converted file has another name, so the app finds one gone and one new (the MKV below keeps its name)
    download = bring(one, name, ext="mp4")
    link = os.stat(download)
    before = files(one)[0]
    print("imported", before["path"], before["size"], before["quality"]["quality"]["name"])
    converted(app, "knows the new file")
    after = files(one)
    expect("one file, the new one, smaller", len(after) == 1 and after[0]["path"].endswith(".mkv") and after[0]["size"] < before["size"], [(f["path"], f["size"]) for f in after])
    f = after[0]
    expect("quality and release group kept", (f["quality"]["quality"]["name"], f.get("releaseGroup")) == ("Bluray-1080p", "GRP"), json.dumps(f)[:700])
    expect("languages kept", [x["name"] for x in f["languages"]] == ["English"], f["languages"])
    expect("the app reads it as HEVC", until("media info", lambda: "265" in (files(one)[0].get("mediaInfo") or {}).get("videoCodec", "") or "hevc" in files(one)[0]["mediaInfo"]["videoCodec"].lower(), 60))
    expect("really HEVC on disk", codec(here(app, f["path"])) == "hevc")
    expect("still monitored", monitored(one))
    now = os.stat(download)
    expect("the download being seeded is untouched", (now.st_size, now.st_mtime, now.st_ino, codec(download)) == (link.st_size, link.st_mtime, link.st_ino, "h264"))
    print("history", history(one))
    expect("folders found by themselves", "Folder found by itself: /media" in log(app), log(app))

    bring(kept, ("Metropolis.1927" if film else "House.S01E01") + "-GRP")
    until("the tag", lambda: "left as it is by" in log(app), 90)
    expect("kna-skip is left alone", codec(here(app, files(kept)[0]["path"])) == "h264")

    kna("POST", f"api/arr/{app}/check", {})
    time.sleep(25)
    kna("POST", f"api/arr/{app}/check", {})
    expect("converted once, no loop", idle(app) and log(app).count("queued by") == 1, log(app))

    # both kept: the app must go on with its own file
    rules(app, {"name": "Both", "action": "Convert", "target": "quick:archive", "files": "KeepBoth"})
    kna("POST", f"api/arr/{app}/check", {})
    print("queued from the library:", kna("POST", f"api/arr/{app}/apply", {"max": 5}))
    converted(app, "next to the original")
    own = files(kept)[0]
    command(app, {"name": "RescanMovie" if film else "RescanSeries", ("movieId" if film else "seriesId"): kept["id"]})
    time.sleep(3)
    print("both:", os.listdir(os.path.dirname(here(app, own["path"]))), [(x["path"], x["quality"]["quality"]["name"]) for x in files(kept)])
    expect("after a rescan the app still has its own file", [x["path"] for x in files(kept)] == [own["path"]])
    # the same name (MKV to MKV)
    os.remove(next(os.path.join(os.path.dirname(here(app, own["path"])), x) for x in os.listdir(os.path.dirname(here(app, own["path"]))) if "HEVC" in x))
    again = add("tmdb:775" if film else "tvdb:72449", [])
    rules(app, {"name": "HEVC", "action": "Convert", "target": "quick:archive", "videoCodecs": ["h264"]})
    kna("POST", f"api/arr/{app}/check", {})
    bring(again, ("A.Trip.to.the.Moon.1902" if film else "Stargate.SG-1.S01E01") + "-GRP")
    title = arr(app, "GET", ("movie/" if film else "series/") + str(again["id"]))["title"]
    until("the MKV's conversion", lambda: f"{title}: replaced" in log(app), 240)
    f = files(again)[0]
    expect("same name, HEVC, known to the app", f["path"].endswith("-GRP.mkv") and codec(here(app, f["path"])) == "hevc" and os.path.getsize(here(app, f["path"])) == f["size"], f["path"])
    expect("dry run answers", kna("POST", f"api/arr/{app}/dryrun", {})["total"] == 3)
    expect("proposed rules", len(kna("POST", f"api/arr/{app}/propose", {})) >= 2)
    expect("no work folders left", not leftovers(app), leftovers(app))


# ------------------------------------------------------------------ music

def test_lidarr(app="lidarr"):
    arr(app, "POST", "rootfolder", {"name": "m", "path": "/media", "defaultMetadataProfileId": 1, "defaultQualityProfileId": 1, "defaultMonitorOption": "all", "defaultNewItemMonitorOption": "all", "defaultTags": []})
    # two albums of one artist, found through MusicBrainz ids
    def lookup(mbid): return until("lookup", lambda: arr(app, "GET", "album/lookup?term=lidarr:" + mbid))[0]
    al = lookup("f5093c06-23e3-404f-aeaa-40f72885ee3a")
    al["artist"].update(qualityProfileId=1, metadataProfileId=1, rootFolderPath="/media", monitored=True, tags=[], addOptions={"monitor": "all", "searchForMissingAlbums": False})
    al.update(monitored=True, addOptions={"searchForNewAlbum": False})
    al = arr(app, "POST", "album", al)
    artist = al["artistId"]
    until("the artist's albums", lambda: len(arr(app, "GET", f"album?artistId={artist}")) > 5, 180)
    full = lambda i: arr(app, "GET", f"album/{i}")
    def tracks(i):   # of the monitored release: by album Lidarr answers with those of all its releases
        rel = next((r["id"] for r in full(i)["releases"] if r["monitored"]), None)
        return [] if rel is None else sorted(arr(app, "GET", f"track?albumReleaseId={rel}"), key=lambda t: (t["mediumNumber"], t["absoluteTrackNumber"]))
    until("tracks", lambda: tracks(al["id"]), 120)
    one = full(al["id"])
    tr = [t for t in tracks(al["id"]) if t["mediumNumber"] == 1]
    rel = next(r for r in one["releases"] if r["monitored"])
    quality = next(d["quality"] for d in arr(app, "GET", "qualitydefinition") if d["quality"]["name"] == "FLAC")

    rules(app, {"name": "Images", "action": "Convert", "target": "copy", "cueImage": True},
          {"name": "Opus", "action": "Convert", "target": "music:streaming", "audioCodecs": ["FLAC"]})
    following(app)

    folder = here(app, "/downloads/alb")
    os.makedirs(folder)
    os.chmod(folder, 0o777)
    for t in tr:
        sh("ffmpeg", "-y", "-loglevel", "error", "-f", "lavfi", "-i", f"sine=f={300 + 20 * t['absoluteTrackNumber']}:d={t['duration'] / 1000}", "-ac", "2", "-metadata", "title=" + t["title"],
           "-metadata", "artist=" + one["artist"]["artistName"], "-metadata", "album=" + one["title"], "-metadata", f"track={t['absoluteTrackNumber']}", f"{folder}/{t['absoluteTrackNumber']:02d}.flac")
    command(app, {"name": "ManualImport", "importMode": "copy", "replaceExistingFiles": True, "files": [
        {"path": f"/downloads/alb/{t['absoluteTrackNumber']:02d}.flac", "artistId": artist, "albumId": al["id"], "albumReleaseId": rel["id"], "trackIds": [t["id"]],
         "quality": {"quality": quality, "revision": {"version": 1, "real": 0, "isRepack": False}}, "indexerFlags": 0, "disableReleaseSwitching": True} for t in tr]})
    files = lambda i: arr(app, "GET", f"trackfile?albumId={i}")
    before = until("the import", lambda: files(al["id"]))
    print("imported", len(before), before[0]["path"])
    until("all of it", lambda: len(files(al["id"])) == len(tr), 60)
    for wait in (0, 15): time.sleep(wait); print("size said / on disk", [(f["size"], os.path.getsize(here(app, f["path"]))) for f in files(al["id"])][:3])
    converted(app, "knows the new file")
    after = files(al["id"])
    expect("every track is known, as Opus", len(after) == len(tr) and all(f["path"].endswith((".opus", ".ogg")) for f in after), [f["path"] for f in after])
    expect("every track has its file", all(t["trackFileId"] for t in tracks(al["id"]) if t["mediumNumber"] == 1))
    expect("quality kept (it is not looked for again)", {f["quality"]["quality"]["name"] for f in after} == {"FLAC"}, after[0]["quality"])
    expect("the download is untouched", len([x for x in os.listdir(folder) if x.endswith(".flac")]) == len(tr))

    # an image with its CUE sheet, through a download client: Lidarr cannot import it, KnA splits it
    for d in ("nzb", "watch"): os.makedirs(here(app, "/downloads/" + d), exist_ok=True); os.chmod(here(app, "/downloads/" + d), 0o777)
    c = next(x for x in arr(app, "GET", "downloadclient/schema") if x["implementation"] == "UsenetBlackhole")
    c.update(name="bh", enable=True, priority=1, removeCompletedDownloads=False)   # on, Lidarr itself removes the download once its tracks are in
    for f in c["fields"]:
        if f["name"] == "nzbFolder": f["value"] = "/downloads/nzb"
        if f["name"] == "watchFolder": f["value"] = "/downloads/watch"
    arr(app, "POST", "downloadclient", c)
    # its plain CD release, which is not the one Lidarr monitors (a box set): KnA finds it by the lengths of the tracks
    two = full(next(a["id"] for a in arr(app, "GET", f"album?artistId={artist}") if a["title"] == "Animals"))
    cd = next(r for r in two["releases"] if r["format"] == "CD" and r["trackCount"] == 5)
    t2 = sorted(arr(app, "GET", f"track?albumReleaseId={cd['id']}"), key=lambda t: t["absoluteTrackNumber"])
    print("the image is release", cd["id"], "monitored:", [r["id"] for r in two["releases"] if r["monitored"]])
    if not two["monitored"]: arr(app, "PUT", "album/monitor", {"albumIds": [two["id"]], "monitored": True})
    name = f"{one['artist']['artistName']} - {two['title']} ({two['releaseDate'][:4]}) [FLAC]"
    tmp, w = here(app, "/downloads/" + "making"), here(app, "/downloads/watch/" + name)
    os.makedirs(tmp)
    cue, at = f'PERFORMER "{one["artist"]["artistName"]}"\nTITLE "{two["title"]}"\nFILE "image.flac" WAVE\n', 0
    for t in t2:
        cue += '  TRACK %02d AUDIO\n    TITLE "%s"\n    INDEX 01 %02d:%02d:00\n' % (t["absoluteTrackNumber"], t["title"].replace('"', "'"), at // 60, at % 60)
        at += t["duration"] // 1000
    sh("ffmpeg", "-y", "-loglevel", "error", "-f", "lavfi", "-i", f"sine=d={at}", "-ac", "2", "-metadata", "artist=" + one["artist"]["artistName"], "-metadata", "album=" + two["title"], tmp + "/image.flac")
    open(tmp + "/image.cue", "w").write(cue)
    sh("chmod", "-R", "777", tmp)
    os.rename(tmp, w)
    def stuck():
        command(app, {"name": "RefreshMonitoredDownloads"})
        q = arr(app, "GET", "queue?pageSize=200&includeUnknownArtistItems=true")["records"]
        s = [(r.get("trackedDownloadState"), r.get("albumId"), [m["messages"] for m in r.get("statusMessages", [])]) for r in q]
        if s and s[0][0] not in ("downloading", "importPending", "importing"): return s
        time.sleep(5)
    print("Lidarr's queue:", until("the stuck download", stuck, 150))
    kna("POST", f"api/arr/{app}/check", {})
    converted(app, "split into")
    got = files(two["id"])
    expect("the image is split and imported, track by track", len(got) == len(t2) and all(f["path"].endswith(".flac") for f in got), [f["path"] for f in got])
    linked = [t["trackFileId"] for t in tracks(two["id"]) if t["trackFileId"]]
    expect("on the tracks of the release Lidarr now monitors", sorted(linked) == sorted(f["id"] for f in got), (linked, [f["id"] for f in got]))
    expect("named and placed by Lidarr", all(f["path"].startswith(one["artist"]["path"] + "/") for f in got), [f["path"] for f in got])
    expect("the image is still where the client has it", sorted(os.listdir(w)) == ["image.cue", "image.flac"])
    q = arr(app, "GET", "queue?pageSize=200&includeUnknownArtistItems=true")["records"]
    print("queue after:", [(r.get("trackedDownloadState"), r["title"]) for r in q])
    time.sleep(25)
    kna("POST", f"api/arr/{app}/check", {})
    expect("nothing converted twice", idle(app) and log(app).count("queued by") == 2, log(app))
    expect("no work folders left", not leftovers(app), leftovers(app))


# ------------------------------------------------------------------ the apps, KnA, the tests

def main():
    shutil.rmtree(W, ignore_errors=True)
    for a in APPS:
        for d in ("config", "media", "downloads"): os.makedirs(f"{W}/{a}/{d}"); os.chmod(f"{W}/{a}/{d}", 0o777)
        until("the image of " + a, lambda: sh("docker", "pull", "-q", f"lscr.io/linuxserver/{a}:latest"), 180)   # the registry has a rate limit
        sh("docker", "run", "-d", "--name", "kna-e2e-" + a, "--add-host", "host.docker.internal:host-gateway", "-e", f"PUID={os.getuid()}", "-e", f"PGID={os.getgid()}", "-p", f"{PORT[a]}:{PORT[a]}",
           "-v", f"{W}/{a}/config:/config", "-v", f"{W}/{a}:/data", "-v", f"{W}/{a}/media:/media", "-v", f"{W}/{a}/downloads:/downloads", f"lscr.io/linuxserver/{a}:latest")
    out = open(W + "/kna.log", "w")
    server = subprocess.Popen(["dotnet", DLL], stdout=out, stderr=out, env={**os.environ, "KNA_AUTH": "off", "KNA_URLS": "http://0.0.0.0:8585", "KNA_DATA_DIR": W + "/kna",
                                                                          "KNA_MEDIA_ROOTS": ";".join(f"{W}/{a}/{d}" for a in APPS for d in ("media", "downloads"))})
    try:
        until("KnA", lambda: kna("GET", "api/arr"), 60)
        for a in APPS:
            def up():
                KEY[a] = re.search("<ApiKey>(.*?)<", open(f"{W}/{a}/config/config.xml").read()).group(1)
                return arr(a, "GET", "system/status")
            print(f"\n=== {a} {until(a, up, 120)['version']}", flush=True)
            try:
                connect(a)
                test_lidarr() if a == "lidarr" else test_video(a)
            except Exception as e:
                traceback.print_exc(file=sys.stdout)
                expect(f"{a}: {e!r}", False)
                print("KnA's queue:", [{k: j.get(k) for k in ("name", "status", "message", "stage", "speed")} for j in kna("GET", "api/state")["jobs"]])
            try: print(f"--- KnA's log for {a}\n{log(a)}", flush=True)
            except Exception as e: print("no log:", e)
        text = open(W + "/kna.log").read()
        expect("no API key or webhook key in KnA's output", not any(k in text for k in KEY.values()) and "key=" not in text)
        crash = [os.path.join(r, f) for r, _, fs in os.walk(W + "/kna") for f in fs if f.startswith("crash-")]
        expect("no crash logs", not crash, [open(f).read()[:1500] for f in crash])
    finally:
        server.terminate()
        for a in APPS: sh("docker", "rm", "-f", "kna-e2e-" + a, check=False)
    print("\nFAILED:\n  " + "\n  ".join(failures) if failures else "\nall good")
    sys.exit(bool(failures))


main()
