# Radarr, Sonarr and Lidarr

*[Italiano](ARR.it.md)*

KnA converts what Radarr, Sonarr and Lidarr import, by rules you decide, puts the result in place of the original and tells
the app. **Settings → Radarr, Sonarr, Lidarr**, on the web page (administrators) and in the desktop app.

## Setting it up

1. **Add an app…**: its address and its API key (in the app: Settings → General → Security). *Save and test* says whether
   KnA reaches it and sees its files.
2. **Propose rules** looks at your library and proposes a few cautious ones. **Try on the library** says what each rule would
   do, without touching anything. Nothing is converted until you turn a rule on.
3. On a KnA server, **Webhook… → Add it to Radarr** makes KnA start at once at every import. Without it KnA looks every 10
   minutes; nothing is lost while KnA or the app is off, because the imports are read from the app's own history.

What was in the library before is converted only when you ask: **Convert the library…**, the largest files first, as many as
you say.

## Rules

The first rule that is on and whose conditions all hold decides; when none does, nothing happens. A rule converts with one of KnA's
destinations or presets, or leaves the file as it is (useful at the top of the list: "tag `kna-skip`: leave it").

The converted file goes **in place of the original** (the app keeps its quality, release group and languages, so it does not
download the release again), **next to it**, or **into another folder**.

The original is replaced only by a complete, checked result:

| What happens | What KnA does |
|---|---|
| the result is not smaller | it is thrown away, the original stays |
| the conversion fails or is cut short | the original stays |
| it ends with a warning | the original stays until you choose *Replace anyway* or *Keep the original* |
| a better release arrives meanwhile | the old conversion is dropped |
| KnA or the computer stops during the swap | it is undone at the next start, then done again |
| the app does not answer afterwards | KnA tells it later, for a week |

**Downloads still being seeded are not touched**, also when they are hard links of the library's files: KnA puts a new file in the
library and leaves the other link alone. The space is therefore freed only when the download is removed too.

## Lidarr: one image with a CUE sheet

Lidarr cannot import an album that is one long file with a CUE sheet. A rule with *Release: One image + CUE* (among the proposed
ones) splits it into tracks, by default with the audio copied as it is, and gives them to Lidarr, which names and files them. KnA must see the
download folder too (reading is enough). KnA does not touch the download; Lidarr then removes it, or leaves it, by its own *Completed
Download Handling* setting, as after any import.

## Folders

KnA must see the files. Usually nothing has to be written: KnA looks for the app's paths in its own folders, comparing names and sizes,
and remembers what it found. When that is not enough, *Folders* takes one pair per line: `/movies = /media/films`.

With Docker, share the same folders with both containers:

```yaml
services:
  radarr:
    image: lscr.io/linuxserver/radarr
    volumes:
      - /srv/media/films:/movies
      - /srv/downloads:/downloads
  kna:
    # …
    environment:
      KNA_MEDIA_ROOTS: /media
    volumes:
      - /srv/media/films:/media/films          # writing: the result goes there
      - /srv/downloads:/media/downloads:ro     # only for Lidarr's images with a CUE sheet
```

KnA needs to write in the library with a user the app accepts (the same `PUID` / `PGID`).

## The webhook by hand

*Webhook…* shows an address to paste in the app: Settings → Connect → Webhook, method POST, triggers *On File Import* and *On
File Upgrade* (Lidarr: *On Release Import*, *On Upgrade*, *On Import Failure*). The address contains a key made for that app: without
it KnA answers 401. The call only means "look now": KnA never acts on what it contains.

Behind a **reverse proxy with single sign-on**, give the app KnA's internal address (`http://kna:8585`), or let the path
`/api/hooks/arr/` through without the proxy's sign-in; KnA's own key protects it. All the rest of `/api/` stays closed.

## Security

The API keys stay where they are used: on a server in its settings (never sent to the browser), on a computer in the system's keychain. They are
sent only to the address you typed, without following redirects. Files outside KnA's media folders are never touched.

## For developers

Checked on real Radarr, Sonarr and Lidarr by `tests/arr/e2e.py` (workflow *Radarr, Sonarr, Lidarr*), with their latest Docker
images. Official API references: [Radarr](https://radarr.video/docs/api/), [Sonarr](https://sonarr.tv/docs/api/),
[Lidarr](https://lidarr.audio/docs/api/).
