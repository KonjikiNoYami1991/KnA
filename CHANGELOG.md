# Changelog

## v3.3.0 — 2027-01-02

### English

**⚠️ Breaking changes** (coming from 3.2.1 or older)
- **Update by hand this once.** The packages have new names, which the updater inside the older versions does not know. Download the
  right package, or use the install command: settings and presets stay. Linux servers update with `kna-update` as usual.
- **Mac: macOS 15 or later** (it was 14). On macOS 14 stay on 3.2.1.
- **Packages no longer made**: the server for Mac (use Docker) and for Windows on Arm, and the small packages without the tools. There is
  one complete package per system.
- **The web server asks for an account.** `KNA_PASSWORD` becomes the password of the administrator `admin`. A server that had no password
  asks to create the administrator at the first visit, and until then refuses scripts and everybody else: open the page right after updating.
  `KNA_AUTH=off` keeps it without accounts.
- **Docker**: the sample `docker-compose.yml` uses the ready-made image instead of building it, and runs as user 1000 instead of root
  (`PUID` / `PGID`). Your own older compose file keeps working as it is.
- **The same preset can give a different result**: black bars are now cropped by themselves (Filters → Crop switches it off), picture
  subtitles that do not fit the container become text with OCR instead of being left out, and with a graphics card the encoder is NVEncC,
  QSVEncC or VCEEncC when present, no longer FFmpeg's.

At the first start on a Mac, macOS stops the app: System Settings → Privacy & Security → Open Anyway.

**Audio converter, first part** (desktop and web)
- **Drop an album, a folder or a whole discography**: each album becomes one job (multi-disc `CD1` / `Disc 2` folders
  kept together, tracks in natural order), its tracks converted side by side (one per core) with **a bar per track**.
  A folder with music and no video, or an audio file that belongs to no video, is music by itself; the "Music" button
  opens the settings (of the selected albums, or of new music) and adds music.
- **Formats**: FLAC (level 0–12), ALAC, WAV (RF64 past 4 GB), AIFF, WavPack, Opus, AAC (qaac / fdkaac when present,
  FFmpeg otherwise), MP3 (LAME VBR V0–V5 or CBR), Vorbis, and **copy**.
- **By itself**: tags carried over (Ogg's stream tags too), cover art embedded where the format holds it (Opus / Vorbis
  through a `METADATA_BLOCK_PICTURE`) or taken from the folder (`cover.jpg`, `folder.jpg`…, also for disc folders) and
  copied next to the album; sample rate / bit depth / channels kept when the format holds them, lowered otherwise with
  **SoX resampling** (when the FFmpeg build has libsoxr) and **triangular dither** to 16-bit; DSD to 88.2 or 176.4 kHz PCM;
  lossy → lossy and lossy → lossless said plainly, **before Start**: on the album and above the queue, naming the albums, with
  “Copy without encoding again” one click away.
- **Robust**: lossless outputs **verified sample by sample** (MD5 of the decoded PCM), written under a temporary name and
  renamed only when complete, room and write access checked first, decoding errors reported per track; a stopped
  album resumes from the tracks still missing; existing files are never replaced unless asked.
- **Names**: next to the album as "Album [FLAC]", into an output folder, or from a template
  (`{albumartist}/{year} - {album}/{disc}{track} - {title}`) made safe for FAT32 / exFAT sticks.
- **Client mode**: albums of the computer are converted where they are when the server shares the folder, otherwise
  uploaded (with their cover images) and the converted album comes back into the output folder; the server deletes the
  uploaded album once it is home.

**Queue and client mode: fixes**
- The desktop app could close by itself when the queue changed while a new file was being added.
- **Start pressed while files are still being sent** to the server is remembered: each is encoded as it arrives (Stop takes
  it back). Before, they stayed on the server waiting for ever.
- A job removed while it was being analysed no longer comes back into the list, and nothing that happens while the
  connection to the server opens is missed.

**Right colours and length with NVEncC, QSVEncC and VCEEncC**
- A video's own colours (full range, BT.601 in HD as many phones write, BT.709 in SD) are told to the encoder; before, they were
  guessed from the size and could come out slightly wrong. The same with the processor and VapourSynth, which lost them.
- A variable frame rate on AMD and Windows' VC-1 on NVIDIA keep their length, and the length of every video made by these encoders
  is checked against the source: if it is wrong KnA encodes it again another way, or says so.
- **AV1 films on a graphics card that does not decode AV1** (M1 and M2 Macs, older NVIDIA cards) stopped at once: the processor
  reads them now, and the card where the hardware test saw it do so.
- **Packages**: the AI upscaler works in the Mac app (its script was missing) and uses the models inside the Windows and Linux packages
  instead of downloading them again; the Mac app opens DVD images (ISO).
- **On a Mac** the window no longer hangs at the end of the compatibility test, and the processor and its video encoder, which share
  one name, are told apart.
- **placebo.Deband** (VapourSynth) works on a Mac, whose packages had no Vulkan driver for it, and takes 10-bit films on every system.
- **Compatibility test**: the comparison of pictures says how long a film takes with the same careful settings, no longer beside the time of
  the usual ones; on a Mac the report names the graphics card.
- **Videos with an odd width or height** (853x481, from the web): no longer decoded by the graphics card, which gets them wrong (on NVIDIA
  the picture came out visibly different). Where the format needs even sizes the last column or row is repeated at the edge, and KnA says
  so: before, the whole picture was resized for one pixel. 4:2:2 formats (ProRes, DNxHR) only need an even width, 4:4:4 ones keep the size.
- With these encoders KnA now says where the video is really decoded when FFmpeg helps: on the graphics card or on the processor.

**The main window in tabs** (desktop and web)
- The long column of settings on the right is now **one group at a time**: where it goes, limits and music in quick mode; preset,
  video, quality, audio and subtitles, other in Pro. What KnA will do and the buttons are always in sight at the bottom.
- The hardware, the compatibility test and KnA's own check are behind **"This computer"** in the top bar ("Hardware" on the web page).
- **Music in Pro like video**: a Video / Music switch on top of the side column. Format (codec, VBR / CBR, sample rate, bit depth, channels),
  sound, tags and folders by hand, one tab each, with the sentence saying what will come out and the gold dots; saved as a preset or as
  the default. With films and albums in the same queue each takes only its own settings.
- A **gold dot** marks the tabs where something was changed from the preset picked last, or from your own defaults when none was
  picked; a line at the bottom names what. In Pro KnA now also **says in a sentence what will come out**, as quick mode does.
- The three profiles made for your computer are **cards** at the top of the preset tab, with how long a two-hour film takes (or that
  it was not measured yet). Codec, encoder, resolution, quality and subtitles are **buttons, all in sight**, instead of menus to open.

**KnA checks itself** (desktop and web)
- A little after the start and once a day KnA looks at its programs (missing, or not starting), its folders, the room and health of the
  disks, the graphics card and its driver, and **says what is wrong, why and what to do**: in the main window, in the web page's
  overview (administrators) and in the server's log. A notice goes away with its cause, or with "Do not tell me again". Light,
  never during a conversion, nothing is sent.

**Web page: overview** (server)
- The page opens on an **overview**: the file being encoded with its picture, the time to the end of the queue, what needs
  attention, the latest results with the space saved and their download, room on the disks, the machine's processor and memory
  (administrators). The commands are in a side bar.
- **Phone**: the page was wider than the screen, with buttons and sign-in form cut off; now it fits, with the bar at the bottom.

**Fix the tags: MusicBrainz Autotagger** (desktop and web)
- "Fix the tags…" in the music panel: KnA looks an album up on **MusicBrainz** by its tags and the tracks' lengths
  (the folder's name when it has no tags) and shows the releases that fit, the best first, with a score and ✓ when the
  match is sure (same number of tracks, every length within 5 s).
- Pick one, see each file next to the track it becomes, change the album, album artist, date or any title, then write.
  Tags are written in every format the way MusicBrainz Picard writes them (FLAC / Ogg / Opus, MP3, M4A, WavPack / APE,
  WAV, AIFF, DSF), MusicBrainz ids included; each file is tagged on a copy that replaces it only when complete.
- **Cover**: the release's front image from the Cover Art Archive is added where the album has none (`cover.jpg` and
  inside the files), never replacing one that is there.
- **By its sound**: when the tags say nothing useful, KnA recognises the music with **AcoustID** fingerprints
  (Chromaprint's `fpcalc` is in every package). AcoustID needs a free application key, which each person (or the server's admin) registers at
  acoustid.org/new-application and pastes in the window; from 2027 each person also links
  their own free account once from the same window.
- **Undo**: what the files had before is kept, and any write can be put back from the list below.
- **By itself**: "Fix the tags from MusicBrainz when the match is sure" in the music settings (and in a Subsonic rule)
  tags every converted album with no question when the match is sure; otherwise nothing is written and the job says so.
- MusicBrainz's rules are followed by themselves: one request a second, a User-Agent that says who KnA is. No account
  or key needed.

**Stop and continue with NVEncC / QSVEncC / VCEEncC**
- A stopped or crashed encode goes on from its last complete group of frames instead of starting over, at no cost in speed.
- A server without room for the result can use these encoders too: the video comes back in pieces while it is written.

**Does KnA suit your device?** (desktop and web): one button tries KnA on your computer or server and answers in plain words —
what works, what doesn't, whether the graphics card helps, how long a two-hour film takes in Full HD and 4K. Nothing is
sent: the report is a file you may share.
- It also does **whole jobs**: a small film with two languages, subtitles, a font and chapters goes through quick mode, remux
  to MKV and MP4, extraction of every track, burned and OCR'd subtitles, VapourSynth filters, an encode stopped and
  continued and a watched folder; an album in one file with its CUE sheet becomes FLAC, Opus and AAC tracks; every result is
  opened again and compared with the original.
- **Videos of every kind**: a DVD, an old Blu-ray (VC-1), a phone's turned video, a screen recording, VP9 and AV1 from the web, ProRes
  and 10-bit H.264 are converted and seen next to their source: same picture, right way up, same shape, in time. **4K is measured**,
  no longer worked out from Full HD (only a slow processor still gets an estimate, marked "≈").
- **Three quality profiles for your computer**: "This computer — Fast", "Balanced" and "Best quality" are ready among the presets. The test
  times each one on every graphics card, so they use the quickest card and leave out encoder settings that save no time; without the
  test they still work. Each says how long a two-hour film takes. Your own settings and presets are not touched.

- **Fixed** (found by these tests): converting on the processor lost the end of videos whose times do not start at zero: half a second
  of a DVD's file, 1.4 seconds or more of a TV recording; encoded in segments, each segment lost some. A video that begins after its
  sound no longer moves ahead of it, and one with an uneven frame rate (phones, screen recordings) keeps its own times instead of
  being evened out.

**Hardware check**: `KnA --check-hardware` tries on your PC the GPU encoders, their filters, HDR10+ / Dolby Vision and the
quality measure with clips it makes itself, and writes one report (no names or folders of yours in it).

- **Fixed**: with file names of your own (without KnA's `[…]`) and the results next to the sources, a watched folder converted its
  own results again, without end; one whose output folder was the folder itself converted nothing; and folders whose name only
  began like the output folder's or like `_done` were ignored.
- **Fixed**: KnA closed or restarted while converting a file of a watched folder: the file is now finished by itself (unless you had
  stopped or paused the queue) and then moved or deleted as the folder says; before, it waited for a Start and stayed there. A
  share that is not mounted yet when KnA starts loses nothing.
- **Fixed**: a film of a watched folder cut into parts was moved or deleted after its first part, and the other parts failed. An
  original now goes only when everything made from it is finished and the results are there, as long as they should be
  and with nothing lost on the way (Dolby Vision, HDR, a track that did not fit…); otherwise it stays, and the job says why.
- **Fixed**: with a KnA server, a file in a shared folder or an album could be queued twice when the connection broke at the wrong
  moment and you pressed Retry.
- **Fixed**: the desktop app closed just as a KnA server finished receiving a file sent it again at the next start, and
  the first result never came home.
- **Fixed**: a CPU (x265) encode of a Dolby Vision source lost the Dolby Vision data without saying so; and a source with HDR10+
  cut both at the start and at the end failed.
- **Fixed**: subtitle OCR read nothing with the Tesseract inside KnA's packages (and with downloaded languages), and a picture
  subtitle without text stopped the whole job.
- **Fixed**: the signature of `KnA.app` was not valid (macOS can call such an app "damaged" once downloaded); every Mac package is
  now checked after extracting it.
- **Fixed**: with the current NVEncC, QSVEncC and VCEEncC the editor did not offer the presets of their GPU filters.

**Newer programs inside**: VapourSynth R83 with its plugins, Tesseract 5.5.6, PaddleOCR 3.7.0 with the PP-OCRv6 models, x265 4.4 and LAME 4.1 (Mac);
the Docker image is based on Ubuntu 26.04 (Mesa 26, newer Intel drivers).
- The desktop window is built on Avalonia 12.
- x265 4.4's slow presets filter the picture by themselves before encoding it (MCSTF): KnA keeps that off, whatever the
  FFmpeg in use. Who wants it writes `-x265-params mcstf=1` in the extra options.

**foobar2000: your own copy, found by itself** (desktop and web)
- Settings → foobar2000 finds the foobar2000 on the machine (Windows registry and default folders, a portable copy
  you point to, `/Applications` on macOS, Wine's prefix on Linux) and shows its version, 32/64-bit build, profile, the
  components you installed and the formats they add (TAK, OptimFROG, SACD, game and tracker music…). KnA never ships
  foobar2000 itself (its licence allows only unmodified installers); it says plainly when there is none.
- A file FFmpeg cannot read (OptimFROG…) is decoded by your foobar2000 through **foo_kna**, KnA's companion
  component, with its tags, bit for bit; KnA starts foobar2000 hidden when needed. foo_kna comes with the Windows
  packages (32-bit, 64-bit and ARM64EC builds of foobar2000 v2): Settings → foobar2000 → "Install foo_kna".
- **Send to KnA**: in foobar2000, right-click files or a playlist selection → "Send to KnA" opens KnA with them;
  **"Send to KnA for"** converts them for a destination of KnA (phone, car stereo, archive, music server). Of an album cut
  by a CUE sheet only the selected tracks are converted. Also with the app connected to a KnA server.
- **Fixed**: with Navidrome, results could not be written back next to the originals: unless "Report Real Path" is on, it gives paths
  made up from the tags. KnA now finds each original by its content, also over SFTP and SMB.
- **Fixed**: a Subsonic automatic rule put its albums in the queue but did not start it. KnA is now tested against the real Navidrome and gonic.
- **Fixed**: an album whose folder is named like many releases ("Artist - Album (1977) [FLAC]") was taken for one of KnA's own output
  folders and skipped without a word. Now only the folder KnA made next to its source is skipped.
- **Fixed**: audio files given to KnA by "Send to KnA", the system's "Send to" or the command line are queued as music (they
  were ignored); a CUE sheet sent to a KnA server takes its audio image with it.
- **Tags of TAK, TTA and OptimFROG files**: "Fix the tags" reads, writes and undoes them through your foobar2000. A
  switch in Settings → foobar2000 has it write the tags of every format, with foobar2000's own field names.
- **foobar2000 for Mac** too: foo_kna is in the macOS packages (Apple Silicon and Intel), installed the same way.
- An older foo_kna is updated by itself when KnA starts foobar2000, or with "Update foo_kna".
- **foobar2000's DSP on the way**: the music panel can run foobar2000's playback chain or one of your DSP presets
  (resamplers, dither…) on every track.
- **Radarr, Sonarr and Lidarr**: Settings → Radarr, Sonarr, Lidarr. KnA converts by itself what they import, by rules you decide
  (tags, quality, codec, resolution, HDR, size, series type, languages, custom formats…), puts the result in place of the
  original, next to it or elsewhere, and tells the app, which keeps its quality and history. Proposed rules made from your own
  library, a dry run that changes nothing, conversion of what is already there, releases of one image + CUE split into tracks
  for Lidarr. A result that is larger, incomplete or came with a warning never replaces the original by itself. On a server
  a webhook (KnA adds it with one click) starts at once; the desktop looks every 10 minutes, or manages its server's apps.
- **Your converter presets**: Settings → foobar2000 lists the presets of foobar2000's converter (2.26 and newer) and imports
  them as KnA music presets: format and quality of every built-in encoder and of known command lines, bit depth, name
  pattern, ReplayGain and DSP chain. What is not the same in KnA is said before importing.

**Subsonic libraries from the desktop app connected to a KnA server** (client mode)
- **SFTP with an SSH key**: a library's folder reached over SFTP can be signed in to with a private key (OpenSSH, PEM or
  PuTTY, also with a passphrase) instead of a password. The desktop reads the key's own file; on a server the key is kept
  there and never sent back to the browser.
- "From a Subsonic library…" browses the libraries of **your account on the server**; the server reads and converts them
  (the library's password never leaves it) and the albums **come back into this computer's output folder**, also after the
  computer was off, then are deleted from the server. Written back into the library only: nothing needs to come back.
- Settings → Subsonic libraries shows, tries, runs and changes the **automatic rules of the server** while connected.
- An older server, or an account without libraries, is said plainly.

**Subsonic libraries: automatic rules** (desktop and web)
- A rule converts **new albums of a library by itself** when they match its conditions: file types, at least a bit
  depth / sample rate, genre, artist, only albums of a playlist. It converts with a quick destination (phone, car…) or
  the music settings of the moment, and puts the results in the output folder, next to the originals, or both.
- KnA looks at the library every so often (15 minutes to 7 days: the Subsonic API cannot notify it). A new rule is
  **off** until it is turned on, and **"Try it"** shows what it would convert without converting anything. Albums
  already in the library are left alone unless asked. Each album is converted once, also after a restart.
- Each rule keeps a **log**; a library offline, a password refused or a library removed is written there and retried
  next time. "Run now" runs it at once.

**Subsonic libraries: results written back over SFTP or SMB** (desktop and web)
- A library's folder that KnA cannot mount can be reached by KnA's own **SFTP** or **SMB (Windows / Samba share)**
  client: host, user, password (in the keychain / the server's settings), share and folder; "Test writing" checks it.
  Nothing to install. The SFTP server's host key is pinned at the first test, and a changed key is refused.

**Subsonic libraries, third part: results written back** (desktop and web)
- A library can have its **music folder as KnA sees it** (a mounted share, a Docker volume, a local folder): KnA tests
  that it can write there, and then results can go **into the output folder, next to the originals in the library, or
  both**. The Subsonic API has no upload, so this is the only way.
- KnA finds each original from the API's path (checked by size), writes under a temporary name and renames, never
  replaces an original, waits while the server is scanning, then asks it to rescan.

**Subsonic libraries, second part: browse and convert** (desktop and web)
- Music → **From a Subsonic library…**: artists → albums → songs, **playlists**, **starred** items and **search**; tick
  albums, playlists or single songs and they are converted with the Music window's settings (format, destination,
  names, output folder). Songs picked one by one become one job per album.
- KnA converts the **original files** (the API's `download`, never a server-side transcode): downloaded when the job
  runs, with a bar, named as on the server, the album's cover taken too; an error sent instead of the audio (XML or
  JSON, even with HTTP 200) is said on its track. The downloads are deleted when the album is done (or removed).
- A **playlist** keeps its order: one folder, tracks numbered "01 - Artist - Title", and `Playlist.m3u8` inside it.
- Results go to the output folder (with none set, the Music folder, "KnA"); on the web the result is downloaded from
  the queue as for any album. A library offline, removed or without its password stops the job and says why.

**Subsonic libraries, first part: account and connection** (desktop and web)
- Settings → **Subsonic libraries**: any server with the Subsonic / OpenSubsonic API (Navidrome, gonic,
  Airsonic-Advanced, Ampache, LMS…), with user and password or an OpenSubsonic **API key**. The password is in the
  system's keychain on the desktop; on the server it stays in the server's settings and never goes back to the browser.
- KnA signs in with the API's **token + salt** (the password is never sent); for users the server cannot check that way
  (LDAP) or an API older than 1.13.0, it falls back by itself to the hex-encoded password and says so.
- **Test the connection**: the server's name and version, its API version, OpenSubsonic or classic, its extensions, how
  KnA signed in, and plain words for every error (wrong password, invalid API key, not a Subsonic server at that
  address, plain HTTP outside the local network…). Browsing and converting come next.
- On a server with accounts each user keeps their own libraries (account dialog → "My Subsonic libraries");
  administrators keep the shared ones in Settings, and only they can test a connection from the server. A user's
  passwords never reach an administrator's browser either, and "Reset to the shared ones" keeps the user's libraries;
  a user who becomes an administrator brings their libraries into the shared list.

**Audio converter: quick destinations** (desktop and web)
- "Where is it going?" in the Music window, and "Music goes to" in quick mode's side panel: **Phone** (AAC 256 kbps
  .m4a), **Car stereo / USB stick** (MP3 320 kbps CBR, 44.1 kHz stereo, ID3v2.3, covers ≤ 500 px baseline JPEG, two
  folder levels with FAT32-safe names), **Archive** (FLAC 8, verified, ReplayGain computed), **Streaming / music
  server** (Opus 128 kbps, R128 gains computed). A destination fills in every setting (output folder and "replace"
  kept); changing a field afterwards makes them your own settings again.
- **Your own music presets**: "Save as preset…" in the Music window keeps every setting (format, quality, names, tags,
  foobar2000's DSP…) under a name of yours; the output folder stays the one of the moment. Presets are chosen where
  destinations are: the Music window, quick mode, Subsonic rules and foobar2000's "Send to KnA for" menu (from its next
  start). On a server each user has their own, and the administrators' are shared with everyone.
- A Subsonic rule whose destination or preset is gone stops and says so, instead of converting with other settings.
- The destinations live in `quick-destinations.json` with the page each choice comes from, refreshed from the
  repository like the video ones.
- **Largest cover size** (new setting): bigger covers become baseline JPEGs of that size, never enlarged — also inside
  Opus / Vorbis files.

**Audio converter: ReplayGain and loudness normalisation** (desktop and web)
- **Volume tags**: kept from the source (default), **computed**, or removed. Computed = ReplayGain 2.0 (−18 LUFS,
  sample peak, uppercase `REPLAYGAIN_TRACK/ALBUM_GAIN/PEAK`, clipping protection for positive gains as rsgain does),
  measured on each track as it will be encoded (its CUE cut, its downmix) with FFmpeg's ebur128; the **album gain is
  gated over all its tracks' blocks** (BS.1770), not averaged from the tracks. Albums: tracks with the same album tag.
- **Opus** gets RFC 7845's `R128_TRACK_GAIN` / `R128_ALBUM_GAIN` (Q7.8, −23 LUFS) and no `REPLAYGAIN_*`; carried-over
  tags are converted both ways (−5 dB between the two references).
- **M4A (ALAC / AAC)**: FFmpeg's MP4 muxer drops tags it does not know, so KnA writes the iTunes freeform atoms
  (`----:com.apple.iTunes:REPLAYGAIN_…`) itself; carried-over tags now reach M4A outputs too. MP3 / AIFF get them as
  ID3v2 `TXXX`, FLAC / Vorbis / WavPack as comments / APE items; WAV holds none (said).
- **Normalisation** (optional): every track, or every album (the differences between its tracks kept), turned up or
  down to −14 / −16 / −18 / −23 LUFS, never past the room its peaks leave (full scale for lossless, −1 dBFS for lossy);
  then dithered to the output's bits; the tags say what is left. Copy is never normalised.

**Audio converter: CUE sheets** (desktop and web)
- **Image + CUE cut into tracks by itself** (`flac`, `wav`, `ape`, `wv`, `tak`, `mp3`… + `.cue`), **sample-exact**: every
  sample of the image ends up in exactly one track (checked in the tests by decoding them back to back), pregaps
  appended to the previous track as EAC / CUETools do, a hidden track one audio longer than 4 s kept as track 00, a
  short silent pregap added to track 1. Each track tagged from the sheet (title, artist, album artist, composer,
  track / total, disc / total, date, genre, comment, ISRC, catalogue number as barcode, ReplayGain from `REM`),
  album-wide tags of the image kept, its `CUESHEET` and chapters dropped.
- **The sheet's wrong file found by itself**: the same name with another extension (`Album.wav` → `Album.flac`), another
  case, a stale path of the ripping PC (`C:\Users\…`), the sheet's own name, the only audio file of the folder, or the
  only one long enough for the sheet; KnA says what it took ("the CUE sheet names Album.wav: using Album.flac"). The
  lengths are read from the header (FLAC, WAV) and checked again with ffprobe before cutting: a sheet longer than its
  file cuts nothing and says so, and a wrongly guessed file is swapped for the one that fits.
- **Text encodings detected**: UTF-8 / UTF-16 by their BOM, UTF-8 by validity, otherwise Windows-1252, -1251, -1250,
  -1253, Shift-JIS, GBK, EUC-KR or Big5, the one that reads like real text.
- **Also**: multi-file sheets (EAC "noncompliant" split files) with every file kept whole, a sheet stored in the
  file itself (FLAC's `CUESHEET` comment or block, the APEv2 `CUESHEET` item of APE / WavPack / TAK), two sheets of one
  rip (the one whose files are there wins), a CUE dropped alone finds its audio and an image dropped alone finds its
  CUE, `REM`, `INDEX 00`, `PREGAP` / `POSTGAP` (not in the file: nothing to cut), data tracks of enhanced CDs left out.
- **"Copy" stays lossless**: PCM is cut as PCM (same sample format), FLAC / WavPack / ALAC are written again in their own
  format with the samples checked identical, APE / TAK / OptimFROG become FLAC (said); a lossy image is cut without
  re-encoding at the nearest frame (said). Any other format encodes the cut tracks.
- The queue shows which sheet an album is cut by ("CUE: Album.cue").

**Audio converter: SACD ISO images** (desktop and web)
- **Drop a SACD `.iso`** (alone, or in a folder or discography): it becomes an album of its own, one track per SACD
  track, with the disc text as tags (album, album artist, title, performer, composer, publisher, copyright,
  catalogue number, date, ISRC, track / total, disc / set). The **stereo area** is taken by default; "SACD discs" in the
  Music settings picks the **multichannel** one (the other is used, and said, when a disc lacks it). DST-compressed
  discs are decoded. A damaged image uses the backup copy of its table of contents, and an `.iso` that is not a SACD,
  or one that cannot be read, is said plainly.
- **Copy (the default) keeps DSD**: each track comes out as a **DSF** file, bit for bit what the disc holds, tagged
  by sacd_extract itself (title, artist, album, album artist, track, disc, date, catalogue number). DSF / DFF files
  are copied as they are.
- **PCM when asked** (FLAC, WAV…): **88.2 kHz** (recommended) or **176.4 kHz**, 24-bit, SoX resampling; at 176.4 kHz
  the band is cut at **50 kHz** as the Scarlet Book allows, so the DSD's ultrasonic noise does not end up in the file.
  The level is kept: SACD's 0 dB reference comes out at −6 dBFS, the headroom the format has above it (no gain, no
  clipping). The same path serves DSF / DFF files.
- **sacd_extract** (the maintained fork of sacd-ripper, GPL-2.0) is inside every package and the Docker image; KnA
  extracts one track at a time while converting, so no copy of the whole disc is written.

**macOS packages: FFmpeg built by KnA**
- KnA.app now carries its own static FFmpeg (`build/build-ffmpeg-macos.sh`, Apple Silicon and Intel) instead of
  Homebrew's, which lacks libass (burnt-in subtitles), libsoxr, libvorbis, zimg, aom, rav1e, vvenc, OpenJPEG, Xvid and
  libbluray — and Homebrew no longer builds bottles for Intel Macs nor macOS 14. Same features as the Windows and
  Linux packages (BtbN), **libplacebo** included: EWA Lanczos, Anime4K, FSRCNNX, HDR → SDR on the GPU and Dolby Vision
  profile 5 → SDR with the right colours. macOS has no Vulkan: MoltenVK, inside the program, runs them on Metal.
- **KnA.app now needs macOS 15 or later** (it was 14): ten VapourSynth plugins, L-SMASH's reader among them, are built by
  their authors for macOS 15. On macOS 14 stay on 3.2.1.
- The packages are built on macOS 26. fdkaac in the Mac and Linux packages can be started: it had lost
  its executable permission.
- When VapourSynth should read the video but its L-SMASH plugin does not load, the editor and the log now say that FFmpeg
  reads it instead.

**Golden Darkness theme** (desktop and web)
- A theme of its own next to System / Light / Dark (Settings → Theme): black, gold and deep crimson, built on the dark
  theme. Colours only — it needs no picture; the light/dark button counts it as dark.

**Quick mode and the "Pro" switch** (desktop and web)
- **Quick mode**: drop the file, pick where it goes — WhatsApp, Telegram, Discord, YouTube, TV / media player,
  archive — optionally the account (Discord free / Nitro Basic / Nitro, Telegram free / Premium, WhatsApp chat video /
  document) and a maximum size, Start. KnA picks the GPU that makes the codec (the CPU when none does, 8-bit when the
  GPU has no 10-bit), a container and codec the destination plays, the resolution worth sending at that size, and the
  final size as the target (audio, subtitles and the container counted). A sentence says what it will do, and where
  the limit comes from.
- **Instagram** (Reel, Story, feed post), **Facebook** (video / Reel, Story), **TikTok** (app on iPhone / Android, web),
  **X** (free, Premium), **LinkedIn** (computer, app), **Snapchat** (Story / Chat, Spotlight), **Pinterest** (app, web), **Threads**,
  **Bluesky**, **Twitch** (Video Producer), **Signal** and **Email** (Gmail, Outlook: the Base64 growth counted) as
  destinations, **grouped by category** in the picker (Messages, Social networks, Video and streaming, Home and archive), with their length
  limits next to the size ones.
- **The length must fit too**: once a file is analysed KnA checks that it fits the limit with a watchable picture
  (its rule of thumb: about 0.045 bits per pixel per frame for H.264, less for HEVC / AV1). If not, it first lowers
  the resolution (down to 480p), then **cuts the file into parts** ("part 1 of 5"…) that each fit the size and the
  length (a 3-minute video becomes four Stories), and says so on the job together with a larger limit of the same app
  (e.g. WhatsApp "sent as a document", Instagram "Reel"). "If it is too long for the limit, cut it into parts" can be
  switched off: then KnA only warns. When even 20 parts would not do, it says so and suggests a larger limit or a trim.
- **The apps' limits are not hard-coded**: they live in `quick-destinations.json`, each with its source and the date it
  was checked; KnA refreshes the file from the repository at most once a week (with "check for updates"), so a changed
  limit is corrected without a new release. A broken or older file is ignored.
- **"Pro" switch** in the top bar: quick mode hides the full editor (pencil, double click), the command and the encode
  form; trim stays. A new install starts in quick mode; existing settings stay Pro. Kept per account on the web server.
- **Quality check** (Pro, editor → Video → Rate control): a few seconds spread over the kept part are encoded exactly
  as the job will be and compared with the same seconds rendered losslessly before the encoder (same filters, crop,
  deinterlacing and HDR handling, original size): **VMAF** when the FFmpeg build has libvmaf, **SSIM** otherwise, with
  a plain verdict, the worst sample and the bitrate — a number to compare presets, quality levels, sizes and filters.
  Jobs of NVEncC / QSVEncC / VCEEncC are measured with FFmpeg's encoder of the same GPU, and the result says so.
- **The app with one command** on Windows, macOS and Linux (`deploy/install-app.ps1`, `deploy/install-app.sh`): downloads the
  latest release, checks its SHA-256, installs it for the user with its menu entry; run again it updates, and
  `--uninstall` / `-Uninstall` removes it keeping the settings. The Windows server installer says before
  any question that a release up to 3.2.1 cannot run as a service.
- **Guided Docker install** (`deploy/install-docker.sh`): a wizard asks for the video folder (and an optional
  read-only one), KnA's folder, port, password and network, finds the GPUs (Intel / AMD render nodes, NVIDIA's driver),
  installs NVIDIA's Container Toolkit when Docker cannot use the GPU yet (NVIDIA's documented steps), shows a summary,
  then writes the `compose.yaml` with only what applies — bind mounts only, files owned by the video folder's owner —
  starts KnA and waits for it. `--update`, `--uninstall [--purge]`, `--unattended`.
- **Guided Windows install**: `install-windows-server.ps1` run without parameters asks step by step (video folders
  typed or picked in a window, created when missing; read-only folders; port and folder; password, kept or removed on
  a reconfiguration; for NAS folders the Windows account of the service), lists the GPUs with their driver, shows a
  summary and changes nothing before the confirmation; the current settings are the proposed answers. Any parameter
  or `-Unattended` keeps it without questions. Fixed on the way: the script always spoke Italian (in PowerShell the
  Italian text `$it` hid the language choice `$It`).
- **NVIDIA in a Proxmox container by itself**: `kna-lxc.sh` passes the `/dev/nvidia*` devices (a udev rule recreates
  them at every boot of the host) and the installer inside downloads NVIDIA's user-space driver at the host's version
  and installs it without kernel module (its options read from the installer itself); `kna-update` reinstalls it after
  a driver update on the host.
- **Installers**: the Linux installer opens the web port and UDP 8585 (desktop apps finding the server) when ufw or
  firewalld is active, the Windows one adds the UDP rule next to the web one; `--uninstall` / `-Uninstall` remove
  them (the Linux one now also removes `kna-reset-password`). Both say at the end how to sign in — or, installing a
  release without accounts, whether the page is protected — and `kna-reset-password` explains itself on such a release.
- **Fix**: a download from GitHub (components, models, updates) is tried again when it fails for a passing reason
  (server errors, rate limits, an expired signed link: GitHub's "618 jwt:expired").
- **Fix**: on Linux without a desktop session bus (a server, SSH, CI) Settings → KnA server no longer fails: the
  keyring is reported as not available and the password is typed at each start.
- **Fix**: the size estimate now feeds VapourSynth-read encodes through vspipe, as the real job does, and measures
  rigaya jobs with FFmpeg's encoder of the same GPU.

**User accounts on the web server** (replace the single shared password)
- At the first start KnA asks to **create the administrator**; administrators create, edit, disable and remove the
  other accounts in Settings → Accounts, and can sign an account out on every device.
- **Roles**: administrators manage the server (settings, components, updates, watch folders, hardware test, accounts);
  users encode. Per user: **allowed folders** (inside the server's media roots, for browsing, uploads, downloads and
  jobs) and **advanced mode** (hand-written scripts, extra encoder / tool arguments, custom FFmpeg filters, a script as
  the source: off for new users; what the presets and defaults already contain keeps working).
- **Security**: passwords stored as salted PBKDF2-SHA256 hashes (600,000 iterations, upgraded at sign-in when the cost
  rises); HttpOnly, SameSite=Strict session cookies (Secure over HTTPS), of which only a SHA-256 is stored; "stay
  signed in" for 30 days, otherwise 12 idle hours; brute-force throttling per address and per user name (5 free
  attempts, then 2 s, 4 s, 8 s… up to 15 min, before any hash is computed); a password change signs the other devices
  out; account files readable only by the service user.
- **Migration from `KNA_PASSWORD`** (Docker, Linux and Windows services): the password becomes the administrator
  `admin` (`KNA_ADMIN_USER`); HTTP Basic with any user name and that password keeps working for scripts until it is
  changed. Lost password: `kna-reset-password` (Linux), `kna-server --reset-password NAME`, also while KnA runs.
  `KNA_AUTH=off` keeps an install without accounts. The Docker health check and the installers' checks no longer need
  a password.
- **Each user has their own queue, presets and settings**: a user sees and manages only the files they queued (the
  live progress, downloads, logs, OCR and the editor too: another account's job answers as if it did not exist); the
  server encodes everybody's in queue order. *Start* also resumes the user's stopped files, *Stop* stops only theirs
  (the others go on), *Pause* works while their own file is being encoded. Presets: built-in, **shared** (the
  administrators', seen by everybody) and **own** (a copy with a shared preset's name takes its place for that user);
  quick-form defaults and theme are kept per user. **Administrators see and manage everything**: every job with the
  name of whoever queued it, and in Settings → Accounts each user's presets (share them with everybody, delete them),
  settings (reset) and queue; deleting an account removes its presets, settings and waiting files.
- **Editor, advanced mode**: for users without it the fields that run hand-written code or arguments on the server
  (encoder parameter pages, audio/subtitle program parameters, custom audio/video/GPU filters, the hand-written
  VapourSynth/AviSynth script, container parameters) are locked, with a note saying who can allow them; the server
  keeps refusing them too. The options written by KnA's own rigaya speed/quality profiles are no longer counted as
  hand-written (a user without advanced mode can pick a profile).
- Fix: the editor's encoder parameter pages failed to open (a function was not imported).
- **Behind a reverse proxy** (nginx, Caddy, Traefik, Nginx Proxy Manager; guide with examples in
  `docs/REVERSE-PROXY.md`): `X-Forwarded-For/-Proto/-Host/-Prefix` are believed only from `KNA_TRUSTED_PROXIES`
  (addresses, networks, `private`; this machine always), so sign-in throttling sees the real client and the session
  cookie is `Secure` over HTTPS; headers from anybody else are ignored and the log says which address to trust.
  `KNA_BASE_PATH` (e.g. `/kna`) publishes KnA under a path, also when the proxy strips it and sends
  `X-Forwarded-Prefix`; cookies follow the path, `/kna` redirects to `/kna/`, the web UI uses relative addresses only.
  Uploads make their pieces smaller by themselves when a proxy refuses large bodies (HTTP 413). Checked with nginx and
  Caddy.
- **Single sign-on from the proxy** (Authelia, Authentik, oauth2-proxy, Cloudflare Access…): `KNA_SSO=authelia`,
  `authentik` or a header name; the user name is believed only from `KNA_TRUSTED_PROXIES` (optionally with a shared
  secret, `KNA_SSO_SECRET`; the log warns when whole networks are trusted without it). Accounts are created at the
  first visit (`KNA_SSO_CREATE=false` to allow only existing ones; the first account is the administrator), roles
  follow `KNA_SSO_ADMIN_GROUP`, `KNA_SSO_USER_GROUP` limits who may enter; "Sign out" leads to the portal
  (`KNA_SSO_LOGOUT_URL`). KnA's own sign-in and HTTP Basic keep working without the header.

**File manager** (web and desktop), in the spirit of Windows Explorer / Dolphin / Explorer++
- Places (the roots with free space, uploads, favorites, recent folders, trash), an address bar with back / forward / up
  and a typed path (Ctrl+L), details with sortable columns or icons with video thumbnails (FFmpeg, cached), multiple
  selection with Ctrl / Shift and the keyboard, a context menu, F2 rename, new folder, copy / cut / paste and drag &
  drop between folders (in the background with progress and stop; a move on one disk is instant; same names become
  "name (2)", never overwritten), a trash per root with put back for 30 days (the system's own trash in the desktop app
  on this computer), search in the subfolders (words or * ? patterns), a properties pane (sizes, dates, the media's
  streams), downloads (folders as ZIP), uploads by dropping files on a folder, add to the queue.
- One window does it all: the web UI's old "Files" and "Add from server" dialogs (and the editor's file pickers) are
  the same file manager in pick mode; the desktop app gets "Explore" (this computer, or the server's folders in client
  mode) in place of the "Server files" list.
- Server: /api/files/folder, rename, trash (+ list, restore, empty), transfer, ops (+ cancel, progress over SSE),
  search, info, thumb; browse gives free / total space. Writes only where the account may write; a root can't be
  renamed or deleted, a file being encoded can't be put in the trash.

**Filter presets and before/after** (editor, desktop and web)
- Every VapourSynth / AviSynth+ catalogue filter (but the custom line) has presets: levels (light / medium / strong…)
  and content types (clean anime, grainy film, old VHS, noisy phone video, low-bitrate streaming, soft DVD, edge-enhanced
  DVD, old cel anime…), plus the useful ones of each kind (crop for 4:3 / scope / 1.85, resize sizes, bit depth for
  filtering or output, TV ↔ full range, PAL speed-up, single / double rate deinterlacing, QTGMC quality levels). Each
  preset says what it does, when to use it and how much it slows the encode; the numbers are under "Advanced" and a
  value changed by hand shows "Custom".
- rigaya's GPU filters (`--vpp-nlmeans`, `knn`, `pmd`, `denoise-dct`, `fft3d`, `smooth`, `deband`, `unsharp`,
  `edgelevel`, `warpsharp`, `yadif`, `nnedi`, `afs`, `tweak`) get the same kind of explained presets: add one with a
  preset, change the preset of those already in the line; only the filters the installed encoder lists are offered.
- **Before / after**: a button in each filter's box shows the frame at the playhead without and with that filter (the
  chain up to it), side by side; GPU filters are run by the encoder itself on a few frames.
- **Nothing to type**: the GPU filters' parameters are controls too (numbers, lists, switches) instead of
  "name=value" text; a parameter left alone is not written, so the encoder keeps its own default. Typing stays possible.
- **The order is yours, with a recommendation**: a new filter is added where it usually belongs (field → crop → 16-bit
  → denoise → halos and lines → resize → deband → sharpen → colour → grain → output depth); a filter placed before one
  it should follow gets a warning with the reason, and "Apply the recommended order" sorts the chain on request
  (a custom line keeps following the filter it was after).
- **Every filter and parameter explained**: "What it does" in each filter's box (how it works, what it is good and bad
  at), and a line under each parameter saying what changes when it goes up or down.
- Checked against NVEncC_Options.en.md: rigaya applies its GPU filters in a fixed order whatever the command line
  says, so the GPU before/after compares all the filters with and without that one, and the panel says so; deband's
  `blurfirst` / `rand_each_frame` are written as flags; NNEDI's `bob` fields and NLMeans' `search` up to 21 as
  documented; AFS "anime" and "cinema" share one column of rigaya's preset table (one preset), `24fps_sd` removed.
- Checked against QSVEncC_Options.en.md and VCEEncC_Options.en.md too: the same filters and values, except VCEEncC's
  NNEDI, which documents only field=auto/top/bottom (the bob fields are not offered on AMD). The recommended order
  deinterlaces before cropping, unlike StaxRip's default script (Source, Crop, Field, Noise, Resize): on interlaced
  4:2:0 video a crop before deinterlacing must be a multiple of 4 vertically; the reason is shown in the editor.
- Fix: KNLMeansCL / NLMeans with "YUV" planes failed on 4:2:0 sources (the plugin needs 4:4:4 for a joint pass): they
  now run a Y pass and a UV pass.
- Fix: the web editor could not save CPU encodes read by VapourSynth (the default): the script KnA writes for the job
  was refused as "outside the allowed media roots".

**Desktop app on a KnA server** (client mode, first part)
- Settings → KnA server: servers on the local network found by themselves (UDP discovery on port 8585, answered by
  kna-server), or an address typed (completed by itself: `192.168.1.10` → `http://192.168.1.10:8585`, names → HTTPS);
  the account of point 1; the password in the system's keychain (Windows Credential Manager, macOS Keychain, Secret
  Service through secret-tool), never in a file. The server's version is checked (`/api/version`), too old or too new
  is said plainly; a self-signed HTTPS certificate is shown with its fingerprint and pinned once trusted; plain HTTP
  outside the local network is flagged. The top bar shows where the files are encoded; back to this computer is one
  click; an unreachable server leaves the work on this computer, saying why.
- The main window shows the server's queue with live progress: add files and folders, start, stop, pause, order,
  retry, remove, apply the side panel's settings, logs and commands; the hardware panel shows the server's.
- Local files are uploaded by themselves (resumable, smaller pieces through a strict proxy) and their results come back
  by themselves into the output folder or next to the source (resumable, never overwriting), then the server deletes
  the upload and its result. Once uploaded, the laptop may be switched off: results come home at the next connection.
- Second part: the desktop editor works on a server's files through its API (`IEditorEngine`: the whole analysis
  travels, previews and waveforms are downloaded into a cache, parameter pages, size estimate and planner, rate
  control from the server's hardware, segments split there); the OCR editor reads on the server (all pictures in one
  stream, corrections sent as they are made, "Use in the job" there, "Save as" here); the AI assistant and the wizard
  use the server's AI and hardware; the side panel's presets are the server's; "Server files" browses and queues the
  server's own files; subtitles, audio, fonts and attachments of this computer are uploaded by themselves (editor and
  drag and drop) and removed from the server with the job.
- Third part: files of this computer the server can read too (the same NAS share) are used in place instead of being
  uploaded — found by themselves (`/api/files/locate`: the end of the path under the account's folders, the size and a
  sampled SHA-256 must match), the mapping between the two folders is learnt for the next files; results written by
  the server into the share are already home (no copy), and the server keeps the share's files.
- Fourth part, the **outbox**: results waiting on the server for their desktop app are kept for a set time (Settings →
  Outbox in the web UI, or Settings → KnA server in the desktop app for administrators; 14 days by default, 0 = until
  collected) and up to a quota per account (GB; beyond it the oldest go first, the newest always stays). The web UI
  lists them (Settings → Outbox for administrators, the account dialog for everybody, a chip on the job with its date),
  and one can be deleted by hand. A result deleted before its app came is **said** at the app's next connection
  (notice and system notification), never a result that silently doesn't come. The desktop app shows the policy and
  what waits, and gives a **system notification when results are home** (Windows toast, macOS Notification Center,
  Linux freedesktop notifications over D-Bus; switchable off).
- Sixth part, **servers without room even for the result**: chosen by itself, the server encodes only the video and its
  finished pieces go back to the desktop app while the encode runs, deleted on the server once checked here (size and
  SHA-256); the app makes the file from them and from its own source (audio, subtitles, chapters, dynamic HDR, index).
  The encoder waits when this computer falls behind, and after a lost connection (or KnA closed) it goes on from the
  last finished piece, by itself when the computer is back. Not with NVEncC / QSVEncC / VCEEncC or several joined cuts
  yet: said before starting.
- Fixed with it: a streamed encode whose client went away for good could end as "done" with a cut file (FFmpeg took the
  absence for the end of the film); on Linux and macOS the free space was read from `/` even when the folder was on
  another disk or Docker volume; the parts of a streamed file cut in equal parts did not all come home.
- Fixed: a streamed encode with segments side by side could stop with "the computer stopped sending the source" while that
  computer was there and sending: one segment's read was overtaken without end by the others'. Reads are now served in order.
- Fifth part, **streaming mode** for servers with little space: KnA asks the server for its free space
  (`/api/space`) and chooses by itself — the whole upload when the source and its result fit (the computer may then be
  switched off), otherwise the server **reads the source from the client while it encodes** and keeps only the result;
  without room even for the result the video comes back in pieces (below). Settings → KnA server → "How files
  of this computer reach the server" (Automatic, Whole upload, Streaming); the web page's upload dialog has the same
  choice and can stream from the browser itself. The source on the server is an empty placeholder in the uploads
  folder, and every program KnA starts (FFmpeg, ffprobe, the AI upscaler's FFmpeg) gets a loopback HTTP URL with range
  requests instead, served by a relay that asks the client for 4 MB blocks (smaller when a reverse proxy refuses big
  requests, measured with the speed test), reads ahead 24 MB and keeps 64 MB in memory, nothing on disk: analysis,
  previews, two passes, chunked encoding, keyframe search and the HDR extraction (already piped through FFmpeg) work as
  on a file. Readers that need a file on disk are not relied on: rigaya's encoders get the FFmpeg pipe, VapourSynth
  stops reading the video of CPU encodes (FFmpeg reads it, said in the log), and a job with its own VapourSynth /
  AviSynth script is refused plainly instead of losing its filters. Before starting, the connection is measured and
  the expected reading time said, with the reminder (notice and system notification) to keep the computer on; KnA
  **keeps the computer awake** while a server still has to read from it (Windows SetThreadExecutionState, macOS
  caffeinate, Linux logind's inhibitor lock over D-Bus) and asks before closing. A dropped connection only makes the
  encode wait (20 minutes, `KNA_STREAM_WAIT_MIN`): the reads go on when the client is back — also after the desktop
  app was closed and opened again, or the page reloaded and the same file dropped again — and a job that had to stop
  resumes from its last finished segment. The queue line and the web chip say "streamed from the client computer
  (speed)" or "waiting for the computer that streams it".
- **Linux keyring and notifications without system tools**: the Secret Service (GNOME Keyring, KWallet, KeePassXC)
  and the desktop notifications are spoken over D-Bus directly (Tmds.DBus.Protocol, the library Avalonia already
  ships) instead of secret-tool, gdbus and notify-send. The password travels encrypted like libsecret does
  (`dh-ietf1024-sha256-aes128-cbc-pkcs7`), with the same attributes as secret-tool, so passwords kept by earlier
  versions are found; a locked keyring shows its own unlock prompt.
- Fix: the server's queue now keeps the jobs' ids and finish times across a restart, so a desktop app finds its
  results again after the server restarted (before, they were left on the server and never came home).

**Fixes**
- **File manager on Linux and macOS**: "This computer" stayed empty with an error, because of the disk's root ("/").
- **Working files next to the video**: now and then they went to the data folder instead, when two parts of KnA tried the folder at once.
- **A graphics card that does not answer no longer stops the job**: a preset made on another computer, a watched folder
  after a driver update or a card taken out used to end with "pick another encoder". The job now goes on with another
  card that makes the same codec at the same bit depth, else with the processor (which can take much longer), and says
  so; a bitrate or size to keep stays, the parameters written for that card's encoder are left out. It stops only when
  nothing on the machine makes the codec.
- **Two graphics cards, Linux**: the VA-API encoder was looked for on the first render node only (`/dev/dri/renderD128`), so a
  machine with an integrated and a dedicated card, or a container given only the second card, had "no VA-API" until the
  path was typed in Settings. The hardware test now tries every node and keeps the one that encodes.
- With two cards the first in KnA's order could be taken in 8 bit while the other makes the 10 bit that were asked: the
  depth now comes first.
- "Does KnA suit your device?" on Linux said that an AMD card's encoder did not answer on machines with no AMD card at all
  (Mesa's driver file was read as a card), and never said it for Intel and AMD cards; the makers are now read from the cards
  themselves, on Windows and Linux, and VA-API counts for Intel and AMD on Linux. It also tries VA-API next to another
  maker's card, and holds the commands of **every** maker's FFmpeg encoders (NVIDIA, Intel, AMD, Apple, VA-API, Vulkan, the
  CPU ones) against each encoder's own options, also where the card is missing.
- Found by that check: CineForm at "Above normal" quality asked for a quality name that does not exist and the encode
  failed; a lookahead set by hand made Quick Sync's VP9 and MPEG-2 encodes fail; a bitrate set by hand made the Vulkan
  encoders fail; VVC's quality could be set past what the encoder takes (63); NVENC's "uhq" tune was offered for H.264, which
  has not got it.
- NVEncC / QSVEncC / VCEEncC with FFmpeg decoding: the size shown (and the final size estimated from it) was the raw
  frames sent to the encoder (~600 Mb/s at 1080p: a "394 GB" film); it is now the encoded file.
- HDR → SDR keeps 10 bits when the codec has them (AV1/HEVC "10-bit" presets no longer came out 8-bit), fewer bands.
- The log shows only the commands that really run (no FFmpeg encoder command next to the NVEncC one) and lists the
  tracks left out (e.g. PGS subtitles) instead of dropping them silently.
- Dolby Vision found from the frames when the container has no configuration record (old mkvmerge remuxes).

**Autoencoder review: KnA does it by itself**
- **GPU first by default**: the encoder program is "Automatic" — NVEncC / QSVEncC / VCEEncC of the chosen GPU when it
  is installed and makes the codec (AV1 only with hardware AV1), FFmpeg's GPU encoder otherwise; the editor shows the
  program that will really run, with its profile from the detected GPU.
- **Hardware detection follows the machine**: a fingerprint of the GPUs, their drivers and the encoder programs is
  checked at every start; when it changes the test runs again by itself.
- **Picture subtitles never lost**: PGS / VobSub that the container can't hold (MP4, WebM…) are read with OCR by
  themselves and kept as text (said in a warning) instead of being left out.
- **Telecine detection**: "Deinterlace: automatic" analyses a few seconds at three points (FFmpeg idet: combed frames
  and repeated fields) instead of trusting the field-order flag: telecined film gets inverse telecine back to 23.976
  (fieldmatch + decimate, `--vpp-ivtc` on the GPU), interlaced video Bwdif, mis-flagged progressive video nothing. New
  choice "Inverse telecine" in Deinterlace.
- **Automatic crop of black bars**: cropdetect on keyframes at 16 points of the film; only bars present in every
  sample are cut (never variable or partial bars), thin bars ignored, even values. Shown in Filters → Crop, editable,
  switchable off ("Automatic crop of black bars"); the Dolby Vision active area follows.
- **qaac without a manual step** (Windows): the first AAC encode that would fall back to fdkaac installs Apple's
  CoreAudioToolbox by itself (extracted on this computer from Apple's iTunes installer, never redistributed); fdkaac
  goes on if it fails.

**HDR carried through every path, by itself**
- **Video from a script** (catalogue chain, the standard VapourSynth frameserver or a hand-written script of the source)
  takes the source's colours and HDR metadata: HDR10 / HLG / HDR10+ / Dolby Vision are no longer lost silently with
  x265 or NVEncC/QSVEncC/VCEEncC reading `--vpy`/`--avs` or the y4m pipe. HDR sources now go through the standard
  VapourSynth frameserver too (only Dolby Vision profile 5 stays with FFmpeg's reader).
- **Static metadata written explicitly** whenever the encoder doesn't read the file itself: colour primaries,
  transfer, matrix, range, chroma location, mastering display and MaxCLL/MaxFALL (`copy`/`auto` only with
  `--avhw`/`--avsw`).
- **Dolby Vision** RPU extracted by KnA (dovi_tool) and given to x265 and to NVEncC/QSVEncC/VCEEncC as a file, with
  the profile derived from the source (8.1, 8.4 on HLG, 5.0 for profile 5, 10.x in AV1); profile 5 is now kept instead
  of being converted to SDR when the encoder can carry it.
- **Edited, not dropped**: a trim keeps only the kept frames in the RPU and in the HDR10+ JSON; a crop resets the RPU's
  active area; FFmpeg's GPU encoders, chunked and multi-part encodes and HDR10+ with rigaya's HEVC get the metadata
  injected into the finished HEVC (dovi_tool `inject-rpu`, hdr10plus_tool `inject`), checked frame by frame and
  remuxed. When frames are added or removed (frame-rate change, a script that changes the count) dynamic metadata
  can't follow: static HDR is kept and the reason is said.
- **HDR → SDR** of a script's video: the tone mapping knows the frames are PQ/HLG BT.2020 (FFmpeg `setparams`,
  explicit `--vpp-colorspace` input colours on the GPU); no HDR parameter reaches the encoder.
- **Dolby Vision recognised by TVs and players**: mkvmerge (MKVToolNix, now in every package and in the Docker image)
  writes the container's Dolby Vision configuration record that FFmpeg leaves out (x265, injected RPUs); the video is
  remuxed with every frame's original time, language, name and static HDR10 metadata, MP4 gets the record through
  FFmpeg. Injected metadata is remuxed by mkvmerge too: FFmpeg can't time a raw HEVC stream (that remux failed).
  Settings → Components installs MKVToolNix's own builds (Windows portable zip: only mkvmerge.exe; Linux x64 AppImage:
  mkvmerge with its libraries, for systems with glibc 2.14 or newer).
- The editor and the log list which HDR metadata is kept and how.

**Customization editor (the pencil), rebuilt**
- Tabs: **Preset** · Trim · Video · Audio · Subtitles · Filters · Output · Preview. The Tracks tab is gone: each kind of
  stream (video, audio, subtitles, attachments) is listed, kept or left out, ordered and labelled in its own tab, and
  external files can be added from any of them. Chapters and attachments are in Output.
- **Explicit settings only**: when the editor opens, what the profile would choose by itself (tracks, audio codec,
  encoder and bitrate of each track, subtitle formats, container, the quality value and speed preset behind a quality
  level) is written into the fields; a profile or preset can only be imported (Preset tab: "Import into the fields").
- **Picking a profile in the Video tab** asks first, then resets the video parameters to what the profile allows
  (e.g. Blu-ray AAC → H.264 8-bit, never HEVC) and lets it choose the audio and subtitle formats again.
- **Video**: sub-tabs General · Quality and speed · and one page per group (rate control, GOP, analysis, colour/HDR,
  profile, performance, input/output, other) with **every** parameter of the encoder that will run — FFmpeg's
  encoders (x264/x265/SVT-AV1, NVENC, QSV, AMF, VA-API, Vulkan, VideoToolbox) and rigaya's NVEncC / QSVEncC / VCEEncC
  — read from its own help, each with its value field and description. Options KnA sets itself are not listed twice.
- **GPU encoders only when the GPU is there** (the hardware test must have passed on it; on the server, its own GPUs).
- **Audio and Subtitles are tab views**: one tab per track of the output file (also with a single track), labelled with
  what it becomes ("#1 ita → Opus"); no track lists left. Each audio tab holds everything about its track: language,
  title, delay, default/forced, codec, the exact encoder (qaac, libfdk_aac, AudioToolbox, fdkaac, FFmpeg's aac,
  libopus…), bitrate, every parameter of that encoder only, and **its own audio filters** (volume, loudness
  normalisation, channels/downmix, sample rate, custom) — no longer job-wide in the Filters tab. **+** next to the tabs
  adds a track of the file or of an added file, duplicates the current one or adds external files; **✕** on a tab
  removes it; **← →** set the order in the output file. **Duplicate track**: the same source track twice with
  independent settings (e.g. Italian in Opus and in Vorbis, a subtitle as ASS and as SRT), the copy titled with its
  codec ("Italiano (Vorbis)"); fdkaac/qaac, VapourSynth script audio and OCR handle every copy. Subtitles: the same
  structure, with format, burning and the OCR editor in each tab. Desktop and web.
- **Filters**: the real **GPU filters** of the encoder — FFmpeg's (scale_cuda, vpp_qsv, denoise_vaapi, libplacebo…,
  frames uploaded to the GPU right before the encoder) or rigaya's --vpp-* — and a **VapourSynth / AviSynth+ filter
  list** like StaxRip's (QTGMC, Bwdif, IVTC, KNLMeansCL, DFTTest, SMDegrain, neo_f3kdb, CAS, LSFmod, AWarpSharp2,
  DeHalo_alpha, resize, crop, levels, grain…) with a form for each filter; the script is written from the list, or by hand.
- **Output** offers only the containers that can hold every final stream (e.g. no MP4 with FFV1, no WebM with FLAC).

**GPU-first video with NVEncC / QSVEncC / VCEEncC**
- **The frame stays on the GPU**: KnA's filters become the encoder's own GPU filters, so the encoder reads the file
  itself (`--avhw`; `--avsw` for formats its GPU cannot decode) even with filters: deinterlace (`--vpp-bwdif`), crop,
  HDR → SDR (`--vpp-colorspace hdr2sdr`, Hable / Mobius / BT.2390), denoise (`--vpp-hqdn3d`, the same values as
  FFmpeg's hqdn3d), deband, resize (`--output-res` + Lanczos), sharpen (`--vpp-cas`), burned subtitles
  (`--vpp-subburn`, text and PGS) and the trim (`--trim`, exact frames). Every option checked against the official
  option documents of NVEncC 9.41, QSVEncC 8.38 and VCEEncC 9.23.
- **No silent fallback**: the Filters tab shows where each step runs (GPU / CPU) and why; a filter without a GPU
  equivalent (custom FFmpeg filters, frame-rate change, HLG tone mapping, rotation, VFR trim…) is named in the
  editor, the warnings and the log, with the GPU filter to use instead where there is one.
- **Scripts read by the encoder**: VapourSynth / AviSynth scripts go straight to the encoder (`--vpy` / `--avs`,
  `--vsdir` for the portable VapourSynth on Windows) instead of vspipe → FFmpeg → pipe; a catalogue chain made only
  of filters the GPU has too (Bwdif, crop, resize, CAS, bit depth) runs on the GPU without the script. CPU-only
  filters (QTGMC, SMDegrain…) stay in VapourSynth and each shows its GPU alternative (`--vpp-rtgmc`,
  `--vpp-degrain`, `--vpp-nlmeans`…) with a **"Use the GPU filter instead"** button.
- **The script is always shown**: the whole picture chain as a VapourSynth script, each step marked with where it
  runs (Filters tab).
- **Speed / quality profiles** per encoder — Best quality, Balanced, Fast — built on StaxRip's defaults and moved
  towards GPU work (P7 + UHQ tune, lookahead, temporal AQ, `--split-enc` for HEVC/AV1 on NVENC; QSV/AMF presets with
  pyramid B-frames / VBAQ / pre-encode), explained and editable. **Starting values from the detected GPU** (newer
  generations with hardware AV1 start one step more careful); **AV1 only where the GPU encodes it in hardware**.
- **Optional GPU mini benchmark**: a 10-second 1080p clip encoded with each profile gives this job's expected time
  with each one and the suggested profile (Video → Quality and speed). Desktop and web.
- **VapourSynth in every package** (Windows x64/ARM64, Linux x64/ARM64, macOS, Docker): a portable Python 3.13 with
  VapourSynth R83, vsjetpack and every plugin of the filter catalogue (official wheels, fixed versions, checked by
  loading them when installed), nothing installed on the system; on Linux/macOS KnA writes VapourSynth's
  configuration at run time, so the folder can be moved. The catalogue's QTGMC, SMDegrain, DFTTest, LSFmod →
  FineSharp, AWarpSharp2, DeHalo_alpha, f3kdb and grain now use vsjetpack (the old havsfunc functions are gone);
  "NLMeans (CPU)" added for computers without OpenCL; filters whose plugin is missing are marked. L-SMASH's index
  goes to KnA's folder, not next to the video.
- **VapourSynth reads the video of CPU encodes** (like StaxRip; Settings → Processing, on by default): the script is
  the frameserver and KnA's filters follow. GPU encoders keep their GPU decoding; HDR, variable frame rate,
  interlaced, rotated and anamorphic sources, discs and MPEG streams stay with FFmpeg's reader, and the editor and
  the log say which one reads the video and why.

**Segmented encoding and progress**
- Encodes that can't be written as resumable pieces (encoders without forced keyframes) use the segment logic with one
  worker: a stop or crash only loses the segment being encoded.
- Parallel segments as a steady pool (like av1an): at least three segments per worker, varied lengths, shorter ones at
  the end and staggered first starts, so the encoders don't all start and finish together.
- The queue card's bar follows every step with its name: OCR and AI model downloads with their percentage, joining,
  result check; steps that can't be measured show a moving bar. Desktop and web.

**AI assistant: guided set-up**
- Settings → AI → "Guided set-up…" (and in the assistant when no model is chosen): which program runs the model,
  how to install and start it, address and key with a connection check that says what is wrong in plain words
  (not running, wrong port, key needed, missing /v1), text model with a real test question, optional vision model,
  summary. Desktop and web.

**Preset wizard, detailed**
- Up to 20 questions, only the ones that apply: what the result is for, kind of picture (tune), codec, encoder (only
  working GPUs), 8/10-bit, how the quality is decided (level, CRF/CQ value, bitrate or file size), resolution, HDR,
  picture clean-up, container, audio codec / bitrate / channels / loudness, languages to keep, commentaries,
  subtitles, external subtitles, OCR, segmented encoding; then a summary of what the preset will do. Same steps on
  desktop and web.

**Editor**
- One tab per kind of stream: Tracks · Trim · **Video** · **Audio** · **Subtitles** · Filters · Output · Preview. Every
  setting is in one place: the quality level and the hand-set rate control are a single choice; codec and bitrate of each
  audio track, format and burning of each subtitle moved from Tracks to their tabs.
- **Every parameter of every program**: the options of the encoder that will run (FFmpeg encoders, NVEncC/QSVEncC/VCEEncC),
  of the audio encoders (FFmpeg, fdkaac, qaac), of the subtitle encoder and of the container are read from the program's
  own help, searchable, with their allowed values; or written as text.
- **Maximum file size**: the video bitrate is computed from the size minus audio (copied tracks at their real bitrate),
  subtitles and container overhead, with a 3 % margin; a size larger than the video needs is capped.
- **Size estimate** (compressibility check): a few seconds encoded in several places predict the final size.

**Trim**
- Thumbnails load first and in parallel (HDR tone mapped), a hover preview follows the pointer, the frame fits the window.
- **Trim** button on every job: the cut alone, without the advanced editor (also in the web UI).

**Subtitle OCR (like Subtitle Edit)**
- Blu-ray picture subtitles (PGS) become text: KnA decodes the pictures itself and reads them with **Tesseract 5** and the
  language model of the track (official tessdata_best, downloaded on first use). Per track ("Text (OCR)" in the Subtitles
  tab), for every file ("Convert picture subtitles to text" in the settings and presets), or as a standalone
  "OCR → .srt" export. MP4 and players without PGS support get real subtitles.
- Settings → Components: Tesseract (Windows: the same package Subtitle Edit uses; Linux/macOS: system package,
  installed by the Linux installer and in the Docker image) and the models of 12 languages. Windows packages include
  Tesseract; every package includes the Italian and English models.

- **DVD subtitles (VobSub)** too, from MKV, VOB/MPEG and .sub/.idx: KnA decodes the pictures with their palette.
- **OCR editor**, Subtitle Edit's OCR window improved: every picture next to its text, confidence colours and a "lines to
  check" filter, italics per line, reading again only the selected lines, find/replace (also regex), Enter = keep and
  next, then "Save SRT" or "Use in this job" (the SRT replaces the picture track). Desktop and web.
- **Italics**: Tesseract 4/5 no longer reports font styles, so KnA measures the slant of the letters on the picture and
  writes `<i>` by itself.
- **PaddleOCR** (PP-OCRv6, the standalone build Subtitle Edit uses) as a second engine, CPU or NVIDIA GPU, Windows and
  Linux x64; its 7-Zip packages are opened by a new **archive engine**: 7-Zip's own program inside KnA's folder,
  nothing installed on the system.

**Automation**
- Commands after each job and after the queue, with macros ({output}, {status}, {done}…).
- Command line: `kna-server --encode <files> [--preset …] [--size MB] [--trim a-b] …`, `--list-presets`.

**Working files and updates**
- Working files next to the source video (hidden `.kna-work`: temporary files, parallel segments, resumable pieces):
  same disk as the video, nothing big on the system drive; read-only folders and discs use the data folder by themselves.
  Removed when the job is done or taken out of the queue; never picked up as a source.
- **Automatic updates** built in: checked once a day, installed by KnA itself when the program folder may be written
  (no scripts, no PowerShell, no helper program from a temporary folder, SHA-256 of the package checked — what
  antivirus/EDR products such as Sophos MDR flag is not there). Without permission (Program Files without
  administrator, /opt/kna, Docker) it only tells you. Servers running as a service restart into the new version when
  the queue is idle.

**Releases and installation**
- One complete package per system: 9 downloads instead of about 26 (KnA-Windows-x64.zip, KnA-macOS-AppleSilicon.zip,
  KnA-Linux-x64.tar.gz, KnA-Server-…); fdkaac for the component manager in a separate "components" pre-release. The
  in-app updater of 3.2.1 and older does not know the new names: download 3.3.0 once by hand.
- **Every package complete** (CLAUDE.md): Tesseract built statically for Linux and macOS, FFmpeg built by KnA inside
  `KnA.app` (macOS 15+, no Homebrew needed), the archive engine (7-Zip) and the OCR
  models everywhere, x64 tools in the Windows on Arm package. Only PyTorch (AI upscaler) and PaddleOCR stay outside:
  KnA offers them with one click where they are needed.
- Docker: ready-made image `ghcr.io/konjikinoyami1991/kna` (amd64 + arm64), PUID/PGID/UMASK, GPU groups joined
  automatically; guides for Synology, QNAP, UGREEN, Unraid, Portainer (docs/DOCKER.md).
- Linux/LXC installer uses the complete package (FFmpeg and GPU encoders included); Windows server as a service
  (deploy/install-windows-server.ps1).

### Italiano

**⚠️ Breaking changes: che cosa cambia rispetto alla 3.2.1 e precedenti**
- **Aggiorna a mano, solo questa volta.** I pacchetti hanno nomi nuovi, che l'aggiornamento interno delle vecchie versioni non conosce.
  Scarica il pacchetto giusto o usa il comando di installazione: impostazioni e preset restano. I server Linux si aggiornano con `kna-update`, come sempre.
- **Mac: serve macOS 15 o successivo** (prima 14). Con macOS 14 resta alla 3.2.1.
- **Pacchetti che non ci sono più**: il server per Mac (usa Docker) e per Windows su Arm, e i pacchetti piccoli senza i programmi. C'è un
  solo pacchetto completo per sistema.
- **Il server web chiede un account.** `KNA_PASSWORD` diventa la password dell'amministratore `admin`. Un server che non aveva password
  chiede di creare l'amministratore alla prima visita, e fino ad allora rifiuta gli script e chiunque altro: apri la pagina subito dopo
  l'aggiornamento. Con `KNA_AUTH=off` resta senza account.
- **Docker**: il `docker-compose.yml` di esempio usa l'immagine già pronta invece di costruirla, e gira come utente 1000 invece che come
  root (`PUID` / `PGID`). Un tuo compose più vecchio continua a funzionare così com'è.
- **Lo stesso preset può dare un risultato diverso**: le bande nere ora vengono tagliate da sole (si spegne in Filtri → Ritaglio), i
  sottotitoli a immagini che il contenitore non può tenere diventano testo con l'OCR invece di essere lasciati fuori, e con una scheda
  grafica l'encoder è NVEncC, QSVEncC o VCEEncC quando c'è, non più quello di FFmpeg.

Al primo avvio su Mac, macOS ferma l'app: Impostazioni di Sistema → Privacy e sicurezza → Apri comunque.

**Convertitore audio, prima parte** (desktop e web)
- **Trascina un album, una cartella o un'intera discografia**: ogni album diventa un job (le cartelle `CD1` / `Disc 2`
  restano insieme, tracce in ordine naturale) e le tracce vengono convertite in parallelo (una per core) con **una barra
  per traccia**. Una cartella con musica e senza video, o un file audio che non appartiene a nessun video, è musica da
  sé; il pulsante "Musica" apre le impostazioni (degli album selezionati o della nuova musica) e aggiunge musica.
- **Formati**: FLAC (livello 0–12), ALAC, WAV (RF64 oltre 4 GB), AIFF, WavPack, Opus, AAC (qaac / fdkaac se presenti,
  altrimenti FFmpeg), MP3 (LAME VBR V0–V5 o CBR), Vorbis e **copia**.
- **Da sola**: tag mantenuti (anche quelli di stream degli Ogg), copertina incorporata dove il formato la supporta (Opus /
  Vorbis con un `METADATA_BLOCK_PICTURE`) o presa dalla cartella (`cover.jpg`, `folder.jpg`…, anche per le cartelle dei
  dischi) e copiata accanto all'album; frequenza, bit e canali mantenuti se il formato li regge, altrimenti ridotti con
  **ricampionamento SoX** (se FFmpeg ha libsoxr) e **dither triangolare** a 16 bit; DSD in PCM a 88,2 o 176,4 kHz; lossy → lossy
  e lossy → lossless segnalati chiaramente, **prima di Avvia**: sull'album e sopra la coda, con i nomi degli album e
  “Copia senza ricodificare” a un clic.
- **Robusta**: le uscite lossless sono **verificate campione per campione** (MD5 del PCM decodificato), scritte con un
  nome temporaneo e rinominate solo a fine conversione; spazio e permessi di scrittura controllati prima; errori di
  decodifica segnalati traccia per traccia; un album fermato riprende dalle tracce mancanti; i file esistenti non
  vengono mai sostituiti se non richiesto.
- **Nomi**: accanto all'album come "Album [FLAC]", in una cartella di destinazione o da un modello
  (`{albumartist}/{year} - {album}/{disc}{track} - {title}`) reso valido per chiavette FAT32 / exFAT.
- **Modalità client**: gli album del computer vengono convertiti dove sono se il server condivide la cartella,
  altrimenti caricati (con le immagini di copertina) e l'album convertito torna nella cartella di destinazione; il
  server cancella l'album caricato quando è tornato a casa.

**Coda e modalità client: correzioni**
- Il programma desktop poteva chiudersi da solo se la coda cambiava mentre si aggiungeva un file.
- **Avvia premuto mentre i file sono ancora in viaggio** verso il server viene ricordato: ognuno è codificato appena arriva
  (Ferma lo annulla). Prima restavano sul server ad aspettare per sempre.
- Un lavoro rimosso durante la sua analisi non ricompare più nella lista, e non si perde più nulla di ciò che succede mentre
  si apre il collegamento al server.

**Colori e durata giusti con NVEncC, QSVEncC e VCEEncC**
- I colori propri del video (gamma completa, BT.601 in HD come scrivono molti telefoni, BT.709 in SD) vengono detti all'encoder;
  prima erano indovinati dalle dimensioni e potevano uscire leggermente sbagliati. Lo stesso con il processore e VapourSynth, che li
  perdeva.
- I fotogrammi al secondo variabili su AMD e il VC-1 di Windows su NVIDIA mantengono la durata, e la durata di ogni video fatto da
  questi encoder è confrontata con la sorgente: se è sbagliata KnA ricodifica per un'altra via, oppure lo dice.
- **I film in AV1 con una scheda grafica che non decodifica l'AV1** (Mac M1 e M2, vecchie NVIDIA) si fermavano subito: ora li legge
  il processore, e la scheda dove il test dell'hardware l'ha vista riuscirci.
- **Pacchetti**: l'upscaler AI funziona nell'app per Mac (mancava il suo script) e usa i modelli già dentro i pacchetti Windows e Linux
  invece di riscaricarli; l'app per Mac apre le immagini DVD (ISO).
- **Su Mac** la finestra non si blocca più alla fine del test di compatibilità, e il processore e il suo encoder video, che hanno
  lo stesso nome, si distinguono.
- **placebo.Deband** (VapourSynth) funziona su Mac, dove al pacchetto mancava il driver Vulkan, e accetta i film a 10 bit su ogni sistema.
- **Test di compatibilità**: il confronto fra le immagini dice quanto dura un film con le stesse impostazioni accurate, non più accanto al
  tempo di quelle normali; su Mac il rapporto dice il nome della scheda grafica.
- **Video con larghezza o altezza dispari** (853x481, dal web): non li decodifica più la scheda grafica, che li sbaglia (su NVIDIA
  l'immagine usciva visibilmente diversa). Dove il formato vuole misure pari si ripete l'ultima colonna o riga sul bordo, e KnA lo dice:
  prima tutta l'immagine veniva ridimensionata per un pixel. Ai formati 4:2:2 (ProRes, DNxHR) basta la larghezza pari, quelli 4:4:4
  tengono le misure.
- Con questi encoder, quando aiuta FFmpeg, KnA ora dice dove si decodifica davvero il video: sulla scheda grafica o sul processore.

**La finestra principale a schede** (desktop e web)
- La lunga colonna di impostazioni a destra ora mostra **un gruppo alla volta**: dove va, limiti e musica in modalità rapida; preset,
  video, qualità, audio e sottotitoli, altro in Pro. Cosa farà KnA e i pulsanti restano sempre in vista in fondo.
- L'hardware, il test di compatibilità e l'autocontrollo sono dietro **"Questo computer"** nella barra in alto ("Hardware" nella pagina web).
- **La musica in Pro come i video**: in cima alla colonna si passa da Video a Musica. Formato (codec, VBR / CBR, frequenza, bit, canali),
  suono, tag e cartelle a mano, una scheda ciascuno, con la frase che dice cosa uscirà e i puntini d'oro; si salva come preset o come
  predefinito. Con film e album nella stessa coda ognuno prende solo le sue impostazioni.
- Un **puntino d'oro** segna le schede in cui qualcosa è cambiato rispetto al preset scelto per ultimo, o ai tuoi predefiniti se non
  ne hai scelto uno; una riga in fondo dice che cosa. In Pro KnA ora **dice in una frase che cosa uscirà**, come in modalità rapida.
- I tre profili fatti per il tuo computer sono **riquadri** in cima alla scheda dei preset, con quanto dura un film di due ore (o che
  non è ancora stato misurato). Codec, encoder, risoluzione, qualità e sottotitoli sono **pulsanti, tutti in vista**, invece di menu da aprire.

**KnA si controlla da sé** (desktop e web)
- Poco dopo l'avvio e una volta al giorno KnA guarda i suoi programmi (mancanti, o che non si avviano), le sue cartelle, lo spazio e
  la salute dei dischi, la scheda grafica e il suo driver, e **dice che cosa non va, perché e che cosa fare**: nella finestra
  principale, nella panoramica della pagina web (amministratori) e nel log del server. L'avviso sparisce con la sua causa, o con
  "Non dirmelo più". È leggero, mai durante una conversione, e non invia nulla.

**Pagina web: panoramica** (server)
- La pagina si apre su una **panoramica**: il file in codifica con la sua immagine, il tempo alla fine della coda, cosa c'è da
  controllare, gli ultimi risultati con lo spazio risparmiato e il download, lo spazio sui dischi, processore e memoria della
  macchina (amministratori). I comandi stanno in una barra laterale.
- **Telefono**: la pagina era più larga dello schermo, con pulsanti e accesso tagliati; ora ci sta, con la barra in basso.

**Sistema i tag: Autotagger MusicBrainz** (desktop e web)
- "Sistema i tag…" nel pannello musica: KnA cerca un album su **MusicBrainz** in base ai tag e alle durate delle tracce
  (il nome della cartella se non ha tag) e mostra le edizioni compatibili, la migliore per prima, con un punteggio e ✓
  quando la corrispondenza è sicura (stesso numero di tracce, ogni durata entro 5 s).
- Ne scegli una, vedi ogni file accanto alla traccia che diventa, cambi album, artista dell'album, data o qualsiasi
  titolo, poi scrivi. I tag vengono scritti in ogni formato come li scrive MusicBrainz Picard (FLAC / Ogg / Opus, MP3,
  M4A, WavPack / APE, WAV, AIFF, DSF), ID MusicBrainz compresi; ogni file viene taggato su una copia che lo sostituisce
  solo a lavoro finito.
- **Copertina**: l'immagine frontale dell'edizione dal Cover Art Archive viene aggiunta dove l'album non ne ha
  (`cover.jpg` e dentro i file), senza mai sostituirne una presente.
- **Dal suono**: quando i tag non dicono nulla di utile, KnA riconosce la musica con le impronte **AcoustID**
  (`fpcalc` di Chromaprint è in ogni pacchetto). AcoustID richiede una chiave applicazione gratuita, che ognuno (o l'admin del server) registra su
  acoustid.org/new-application e incolla nella finestra; dal 2027 ogni persona
  collega una volta il proprio account gratuito dalla stessa finestra.
- **Annulla**: ciò che i file avevano prima viene conservato, e ogni scrittura si può ripristinare dalla lista sotto.
- **Da solo**: "Sistema i tag da MusicBrainz quando la corrispondenza è sicura" nelle impostazioni musica (e in una
  regola Subsonic) tagga ogni album convertito senza domande quando la corrispondenza è sicura; altrimenti non scrive
  nulla e il job lo dice.
- Le regole di MusicBrainz vengono rispettate da sole: una richiesta al secondo, uno User-Agent che dice chi è KnA.
  Nessun account né chiave.

**Ferma e riprendi con NVEncC / QSVEncC / VCEEncC**
- Una codifica fermata o interrotta da un crash continua dall'ultimo gruppo completo di fotogrammi invece di ripartire da capo, senza perdere velocità.
- Anche un server senza spazio per il risultato può usare questi encoder: il video torna a pezzi mentre viene scritto.

**KnA va bene per il tuo dispositivo?** (desktop e web): un pulsante prova KnA sul tuo computer o server e risponde con parole
semplici: cosa funziona, cosa no, se la scheda grafica aiuta, quanto ci vuole per un film di due ore in Full HD e in 4K.
Non viene inviato nulla: il rapporto è un file che puoi condividere tu.
- Fa anche dei **lavori completi**: un piccolo film con due lingue, sottotitoli, un font e capitoli passa per la modalità rapida, il
  remux in MKV e MP4, l'estrazione di ogni traccia, i sottotitoli impressi e letti con l'OCR, i filtri VapourSynth, una
  conversione fermata e ripresa e una cartella controllata; un album in un solo file con il suo foglio CUE diventa tracce FLAC, Opus
  e AAC; ogni risultato viene riaperto e confrontato con l'originale.
- **Video di ogni tipo**: un DVD, un vecchio Blu-ray (VC-1), un video ruotato del telefono, una registrazione dello schermo, VP9 e AV1 dal
  web, ProRes e H.264 a 10 bit vengono convertiti e guardati accanto al loro originale: stessa immagine, dritta, stesse proporzioni, a
  tempo. **Il 4K è misurato**, non più ricavato dal Full HD (solo un processore lento riceve ancora una stima, segnata "≈").
- **Tre profili qualità per il tuo computer**: "Questo computer — Veloce", "Equilibrato" e "Qualità massima" sono pronti tra i preset. Il
  test ne misura la velocità su ogni scheda grafica: così usano la scheda più rapida e lasciano da parte le impostazioni dell'encoder
  che non fanno risparmiare tempo; senza test funzionano lo stesso. Ognuno dice quanto dura un film di due ore. Le tue impostazioni e i tuoi
  preset non vengono toccati.

- **Corretto** (scoperto da queste prove): la conversione con il processore perdeva la fine dei video i cui tempi non partono da zero:
  mezzo secondo del file di un DVD, 1,4 secondi o più di una registrazione TV; codificando a segmenti, un pezzo per ogni segmento. Un
  video che comincia dopo il suo audio non passa più avanti, e uno con fotogrammi irregolari (telefoni, registrazioni dello schermo)
  tiene i suoi tempi invece di essere pareggiato.

**Controllo hardware**: `KnA --check-hardware` prova sul tuo PC gli encoder della GPU, i loro filtri, HDR10+ / Dolby Vision e la
misura della qualità con clip che si crea da solo, e scrive un solo rapporto (senza nomi né cartelle tue).

- **Corretto**: con nomi dei file scelti da te (senza le `[…]` di KnA) e i risultati accanto ai sorgenti, una cartella controllata
  riconvertiva i propri risultati all'infinito; una con i risultati nella cartella stessa non convertiva nulla; e le cartelle il cui
  nome cominciava soltanto come quella dei risultati o come `_done` venivano ignorate.
- **Corretto**: KnA chiuso o riavviato mentre convertiva un file di una cartella monitorata: ora il file viene finito da solo (a meno
  che tu non avessi fermato o messo in pausa la coda) e poi spostato o eliminato come dice la cartella; prima aspettava un
  Avvia e restava lì. Una condivisione non ancora montata all'avvio di KnA non perde nulla.
- **Corretto**: un film di una cartella monitorata diviso in parti veniva spostato o eliminato dopo la prima parte, e le altre
  fallivano. Ora un originale se ne va solo quando tutto ciò che ne deriva è finito e i risultati ci sono, durano quanto
  lui e non hanno perso nulla per strada (Dolby Vision, HDR, una traccia che non ci stava…); altrimenti resta, e il lavoro dice perché.
- **Corretto**: con un server KnA, un file in una cartella condivisa o un album poteva finire in coda due volte se la connessione
  cadeva nel momento sbagliato e premevi Riprova.
- **Corretto**: l'app desktop chiusa proprio mentre un server KnA finiva di ricevere un file lo rimandava all'avvio dopo, e il
  primo risultato non tornava mai.
- **Corretto**: una codifica su CPU (x265) di un sorgente Dolby Vision perdeva i dati Dolby Vision senza dirlo; e un sorgente con
  HDR10+ tagliato sia all'inizio sia alla fine andava in errore.
- **Corretto**: l'OCR dei sottotitoli non leggeva nulla con il Tesseract dei pacchetti di KnA (e con le lingue scaricate), e un
  sottotitolo a immagini senza testo fermava tutto il lavoro.
- **Corretto**: la firma di `KnA.app` non era valida (macOS può definire "danneggiata" un'app così, una volta scaricata); ora ogni
  pacchetto Mac viene controllato dopo averlo estratto.
- **Corretto**: con le versioni attuali di NVEncC, QSVEncC e VCEEncC l'editor non proponeva i preset dei loro filtri GPU.

**Programmi interni più nuovi**: VapourSynth R83 con i suoi plugin, Tesseract 5.5.6, PaddleOCR 3.7.0 con i modelli PP-OCRv6, x265 4.4 e LAME 4.1 (Mac);
l'immagine Docker è basata su Ubuntu 26.04 (Mesa 26, driver Intel più recenti).
- La finestra desktop è costruita su Avalonia 12.
- I preset lenti di x265 4.4 filtrano da soli l'immagine prima di codificarla (MCSTF): KnA lo tiene spento, con qualunque
  FFmpeg. Chi lo vuole scrive `-x265-params mcstf=1` nelle opzioni aggiuntive.

**foobar2000: la tua copia, trovata da sola** (desktop e web)
- Impostazioni → foobar2000 trova il foobar2000 sulla macchina (registro di Windows e cartelle predefinite, una copia
  portable che indichi tu, `/Applications` su macOS, il prefisso di Wine su Linux) e mostra versione, build 32/64 bit,
  profilo, i componenti che hai installato e i formati che aggiungono (TAK, OptimFROG, SACD, musica di videogiochi e
  tracker…). KnA non distribuisce mai foobar2000 (la sua licenza permette solo gli installer non modificati) e dice
  chiaramente quando non c'è.
- Un file che FFmpeg non legge (OptimFROG…) viene decodificato dal tuo foobar2000 tramite **foo_kna**, il componente
  compagno di KnA, con i suoi tag, bit per bit; KnA avvia foobar2000 nascosto quando serve. foo_kna è incluso nei
  pacchetti Windows (build 32 bit, 64 bit e ARM64EC di foobar2000 v2): Impostazioni → foobar2000 → "Installa foo_kna".
- **Invia a KnA**: in foobar2000, clic destro su file o su una selezione di playlist → "Send to KnA" li apre in KnA;
  **"Send to KnA for"** li converte per una destinazione di KnA (telefono, autoradio, archivio, server musicale). Di un
  album tagliato da un foglio CUE si convertono solo i brani selezionati. Anche con l'app collegata a un server KnA.
- **Risolto**: con Navidrome i risultati non si potevano rimettere accanto agli originali: se "Report Real Path" è spento, dà percorsi
  inventati dai tag. Ora KnA ritrova ogni originale dal contenuto, anche via SFTP e SMB.
- **Risolto**: una regola automatica di una libreria Subsonic metteva gli album in coda senza avviarla. KnA ora è provata con i veri Navidrome e gonic.
- **Risolto**: un album la cui cartella si chiama come molti rilasci ("Artista - Album (1977) [FLAC]") veniva preso per una cartella
  prodotta da KnA e saltato senza dire niente. Ora si salta solo la cartella che KnA ha creato accanto alla sua sorgente.
- **Risolto**: i file audio passati a KnA da "Send to KnA", da "Invia a" del sistema o dalla riga di comando ora finiscono in
  coda come musica (prima venivano ignorati); un foglio CUE inviato a un server KnA porta con sé la sua immagine audio.
- **Tag dei file TAK, TTA e OptimFROG**: "Sistema i tag" li legge, li scrive e li annulla tramite il tuo foobar2000. Un
  interruttore in Impostazioni → foobar2000 gli fa scrivere i tag di tutti i formati, con i nomi dei campi di foobar2000.
- **Anche foobar2000 per Mac**: foo_kna è nei pacchetti macOS (Apple Silicon e Intel) e si installa allo stesso modo.
- Un foo_kna più vecchio si aggiorna da solo quando KnA avvia foobar2000, oppure con "Aggiorna foo_kna".
- **DSP di foobar2000 durante la conversione**: il pannello musica può applicare a ogni traccia la catena di
  riproduzione di foobar2000 o uno dei tuoi preset DSP (resampler, dither…).
- **Radarr, Sonarr e Lidarr**: Impostazioni → Radarr, Sonarr, Lidarr. KnA converte da sola ciò che importano, secondo regole
  decise da te (tag, qualità, codec, risoluzione, HDR, dimensione, tipo di serie, lingue, formati personalizzati…), mette il
  risultato al posto dell'originale, accanto o altrove, e avvisa l'app, che mantiene qualità e cronologia. Regole proposte
  a partire dalla tua libreria, una prova che non cambia niente, conversione di ciò che c'è già, rilasci con immagine unica + CUE
  divisi in tracce per Lidarr. Un risultato più grande, incompleto o con un avviso non sostituisce mai l'originale da solo. Su
  un server un webhook (KnA lo aggiunge con un clic) fa partire tutto subito; il desktop controlla ogni 10 minuti, oppure
  gestisce le app del suo server.
- **I tuoi preset del convertitore**: Impostazioni → foobar2000 elenca i preset del convertitore di foobar2000 (2.26 e
  successivi) e li importa come preset musicali di KnA: formato e qualità di ogni encoder incluso e delle righe di comando
  note, profondità in bit, schema dei nomi, ReplayGain e catena DSP. Ciò che in KnA non è uguale è detto prima.

**Librerie Subsonic dall'app desktop collegata a un server KnA** (client mode)
- **SFTP con una chiave SSH**: alla cartella di una libreria via SFTP si può accedere con una chiave privata (OpenSSH, PEM o
  PuTTY, anche con passphrase) invece che con la password. Il desktop legge il file della chiave dov'è; su un server la chiave
  resta lì e non torna mai al browser.
- "Da una libreria Subsonic…" sfoglia le librerie del **tuo account sul server**; le legge e converte il server (la
  password della libreria non esce mai da lì) e gli album **tornano nella cartella di output di questo computer**, anche
  se nel frattempo era spento, poi vengono cancellati dal server. Se si riscrive solo nella libreria, non torna nulla.
- Impostazioni → Librerie Subsonic mostra, prova, esegue e modifica le **regole automatiche del server** finché sei
  collegato.
- Un server più vecchio, o un account senza librerie, viene detto chiaramente.

**Librerie Subsonic: regole automatiche** (desktop e web)
- Una regola **converte da sola i nuovi album di una libreria** che soddisfano le sue condizioni: tipi di file, almeno
  una certa profondità di bit / frequenza, genere, artista, solo album di una playlist. Converte con una destinazione
  rapida (telefono, auto…) o con le impostazioni musica del momento, e mette i risultati nella cartella di uscita,
  accanto agli originali o in entrambi.
- KnA controlla la libreria di tanto in tanto (da 15 minuti a 7 giorni: l'API Subsonic non può avvisarlo). Una regola
  nuova è **spenta** finché non la accendi, e **"Provalo"** mostra cosa convertirebbe senza convertire nulla. Gli album
  già presenti restano come sono, se non chiedi altrimenti. Ogni album viene convertito una volta sola, anche dopo un
  riavvio.
- Ogni regola tiene un **log**; una libreria offline, una password rifiutata o una libreria rimossa vengono scritte lì e
  si riprova al giro dopo. "Esegui ora" la avvia subito.

**Librerie Subsonic: risultati riscritti via SFTP o SMB** (desktop e web)
- La cartella di una libreria che KnA non può montare si raggiunge col client **SFTP** o **SMB (condivisione Windows /
  Samba)** di KnA: host, utente, password (nel portachiavi / nelle impostazioni del server), condivisione e cartella;
  "Prova la scrittura" la verifica. Niente da installare. La chiave dell'host SFTP viene fissata alla prima prova, e
  una chiave cambiata viene rifiutata.

**Librerie Subsonic, terza parte: risultati riscritti nella libreria** (desktop e web)
- Una libreria può avere la sua **cartella della musica come la vede KnA** (una condivisione montata, un volume Docker,
  una cartella locale): KnA prova che può scriverci, e poi i risultati possono andare **nella cartella di uscita,
  accanto agli originali nella libreria, o in entrambe**. L'API Subsonic non ha l'upload, quindi è l'unico modo.
- KnA trova ogni originale dal percorso dell'API (controllato dalla dimensione), scrive con un nome temporaneo e
  rinomina, non sostituisce mai un originale, aspetta se il server sta scansionando, poi gli chiede di riscansionare.

**Librerie Subsonic, seconda parte: sfoglia e converti** (desktop e web)
- Musica → **Da una libreria Subsonic…**: artisti → album → brani, **playlist**, **preferiti** e **ricerca**; spunta
  album, playlist o singoli brani e vengono convertiti con le impostazioni della finestra Musica (formato, destinazione,
  nomi, cartella di uscita). I brani scelti uno per uno diventano un job per album.
- KnA converte i **file originali** (il `download` dell'API, mai una transcodifica del server): scaricati quando il job
  parte, con una barra, con i nomi che hanno sul server, presa anche la copertina dell'album; un errore inviato al posto
  dell'audio (XML o JSON, anche con HTTP 200) viene detto sulla sua traccia. I download si cancellano quando l'album è
  finito (o tolto).
- Una **playlist** mantiene il suo ordine: una cartella, tracce numerate "01 - Artista - Titolo", e `Playlist.m3u8`
  dentro.
- I risultati vanno nella cartella di uscita (se non è impostata, nella cartella Musica, "KnA"); dal web il risultato si
  scarica dalla coda come per ogni album. Una libreria spenta, tolta o senza password ferma il job e dice perché.

**Librerie Subsonic, prima parte: account e connessione** (desktop e web)
- Impostazioni → **Librerie Subsonic**: qualsiasi server con l'API Subsonic / OpenSubsonic (Navidrome, gonic,
  Airsonic-Advanced, Ampache, LMS…), con utente e password o una **chiave API** OpenSubsonic. Sul desktop la password
  sta nel portachiavi di sistema; sul server resta nelle impostazioni del server e non torna mai al browser.
- KnA accede con **token + salt** dell'API (la password non viene mai inviata); per gli utenti che il server non può
  verificare così (LDAP) o con un'API più vecchia della 1.13.0 ripiega da solo sulla password codificata in esadecimale
  e lo dice.
- **Prova la connessione**: nome e versione del server, versione dell'API, OpenSubsonic o classico, le estensioni, come
  KnA ha fatto l'accesso, e parole chiare per ogni errore (password sbagliata, chiave API non valida, nessun server
  Subsonic a quell'indirizzo, HTTP semplice fuori dalla rete locale…). Sfoglia e converti arrivano dopo.
- Su un server con account ogni utente ha le sue librerie (finestra dell'account → "Le mie librerie Subsonic");
  gli amministratori tengono quelle condivise nelle Impostazioni, e solo loro possono provare una connessione dal server.
  Le password di un utente non arrivano nemmeno al browser di un amministratore, e "Riporta a quelle condivise" tiene
  le librerie dell'utente; un utente che diventa amministratore porta le sue librerie nella lista condivisa.

**Convertitore audio: destinazioni rapide** (desktop e web)
- "Dove va?" nella finestra Musica, e "La musica va su" nel pannello della modalità rapida: **Telefono** (AAC 256 kbps
  .m4a), **Autoradio / chiavetta USB** (MP3 320 kbps CBR, 44,1 kHz stereo, ID3v2.3, copertine ≤ 500 px in JPEG
  baseline, due livelli di cartelle con nomi sicuri per FAT32), **Archivio** (FLAC 8, verificato, ReplayGain
  calcolato), **Streaming / server musicale** (Opus 128 kbps, guadagni R128 calcolati). Una destinazione compila tutte
  le impostazioni (cartella di uscita e "sostituisci" restano); cambiando poi un campo tornano a essere le tue.
- **I tuoi preset musica**: "Salva come preset…" nella finestra Musica conserva tutte le impostazioni (formato, qualità,
  nomi, tag, DSP di foobar2000…) con un nome tuo; la cartella di destinazione resta quella del momento. I preset si
  scelgono dove si scelgono le destinazioni: finestra Musica, modalità rapida, regole Subsonic e menu "Send to KnA for" di
  foobar2000 (dal suo prossimo avvio). Su un server ogni utente ha i suoi, e quelli degli amministratori sono condivisi.
- Una regola Subsonic la cui destinazione o preset non c'è più si ferma e lo dice, invece di convertire con altro.
- Le destinazioni stanno in `quick-destinations.json` con la pagina da cui viene ogni scelta, aggiornate dal
  repository come quelle video.
- **Dimensione massima della copertina** (nuova impostazione): le copertine più grandi diventano JPEG baseline di quella
  misura, mai ingrandite — anche dentro i file Opus / Vorbis.

**Convertitore audio: ReplayGain e normalizzazione del volume** (desktop e web)
- **Tag del volume**: tenuti dalla sorgente (predefinito), **calcolati** o tolti. Calcolati = ReplayGain 2.0 (−18 LUFS,
  picco a campione, `REPLAYGAIN_TRACK/ALBUM_GAIN/PEAK` maiuscoli, protezione dal clipping per i guadagni positivi come fa
  rsgain), misurati su ogni traccia così come verrà codificata (il suo taglio CUE, il suo downmix) con l'ebur128 di
  FFmpeg; il **guadagno dell'album è calcolato sui blocchi di tutte le sue tracce** (BS.1770), non come media delle
  tracce. Album: le tracce con lo stesso tag album.
- **Opus** riceve `R128_TRACK_GAIN` / `R128_ALBUM_GAIN` della RFC 7845 (Q7.8, −23 LUFS) e nessun `REPLAYGAIN_*`; i tag
  ripresi dalla sorgente vengono convertiti nei due sensi (−5 dB tra i due riferimenti).
- **M4A (ALAC / AAC)**: il muxer MP4 di FFmpeg scarta i tag che non conosce, quindi KnA scrive da sé gli atomi freeform
  di iTunes (`----:com.apple.iTunes:REPLAYGAIN_…`); ora anche i tag ripresi dalla sorgente arrivano negli M4A. MP3 /
  AIFF li ricevono come `TXXX` ID3v2, FLAC / Vorbis / WavPack come commenti / voci APE; il WAV non ne ha (detto).
- **Normalizzazione** (facoltativa): ogni traccia, oppure ogni album (tenendo le differenze tra le sue tracce), alzata
  o abbassata a −14 / −16 / −18 / −23 LUFS, mai oltre lo spazio lasciato dai picchi (fondo scala per il lossless,
  −1 dBFS per il lossy); poi dither ai bit di uscita; i tag dicono quanto resta. Copia non viene mai normalizzata.

**Convertitore audio: fogli CUE** (desktop e web)
- **Immagine + CUE divisa in tracce da sola** (`flac`, `wav`, `ape`, `wv`, `tak`, `mp3`… + `.cue`), **esatta al
  campione**: ogni campione dell'immagine finisce in una sola traccia (verificato nei test decodificandole una dopo
  l'altra), i pregap aggiunti alla traccia precedente come fanno EAC e CUETools, una traccia nascosta prima della 1
  più lunga di 4 s tenuta come traccia 00, un breve pregap di silenzio aggiunto alla traccia 1. Ogni traccia ha i tag
  del foglio (titolo, artista, artista dell'album, compositore, traccia / totale, disco / totale, data, genere,
  commento, ISRC, numero di catalogo come barcode, ReplayGain dai `REM`), i tag dell'album dell'immagine restano, il
  suo `CUESHEET` e i capitoli no.
- **Il file sbagliato del foglio trovato da solo**: lo stesso nome con un'altra estensione (`Album.wav` → `Album.flac`),
  maiuscole diverse, un percorso vecchio del PC del rip (`C:\Users\…`), il nome del foglio stesso, l'unico file audio
  della cartella o l'unico abbastanza lungo per il foglio; KnA dice cosa ha preso ("Il foglio CUE indica Album.wav:
  uso Album.flac"). Le durate sono lette dall'intestazione (FLAC, WAV) e ricontrollate con ffprobe prima di tagliare:
  un foglio più lungo del suo file non taglia niente e lo dice, e un file indovinato male viene sostituito da quello
  che corrisponde.
- **Codifica del testo rilevata**: UTF-8 / UTF-16 dal BOM, UTF-8 se valido, altrimenti Windows-1252, -1251, -1250,
  -1253, Shift-JIS, GBK, EUC-KR o Big5, quella che si legge come testo vero.
- **Inoltre**: fogli con più file (tracce separate "noncompliant" di EAC) con ogni file tenuto intero, un foglio dentro
  il file stesso (commento o blocco `CUESHEET` del FLAC, voce APEv2 `CUESHEET` di APE / WavPack / TAK), due fogli dello
  stesso rip (vince quello i cui file ci sono), un CUE trascinato da solo trova il suo audio e un'immagine trascinata
  da sola trova il suo CUE, `REM`, `INDEX 00`, `PREGAP` / `POSTGAP` (non sono nel file: niente da tagliare), tracce dati
  dei CD enhanced escluse.
- **"Copia" resta senza perdita**: il PCM viene tagliato in PCM (stesso formato dei campioni), FLAC / WavPack / ALAC
  riscritti nel loro formato con i campioni verificati identici, APE / TAK / OptimFROG diventano FLAC (detto);
  un'immagine lossy viene tagliata senza ricodifica al frame più vicino (detto). Con gli altri formati le tracce
  tagliate vengono codificate.
- La coda mostra da quale foglio è divisa un album ("CUE: Album.cue").

**Convertitore audio: immagini ISO SACD** (desktop e web)
- **Trascina una `.iso` SACD** (da sola, in una cartella o in una discografia): diventa un album a sé, una traccia per
  ogni traccia del SACD, con il testo del disco come tag (album, artista dell'album, titolo, interprete, compositore,
  editore, copyright, numero di catalogo, data, ISRC, traccia / totale, disco / cofanetto). Per
  impostazione predefinita prende l'**area stereo**; "Dischi SACD" nelle impostazioni musica sceglie quella
  **multicanale** (se il disco non ce l'ha usa l'altra e lo dice). I dischi compressi DST vengono decodificati.
  Un'immagine danneggiata usa la copia di riserva dell'indice, e una `.iso` che non è un SACD, o che non si legge, viene
  detta chiaramente.
- **Copia (il predefinito) tiene il DSD**: ogni traccia esce come file **DSF**, bit per bit quello che c'è sul disco,
  con i tag scritti da sacd_extract stesso (titolo, artista, album, artista dell'album, traccia, disco, data, numero di
  catalogo). I file DSF / DFF vengono copiati così come sono.
- **PCM quando lo chiedi** (FLAC, WAV…): **88,2 kHz** (consigliato) o **176,4 kHz**, 24 bit, ricampionamento SoX; a
  176,4 kHz la banda è tagliata a **50 kHz** come consente lo Scarlet Book, così il rumore ultrasonico del DSD non finisce
  nel file. Il livello resta quello: lo 0 dB di riferimento del SACD esce a −6 dBFS, il margine che il formato ha sopra
  (nessun guadagno, nessun clipping). La stessa strada vale per i file DSF / DFF.
- **sacd_extract** (il fork mantenuto di sacd-ripper, GPL-2.0) è dentro ogni pacchetto e nell'immagine Docker; KnA
  estrae una traccia alla volta durante la conversione, senza scrivere una copia dell'intero disco.

**Pacchetti macOS: FFmpeg compilato da KnA**
- KnA.app ora contiene un suo FFmpeg statico (`build/build-ffmpeg-macos.sh`, Apple Silicon e Intel) al posto di quello
  di Homebrew, che non ha libass (sottotitoli impressi), libsoxr, libvorbis, zimg, aom, rav1e, vvenc, OpenJPEG, Xvid e
  libbluray — e Homebrew non produce più bottle per i Mac Intel né per macOS 14. Stesse funzioni dei pacchetti Windows
  e Linux (BtbN), **libplacebo** compreso: EWA Lanczos, Anime4K, FSRCNNX, HDR → SDR sulla GPU e Dolby Vision profilo 5 →
  SDR con i colori giusti. macOS non ha Vulkan: MoltenVK, dentro il programma, li fa girare su Metal.
- **KnA.app ora richiede macOS 15 o successivo** (prima 14): dieci plugin VapourSynth, tra cui il lettore L-SMASH, sono
  compilati dai loro autori per macOS 15. Su macOS 14 resta alla 3.2.1.
- I pacchetti sono compilati su macOS 26. fdkaac nei pacchetti Mac e Linux si avvia: aveva perso il permesso di esecuzione.
- Quando il video dovrebbe leggerlo VapourSynth ma il suo plugin L-SMASH non si carica, l'editor e il log ora dicono che
  lo legge FFmpeg.

**Tema Golden Darkness** (desktop e web)
- Un tema a sé accanto a Sistema / Chiaro / Scuro (Impostazioni → Tema): nero, oro e cremisi, costruito sul tema scuro.
  Solo colori — non ha bisogno di immagini; il pulsante chiaro/scuro lo considera scuro.

**Modalità rapida e interruttore "Pro"** (desktop e web)
- **Modalità rapida**: trascini il file, scegli dove va — WhatsApp, Telegram, Discord, YouTube, TV / media player,
  archivio — se serve l'account (Discord gratuito / Nitro Basic / Nitro, Telegram gratuito / Premium, WhatsApp video in
  chat / documento) e una dimensione massima, Avvia. KnA sceglie la GPU che produce il codec (la CPU se nessuna lo fa,
  8 bit se la GPU non ha i 10 bit), un contenitore e un codec che la destinazione riproduce, la risoluzione che vale la
  pena a quella dimensione e la dimensione finale come obiettivo (audio, sottotitoli e contenitore compresi). Una frase
  dice cosa farà e da dove viene il limite.
- **Instagram** (Reel, Storia, post nel feed), **Facebook** (video / Reel, Storia), **TikTok** (app su iPhone /
  Android, web), **X** (gratuito, Premium), **LinkedIn** (computer, app), **Snapchat** (Storia / chat, Spotlight), **Pinterest** (app,
  web), **Threads**, **Bluesky**, **Twitch** (Video Producer), **Signal** ed **Email** (Gmail, Outlook: contata la crescita
  del Base64) come destinazioni, **raggruppate per categoria** (Messaggi, Social network, Video e streaming, Casa e
  archivio), con i limiti di
  durata accanto a quelli di dimensione.
- **Anche la durata deve starci**: quando il file è analizzato KnA controlla che stia nel limite con un'immagine
  guardabile (la sua regola pratica: circa 0,045 bit per pixel per fotogramma in H.264, meno per HEVC / AV1). Se non
  ci sta, prima abbassa la risoluzione (fino a 480p), poi **divide il file in parti** ("parte 1 di 5"…) che rispettano
  ognuna dimensione e durata (un video di 3 minuti diventa quattro Storie), e lo scrive sul job insieme a un limite più
  grande della stessa app (per esempio WhatsApp "inviato come documento", Instagram "Reel"). "Se è troppo lungo per il
  limite, dividilo in parti" si può spegnere: allora KnA si limita ad avvisare. Quando non basterebbero nemmeno 20
  parti lo dice e propone un limite più grande o un taglio.
- **I limiti delle app non sono scritti nel codice**: stanno in `quick-destinations.json`, ognuno con la sua fonte e la
  data in cui è stato verificato; KnA aggiorna il file dal repository al massimo una volta a settimana (con "controlla
  aggiornamenti"), così un limite cambiato si corregge senza una nuova release. Un file rovinato o più vecchio viene
  ignorato.
- **Interruttore "Pro"** nella barra in alto: la modalità rapida nasconde l'editor completo (matita, doppio clic), il
  comando e il modulo di codifica; il taglio resta. Una nuova installazione parte in modalità rapida; le impostazioni
  esistenti restano Pro. Salvato per account nel server web.
- **Controllo qualità** (Pro, editor → Video → Controllo del bitrate): qualche secondo sparso sulla parte tenuta viene
  codificato esattamente come farà il job e confrontato con gli stessi secondi resi senza perdite prima dell'encoder
  (stessi filtri, crop, deinterlacciamento e gestione HDR, dimensione originale): **VMAF** se la build di FFmpeg ha
  libvmaf, altrimenti **SSIM**, con un giudizio a parole, il campione peggiore e il bitrate — un numero per
  confrontare preset, livelli di qualità, dimensioni e filtri. I job di NVEncC / QSVEncC / VCEEncC vengono misurati con
  l'encoder di FFmpeg della stessa GPU, e il risultato lo dice.
- **L'app con un comando** su Windows, macOS e Linux (`deploy/install-app.ps1`, `deploy/install-app.sh`): scarica l'ultima
  release, ne controlla lo SHA-256 e la installa per l'utente con la voce nel menu; rilanciato la aggiorna, e
  `--uninstall` / `-Uninstall` la toglie lasciando le impostazioni. L'installer del server Windows dice
  prima di ogni domanda che una release fino alla 3.2.1 non può girare come servizio.
- **Installazione Docker guidata** (`deploy/install-docker.sh`): una procedura chiede la cartella dei video (e una
  facoltativa in sola lettura), la cartella di KnA, porta, password e rete, trova le GPU (render node Intel / AMD, driver
  NVIDIA), installa il Container Toolkit di NVIDIA se Docker non può ancora usare la GPU (i passi documentati da
  NVIDIA), mostra un riepilogo, poi scrive il `compose.yaml` con solo quello che serve — solo bind mount, file del
  proprietario della cartella dei video — avvia KnA e lo aspetta. `--update`, `--uninstall [--purge]`, `--unattended`.
- **Installazione Windows guidata**: `install-windows-server.ps1` senza parametri chiede passo per passo (cartelle dei
  video scritte o scelte in una finestra, create se mancano; cartelle in sola lettura; porta e cartella; password,
  tenuta o tolta in una riconfigurazione; per le cartelle del NAS l'account di Windows del servizio), elenca le GPU con
  il loro driver, mostra un riepilogo e non cambia nulla prima della conferma; le impostazioni attuali sono le risposte
  proposte. Un parametro qualsiasi o `-Unattended` lo lascia senza domande. Corretto strada facendo: lo script parlava
  sempre italiano (in PowerShell il testo italiano `$it` nascondeva la scelta della lingua `$It`).
- **NVIDIA in un container Proxmox da sola**: `kna-lxc.sh` passa i dispositivi `/dev/nvidia*` (una regola udev li ricrea
  a ogni avvio dell'host) e l'installer interno scarica il driver user-space NVIDIA alla versione dell'host e lo
  installa senza modulo del kernel (le opzioni lette dall'installer stesso); `kna-update` lo reinstalla dopo un
  aggiornamento del driver sull'host.
- **Installer**: quello Linux apre la porta web e la UDP 8585 (le app desktop che trovano il server) se ufw o firewalld
  sono attivi, quello Windows aggiunge la regola UDP accanto a quella web; `--uninstall` / `-Uninstall` le tolgono
  (quello Linux ora toglie anche `kna-reset-password`). Entrambi dicono alla fine come accedere — oppure, installando
  una release senza account, se la pagina è protetta — e `kna-reset-password` lo spiega su una release così.
- **Correzione**: un download da GitHub (componenti, modelli, aggiornamenti) viene ritentato quando fallisce per un
  motivo passeggero (errori del server, limiti di richieste, un link firmato scaduto: il "618 jwt:expired" di GitHub).
- **Correzione**: su Linux senza bus di sessione desktop (un server, SSH, la CI) Impostazioni → Server KnA non va più in
  errore: il portachiavi risulta non disponibile e la password si scrive a ogni avvio.
- **Correzione**: la stima della dimensione ora passa le codifiche lette da VapourSynth attraverso vspipe, come il job
  vero, e misura i job rigaya con l'encoder di FFmpeg della stessa GPU.

**Account utente nel server web** (al posto dell'unica password condivisa)
- Al primo avvio KnA chiede di **creare l'amministratore**; gli amministratori creano, modificano, disattivano ed
  eliminano gli altri account in Impostazioni → Account, e possono disconnettere un account su tutti i dispositivi.
- **Ruoli**: gli amministratori gestiscono il server (impostazioni, componenti, aggiornamenti, cartelle monitorate,
  test hardware, account); gli utenti codificano. Per utente: **cartelle consentite** (dentro le radici del server, per
  sfogliare, caricare, scaricare e codificare) e **modalità avanzata** (script scritti a mano, argomenti extra di
  encoder / programmi, filtri FFmpeg personalizzati, uno script come sorgente: spenta per i nuovi utenti; ciò che preset
  e predefiniti già contengono continua a funzionare).
- **Sicurezza**: password salvate come hash PBKDF2-SHA256 con salt (600.000 iterazioni, aggiornati all'accesso se il
  costo aumenta); cookie di sessione HttpOnly, SameSite=Strict (Secure in HTTPS), di cui si salva solo lo SHA-256;
  "resta connesso" per 30 giorni, altrimenti 12 ore di inattività; limite ai tentativi per indirizzo e per nome utente
  (5 tentativi liberi, poi 2 s, 4 s, 8 s… fino a 15 min, prima di calcolare qualsiasi hash); cambiare password
  disconnette gli altri dispositivi; file degli account leggibili solo dall'utente del servizio.
- **Migrazione da `KNA_PASSWORD`** (Docker, servizi Linux e Windows): la password diventa quella dell'amministratore
  `admin` (`KNA_ADMIN_USER`); HTTP Basic con qualsiasi nome utente e quella password continua a funzionare per gli
  script finché non viene cambiata. Password persa: `kna-reset-password` (Linux), `kna-server --reset-password NOME`,
  anche con KnA in esecuzione. `KNA_AUTH=off` mantiene un'installazione senza account. L'health check Docker e i
  controlli degli installer non richiedono più una password.
- **Ogni utente ha la propria coda, i propri preset e le proprie impostazioni**: un utente vede e gestisce solo i file
  che ha messo in coda (anche avanzamento in tempo reale, download, log, OCR ed editor: il job di un altro account
  risponde come se non esistesse); il server li codifica tutti nell'ordine della coda. *Avvia* riprende anche i file
  fermati dell'utente, *Ferma* ferma solo i suoi (gli altri proseguono), *Pausa* funziona mentre si codifica un suo
  file. Preset: integrati, **condivisi** (degli amministratori, visti da tutti) e **propri** (una copia con il nome di
  un preset condiviso ne prende il posto per quell'utente); predefiniti del modulo rapido e tema sono per utente. **Gli
  amministratori vedono e gestiscono tutto**: ogni job con il nome di chi l'ha messo in coda e, in Impostazioni →
  Account, preset (da condividere con tutti o eliminare), impostazioni (da riportare a quelle condivise) e coda di
  ogni utente; eliminare un account ne rimuove preset, impostazioni e file in attesa.
- **Editor, modalità avanzata**: per gli utenti che non ce l'hanno, i campi che eseguono codice o argomenti scritti a
  mano sul server (pagine dei parametri dell'encoder, parametri dei programmi audio/sottotitoli, filtri audio/video/GPU
  personalizzati, lo script VapourSynth/AviSynth scritto a mano, parametri del contenitore) sono bloccati, con una nota
  che dice chi può consentirli; il server continua comunque a rifiutarli. Le opzioni scritte dai profili di
  velocità/qualità rigaya di KnA non contano più come scritte a mano (un utente senza modalità avanzata può scegliere un
  profilo).
- Correzione: le pagine dei parametri dell'encoder nell'editor non si aprivano (una funzione non era importata).
- **Dietro un reverse proxy** (nginx, Caddy, Traefik, Nginx Proxy Manager; guida con esempi in
  `docs/REVERSE-PROXY.it.md`): `X-Forwarded-For/-Proto/-Host/-Prefix` sono creduti solo da `KNA_TRUSTED_PROXIES`
  (indirizzi, reti, `private`; questa macchina sempre), così il limite ai tentativi di accesso vede il client vero e il
  cookie di sessione è `Secure` in HTTPS; le intestazioni di chiunque altro sono ignorate e il log dice quale indirizzo
  rendere fidato. `KNA_BASE_PATH` (es. `/kna`) pubblica KnA sotto un percorso, anche quando il proxy lo toglie e invia
  `X-Forwarded-Prefix`; i cookie seguono il percorso, `/kna` porta a `/kna/`, l'interfaccia web usa solo indirizzi
  relativi. I caricamenti rimpiccioliscono da soli i pezzi quando un proxy rifiuta corpi grandi (HTTP 413). Provato con
  nginx e Caddy.
- **Single sign-on dal proxy** (Authelia, Authentik, oauth2-proxy, Cloudflare Access…): `KNA_SSO=authelia`,
  `authentik` o il nome di un'intestazione; il nome utente è creduto solo da `KNA_TRUSTED_PROXIES` (eventualmente con un
  segreto condiviso, `KNA_SSO_SECRET`; il log avvisa quando ci si fida di intere reti senza). Gli account vengono creati
  alla prima visita (`KNA_SSO_CREATE=false` per ammettere solo quelli esistenti; il primo account è l'amministratore),
  i ruoli seguono `KNA_SSO_ADMIN_GROUP`, `KNA_SSO_USER_GROUP` limita chi può entrare; "Esci" porta al portale
  (`KNA_SSO_LOGOUT_URL`). L'accesso di KnA e HTTP Basic continuano a funzionare senza l'intestazione.

**File manager** (web e desktop), sullo stile di Esplora risorse / Dolphin / Explorer++
- Posizioni (le radici con lo spazio libero, caricamenti, preferiti, cartelle recenti, cestino), barra degli indirizzi
  con indietro / avanti / su e percorso scritto (Ctrl+L), dettagli con colonne ordinabili o icone con miniature dei
  video (FFmpeg, in cache), selezione multipla con Ctrl / Maiusc e la tastiera, menu contestuale, rinomina con F2, nuova
  cartella, copia / taglia / incolla e trascinamento tra cartelle (in background con avanzamento e stop; uno
  spostamento sullo stesso disco è istantaneo; i nomi uguali diventano "nome (2)", mai sovrascritti), un cestino per
  radice con ripristino per 30 giorni (nell'app desktop su questo computer il cestino del sistema), ricerca nelle
  sottocartelle (parole o schemi * ?), pannello proprietà (dimensioni, date, i flussi del file), download (cartelle in
  ZIP), upload trascinando i file su una cartella, aggiunta alla coda.
- Una sola finestra per tutto: i vecchi dialoghi "File" e "Aggiungi dal server" dell'interfaccia web (e i selettori di
  file dell'editor) sono lo stesso file manager in modalità scelta; l'app desktop ha "Esplora" (questo computer, o le
  cartelle del server in modalità client) al posto dell'elenco "File del server".
- Server: /api/files/folder, rename, trash (+ elenco, ripristino, svuota), transfer, ops (+ stop, avanzamento via SSE),
  search, info, thumb; browse dà lo spazio libero / totale. Scrive solo dove l'account può scrivere; una radice non si
  rinomina né si elimina, un file in codifica non va nel cestino.

**Preset dei filtri e prima/dopo** (editor, desktop e web)
- Ogni filtro del catalogo VapourSynth / AviSynth+ (tranne la riga personalizzata) ha dei preset: livelli (leggero /
  medio / forte…) e tipi di contenuto (anime pulito, pellicola granulosa, VHS vecchia, video da telefono rumoroso,
  streaming a basso bitrate, DVD morbido, DVD con bordi esaltati, anime vecchio…), più quelli utili per ogni tipo di
  filtro (crop per 4:3 / scope / 1.85, dimensioni del resize, profondità di bit per i filtri o per l'uscita, range TV ↔
  pieno, accelerazione PAL, deinterlacciamento a frequenza singola / doppia, livelli di qualità di QTGMC). Ogni preset
  dice cosa fa, quando usarlo e quanto rallenta la codifica; i numeri sono in "Avanzate" e un valore cambiato a mano
  mostra "Personalizzato".
- I filtri GPU di rigaya (`--vpp-nlmeans`, `knn`, `pmd`, `denoise-dct`, `fft3d`, `smooth`, `deband`, `unsharp`,
  `edgelevel`, `warpsharp`, `yadif`, `nnedi`, `afs`, `tweak`) hanno lo stesso tipo di preset spiegati: se ne aggiunge
  uno con un preset, si cambia il preset di quelli già nella riga; sono proposti solo i filtri che l'encoder installato
  elenca.
- **Prima / dopo**: un pulsante nel riquadro di ogni filtro mostra il fotogramma alla posizione del cursore senza e con
  quel filtro (la catena fino a lì), affiancati; i filtri GPU li esegue l'encoder stesso su pochi fotogrammi.
- **Niente da scrivere**: anche i parametri dei filtri GPU sono controlli (numeri, elenchi, interruttori) invece di
  testo "nome=valore"; un parametro lasciato com'è non viene scritto, così l'encoder tiene il suo valore predefinito.
  Scrivere resta possibile.
- **L'ordine è tuo, con un consiglio**: un nuovo filtro viene aggiunto dove di solito va (semiquadri → ritaglio →
  16 bit → denoise → aloni e linee → ridimensionamento → deband → nitidezza → colore → grana → profondità di uscita); un
  filtro messo prima di uno che dovrebbe seguire riceve un avviso con il motivo, e "Applica l'ordine consigliato"
  riordina la catena su richiesta (una riga personalizzata resta dietro al filtro che seguiva).
- **Ogni filtro e parametro spiegato**: "Cosa fa" nel riquadro di ogni filtro (come funziona, in cosa è bravo e in cosa
  no) e una riga sotto ogni parametro che dice cosa cambia alzandolo o abbassandolo.
- Verificato su NVEncC_Options.en.md: rigaya applica i suoi filtri GPU in un ordine fisso qualunque sia la riga di
  comando, quindi il prima/dopo GPU confronta tutti i filtri con e senza quello, e il pannello lo dice; `blurfirst` /
  `rand_each_frame` del deband scritti come flag; i semiquadri `bob` di NNEDI e `search` di NLMeans fino a 21 come da
  documentazione; "anime" e "cinema" di AFS condividono una colonna della tabella dei preset di rigaya (un solo preset),
  `24fps_sd` tolto.
- Verificato anche su QSVEncC_Options.en.md e VCEEncC_Options.en.md: stessi filtri e valori, tranne NNEDI di VCEEncC,
  che documenta solo field=auto/top/bottom (su AMD i campi bob non vengono proposti). L'ordine consigliato deinterlaccia
  prima di ritagliare, a differenza dello script predefinito di StaxRip (Source, Crop, Field, Noise, Resize): sul video
  interlacciato 4:2:0 un ritaglio prima del deinterlacciamento deve essere multiplo di 4 in verticale; il motivo è
  mostrato nell'editor.
- Correzione: KNLMeansCL / NLMeans con i piani "YUV" fallivano sulle sorgenti 4:2:0 (il plugin vuole il 4:4:4 per un
  passaggio unico): ora fanno un passaggio Y e uno UV.
- Correzione: l'editor web non riusciva a salvare le codifiche CPU lette da VapourSynth (l'impostazione predefinita):
  lo script che KnA scrive per il job veniva rifiutato come "fuori dalle cartelle consentite".

**App desktop su un server KnA** (modalità client, prima parte)
- Impostazioni → Server KnA: i server della rete locale trovati da soli (scoperta UDP sulla porta 8585, a cui risponde
  kna-server), oppure un indirizzo scritto (completato da solo: `192.168.1.10` → `http://192.168.1.10:8585`, i nomi →
  HTTPS); l'account del punto 1; la password nel portachiavi di sistema (Gestione credenziali di Windows, Portachiavi
  di macOS, Secret Service tramite secret-tool), mai in un file. La versione del server viene controllata
  (`/api/version`), troppo vecchia o troppo nuova lo si dice chiaramente; un certificato HTTPS autofirmato viene
  mostrato con la sua impronta e fissato una volta accettato; l'HTTP semplice fuori dalla rete locale viene segnalato.
  La barra in alto mostra dove si codificano i file; tornare a questo computer è un clic; un server irraggiungibile
  lascia il lavoro su questo computer, dicendo perché.
- La finestra principale mostra la coda del server con l'avanzamento in tempo reale: aggiungi file e cartelle, avvia,
  ferma, pausa, ordine, riprova, rimuovi, applica le impostazioni del pannello laterale, log e comandi; il pannello
  hardware mostra quello del server.
- I file locali vengono caricati da soli (con ripresa, pezzi più piccoli con un proxy severo) e i risultati tornano da
  soli nella cartella di uscita o accanto alla sorgente (con ripresa, senza mai sovrascrivere), poi il server cancella
  il caricamento e il suo risultato. Una volta caricato, il portatile si può spegnere: i risultati tornano al
  collegamento successivo.
- Seconda parte: l'editor desktop lavora sui file del server tramite la sua API (`IEditorEngine`: l'analisi viaggia
  intera, anteprime e forme d'onda vengono scaricate in una cache, pagine dei parametri, stima e pianificazione della
  dimensione, controllo del bitrate dall'hardware del server, segmenti divisi lì); l'editor OCR legge sul server (tutte
  le immagini in un solo flusso, correzioni inviate man mano, "Usa nel job" lì, "Salva come" qui); assistente AI e
  wizard usano l'AI e l'hardware del server; i preset del pannello laterale sono quelli del server; "File del server"
  sfoglia e mette in coda i file del server; sottotitoli, audio, font e allegati di questo computer vengono caricati da
  soli (editor e trascinamento) e tolti dal server insieme al job.
- Terza parte: i file di questo computer che anche il server legge (la stessa condivisione del NAS) vengono usati dove
  sono invece di essere caricati — trovati da soli (`/api/files/locate`: fine del percorso sotto le cartelle
  dell'account, dimensione e SHA-256 a campione devono coincidere), la corrispondenza tra le due cartelle viene
  imparata per i file successivi; i risultati che il server scrive nella condivisione sono già a casa (nessuna copia) e
  il server non tocca i file della condivisione.
- Quarta parte, la **posta in uscita**: i risultati che aspettano sul server la loro app desktop vengono tenuti per un
  tempo stabilito (Impostazioni → Posta in uscita nell'interfaccia web, o Impostazioni → Server KnA nell'app desktop per
  gli amministratori; 14 giorni di base, 0 = finché non vengono ritirati) e fino a una quota per account (GB; oltre,
  vanno via prima i più vecchi, il più recente resta sempre). L'interfaccia web li elenca (Impostazioni → Posta in
  uscita per gli amministratori, la finestra dell'account per tutti, un chip sul job con la data) e se ne può eliminare
  uno a mano. Un risultato eliminato prima che arrivasse la sua app viene **detto** al collegamento successivo dell'app
  (avviso e notifica di sistema), mai un risultato che semplicemente non arriva. L'app desktop mostra la regola e cosa
  aspetta, e dà una **notifica di sistema quando i risultati sono tornati** (toast di Windows, Centro notifiche di
  macOS, notifiche freedesktop su Linux via D-Bus; disattivabile).
- Sesta parte, **server senza spazio nemmeno per il risultato**: scelta da sola, il server codifica solo il video e i
  pezzi finiti tornano all'app desktop durante la codifica, cancellati dal server una volta controllati qui (dimensione e
  SHA-256); l'app crea il file da quei pezzi e dalla propria sorgente (audio, sottotitoli, capitoli, HDR dinamico, indice).
  Il codificatore aspetta quando questo computer resta indietro, e dopo una connessione persa (o KnA chiusa) riparte
  dall'ultimo pezzo finito, da solo quando il computer torna. Non ancora con NVEncC / QSVEncC / VCEEncC o con più tagli
  uniti: detto prima di iniziare.
- Corretti insieme: una codifica in streaming il cui client spariva del tutto poteva finire come "fatta" con un file
  troncato (FFmpeg prendeva l'assenza per la fine del film); su Linux e macOS lo spazio libero era letto da `/` anche
  quando la cartella stava su un altro disco o volume Docker; le parti di un file in streaming diviso in parti uguali non
  tornavano tutte.
- Corretto: una codifica in streaming con più segmenti in parallelo poteva fermarsi con "il computer ha smesso di inviare la
  sorgente" mentre quel computer era collegato e la inviava: la lettura di un segmento veniva scavalcata senza fine dalle
  altre. Ora le letture sono servite in ordine.
- Quinta parte, la **modalità streaming** per i server con poco spazio: KnA chiede al server lo spazio libero
  (`/api/space`) e sceglie da sola — il caricamento intero quando sorgente e risultato ci stanno (poi il computer si può
  spegnere), altrimenti il server **legge la sorgente dal client mentre codifica** e tiene solo il risultato; se non
  c'è spazio nemmeno per il risultato il video torna a pezzi (sotto). Impostazioni → Server KnA → "Come
  arrivano al server i file di questo computer" (Automatico, Caricamento intero, Streaming); la finestra di upload della
  pagina web ha la stessa scelta e può fare streaming dal browser stesso. Sul server la sorgente è un segnaposto vuoto
  nella cartella degli upload, e ogni programma avviato da KnA (FFmpeg, ffprobe, l'FFmpeg dell'upscaler AI) riceve al
  suo posto un URL HTTP di loopback con richieste a intervalli, servito da un relay che chiede al client blocchi da 4 MB
  (più piccoli quando un reverse proxy rifiuta le richieste grandi, misurati col test di velocità), legge 24 MB in
  anticipo e tiene 64 MB in memoria, niente su disco: analisi, anteprime, due passate, codifica a segmenti, ricerca dei
  keyframe ed estrazione HDR (già in pipe da FFmpeg) funzionano come su un file. I lettori che vogliono un file su disco
  non vengono usati: gli encoder di rigaya ricevono il pipe di FFmpeg, VapourSynth smette di leggere il video delle
  codifiche CPU (lo legge FFmpeg, detto nel log) e un lavoro con un proprio script VapourSynth / AviSynth viene
  rifiutato chiaramente invece di perdere i suoi filtri. Prima di partire la connessione viene misurata e viene detto
  il tempo di lettura previsto, con il promemoria (avviso e notifica di sistema) di tenere acceso il computer; KnA
  **tiene sveglio il computer** finché un server deve ancora leggerne (SetThreadExecutionState su Windows, caffeinate
  su macOS, il blocco di inibizione di logind via D-Bus su Linux) e chiede conferma prima di chiudere. Una connessione
  caduta fa solo aspettare la codifica (20 minuti, `KNA_STREAM_WAIT_MIN`): le letture riprendono quando il client torna
  — anche dopo che l'app desktop è stata chiusa e riaperta, o la pagina ricaricata e lo stesso file trascinato di nuovo
  — e un lavoro che si è dovuto fermare riprende dall'ultimo segmento finito. La riga della coda e il chip web dicono
  "in streaming dal computer client (velocità)" o "in attesa del computer che lo invia".
- **Portachiavi e notifiche su Linux senza programmi di sistema**: il Secret Service (GNOME Keyring, KWallet,
  KeePassXC) e le notifiche desktop vengono parlati direttamente via D-Bus (Tmds.DBus.Protocol, la libreria che
  Avalonia include già) invece di secret-tool, gdbus e notify-send. La password viaggia cifrata come fa libsecret
  (`dh-ietf1024-sha256-aes128-cbc-pkcs7`), con gli stessi attributi di secret-tool, così le password salvate dalle
  versioni precedenti vengono trovate; un portachiavi bloccato mostra la propria richiesta di sblocco.
- Correzione: la coda del server ora conserva gli ID e l'ora di fine dei job dopo un riavvio, così un'app desktop
  ritrova i suoi risultati anche dopo che il server è stato riavviato (prima restavano sul server e non tornavano mai).

**Correzioni**
- **File manager su Linux e macOS**: "Questo computer" restava vuoto con un errore, per colpa della radice del disco ("/").
- **File di lavoro accanto al video**: ogni tanto finivano nella cartella dati, quando due parti di KnA provavano la cartella insieme.
- **Una scheda grafica che non risponde non ferma più il lavoro**: un preset fatto su un altro computer, una cartella
  controllata dopo un aggiornamento dei driver o una scheda tolta finivano con "scegli un altro encoder". Ora il lavoro
  prosegue con un'altra scheda che fa lo stesso codec alla stessa profondità di bit, altrimenti con il processore (che
  può richiedere molto più tempo), e lo dice; un bitrate o una dimensione da rispettare restano, i parametri scritti per
  l'encoder di quella scheda vengono tralasciati. Si ferma solo se sulla macchina niente fa quel codec.
- **Due schede grafiche, Linux**: l'encoder VA-API veniva cercato solo sul primo nodo (`/dev/dri/renderD128`), quindi una
  macchina con scheda integrata e dedicata, o un container a cui è stata passata solo la seconda, risultava "senza VA-API"
  finché non si scriveva il percorso nelle Impostazioni. Ora il test hardware prova ogni nodo e tiene quello che codifica.
- Con due schede la prima nell'ordine di KnA poteva essere usata a 8 bit mentre l'altra fa i 10 bit richiesti: ora la
  profondità viene prima.
- "KnA va bene per il tuo dispositivo?" su Linux diceva che l'encoder di una scheda AMD non rispondeva anche su macchine
  senza alcuna scheda AMD (il file del driver di Mesa veniva letto come una scheda), e non lo diceva mai per le schede Intel
  e AMD; ora i produttori si leggono dalle schede stesse, su Windows e Linux, e su Linux VA-API vale per Intel e AMD. Prova
  anche VA-API accanto alla scheda di un altro produttore e confronta i comandi degli encoder FFmpeg di **ogni** produttore
  (NVIDIA, Intel, AMD, Apple, VA-API, Vulkan, quelli su CPU) con le opzioni dell'encoder stesso, anche dove la scheda manca.
- Trovati da quel controllo: CineForm con qualità "Sopra la norma" chiedeva un nome di qualità inesistente e la codifica
  falliva; un lookahead impostato a mano faceva fallire le codifiche VP9 e MPEG-2 di Quick Sync; un bitrate impostato a mano
  faceva fallire gli encoder Vulkan; la qualità di VVC si poteva impostare oltre il massimo dell'encoder (63); il tune "uhq"
  di NVENC veniva proposto per H.264, che non ce l'ha.
- NVEncC / QSVEncC / VCEEncC con decodifica FFmpeg: la dimensione mostrata (e quella finale stimata) era dei fotogrammi
  non compressi inviati all'encoder (~600 Mb/s a 1080p: un film da "394 GB"); ora è quella del file codificato.
- HDR → SDR mantiene i 10 bit quando il codec li ha (i preset AV1/HEVC "10 bit" non escono più a 8 bit), meno banding.
- Il log mostra solo i comandi eseguiti davvero (niente comando dell'encoder FFmpeg accanto a quello di NVEncC) ed elenca
  le tracce escluse (es. sottotitoli PGS) invece di scartarle in silenzio.
- Dolby Vision riconosciuto dai fotogrammi quando il contenitore non ha il record di configurazione (vecchi remux mkvmerge).

**Revisione da autoencoder: KnA fa da sé**
- **GPU prima di tutto, di default**: il programma di codifica è "Automatico" — NVEncC / QSVEncC / VCEEncC della GPU
  scelta quando è installato e fa il codec (AV1 solo con AV1 in hardware), altrimenti l'encoder GPU di FFmpeg; l'editor
  mostra il programma che girerà davvero, con il profilo ricavato dalla GPU rilevata.
- **Il rilevamento hardware segue la macchina**: a ogni avvio si controlla un'impronta di GPU, driver e programmi di
  codifica; se cambia, il test riparte da solo.
- **Sottotitoli a immagine mai persi**: PGS / VobSub che il contenitore non può tenere (MP4, WebM…) vengono letti con
  l'OCR da soli e mantenuti come testo (lo dice un avviso) invece di essere scartati.
- **Rilevamento del telecine**: "Deinterlaccia: automatico" analizza qualche secondo in tre punti (idet di FFmpeg:
  fotogrammi pettinati e campi ripetuti) invece di fidarsi del flag: il film telecinato ha il telecine inverso a 23,976
  (fieldmatch + decimate, `--vpp-ivtc` sulla GPU), il video interlacciato Bwdif, quello progressivo con il flag
  sbagliato niente. Nuova scelta "Telecine inverso" in Deinterlaccia.
- **Ritaglio automatico delle bande nere**: cropdetect sui fotogrammi chiave in 16 punti del film; si tagliano solo le
  bande presenti in tutti i campioni (mai bande variabili o parziali), quelle sottili sono ignorate, valori pari.
  Mostrato in Filtri → Ritaglio, modificabile e disattivabile ("Ritaglio automatico delle bande nere"); l'area attiva
  Dolby Vision segue.
- **qaac senza passaggi manuali** (Windows): la prima codifica AAC che ripiegherebbe su fdkaac installa da sola il
  CoreAudioToolbox di Apple (estratto su questo computer dall'installer di iTunes di Apple, mai ridistribuito); se non
  riesce si continua con fdkaac.

**HDR mantenuto in ogni percorso, da solo**
- **Video da uno script** (catena del catalogo, frameserver VapourSynth standard o script scritto a mano sulla
  sorgente): prende i colori e i metadati HDR della sorgente, quindi HDR10 / HLG / HDR10+ / Dolby Vision non si perdono
  più in silenzio con x265 o con NVEncC/QSVEncC/VCEEncC che leggono `--vpy`/`--avs` o la pipe y4m. Anche le sorgenti
  HDR passano ora dal frameserver VapourSynth standard (solo Dolby Vision profilo 5 resta al lettore di FFmpeg).
- **Metadati statici scritti esplicitamente** quando l'encoder non legge da sé il file: primari, transfer, matrice,
  range, posizione della crominanza, mastering display e MaxCLL/MaxFALL (`copy`/`auto` solo con `--avhw`/`--avsw`).
- **Dolby Vision**: l'RPU è estratto da KnA (dovi_tool) e passato come file a x265 e a NVEncC/QSVEncC/VCEEncC, con il
  profilo ricavato dalla sorgente (8.1, 8.4 su HLG, 5.0 per il profilo 5, 10.x in AV1); il profilo 5 ora viene
  mantenuto invece di essere convertito in SDR quando l'encoder lo può portare.
- **Modificati, non scartati**: un taglio tiene nell'RPU e nel JSON HDR10+ solo i fotogrammi tenuti; un ritaglio
  azzera l'area attiva dell'RPU; con gli encoder GPU di FFmpeg, la codifica a segmenti o a più parti e l'HDR10+ con
  l'HEVC di rigaya i metadati vengono iniettati nell'HEVC finito (dovi_tool `inject-rpu`, hdr10plus_tool `inject`),
  controllati fotogramma per fotogramma e rimuxati. Quando si aggiungono o tolgono fotogrammi (cambio di frame rate,
  uno script che cambia il numero) i metadati dinamici non possono seguire: resta l'HDR statico e viene detto perché.
- **HDR → SDR** del video di uno script: il tone mapping sa che i fotogrammi sono PQ/HLG BT.2020 (`setparams` di FFmpeg,
  colori di ingresso espliciti in `--vpp-colorspace` sulla GPU); nessun parametro HDR arriva all'encoder.
- **Dolby Vision riconosciuto da TV e lettori**: mkvmerge (MKVToolNix, ora in ogni pacchetto e nell'immagine Docker)
  scrive il record di configurazione Dolby Vision del contenitore che FFmpeg non mette (x265, RPU iniettati); il video
  viene rimuxato con i tempi originali di ogni fotogramma, lingua, nome e metadati HDR10 statici, l'MP4 riceve il
  record tramite FFmpeg. Anche i metadati iniettati vengono rimuxati con mkvmerge: FFmpeg non sa dare i tempi a un
  flusso HEVC grezzo (quel rimux falliva). Impostazioni → Componenti installa le build ufficiali di MKVToolNix (zip
  portable per Windows: solo mkvmerge.exe; AppImage per Linux x64: mkvmerge con le sue librerie, per sistemi con
  glibc 2.14 o più recente).
- L'editor e il log dicono quali metadati HDR vengono mantenuti e come.

**Editor di personalizzazione (la matita), rifatto**
- Schede: **Preset** · Taglio · Video · Audio · Sottotitoli · Filtri · Output · Anteprima. La scheda Tracce non c'è più:
  ogni tipo di stream (video, audio, sottotitoli, allegati) si tiene o si esclude, si ordina e si etichetta nella sua
  scheda, e da ognuna si possono aggiungere file esterni. Capitoli e allegati sono in Output.
- **Solo impostazioni esplicite**: all'apertura, ciò che il profilo sceglierebbe da solo (tracce, codec, encoder e
  bitrate di ogni traccia audio, formati dei sottotitoli, contenitore, valore di qualità e preset di velocità dietro a
  un livello di qualità) viene scritto nei campi; un profilo o un preset si può solo importare (scheda Preset:
  "Importa nei campi").
- **Scegliere un profilo nella scheda Video** chiede conferma, poi riporta i parametri video a ciò che il profilo
  permette (es. Blu-ray AAC → H.264 8 bit, mai HEVC) e gli fa scegliere di nuovo i formati audio e sottotitoli.
- **Video**: sotto-schede Generale · Qualità e velocità · e una pagina per gruppo (rate control, GOP, analisi,
  colore/HDR, profilo, prestazioni, ingresso/uscita, altro) con **tutti** i parametri dell'encoder che verrà usato — gli
  encoder di FFmpeg (x264/x265/SVT-AV1, NVENC, QSV, AMF, VA-API, Vulkan, VideoToolbox) e NVEncC / QSVEncC / VCEEncC di
  rigaya — letti dal suo help, ognuno con il suo campo e la sua descrizione. Le opzioni che KnA imposta da sé non
  compaiono due volte.
- **Encoder GPU solo se la GPU c'è** (deve aver superato il test hardware; sul server, le GPU del server).
- **Audio e Sottotitoli a schede**: una scheda per ogni traccia del file di output (anche con una sola traccia), con
  ciò che diventa ("#1 ita → Opus"); niente più elenchi di tracce. Ogni scheda audio contiene tutto della sua traccia:
  lingua, titolo, ritardo, predefinita/forzata, codec, encoder esatto (qaac, libfdk_aac, AudioToolbox, fdkaac, aac di
  FFmpeg, libopus…), bitrate, tutti i parametri solo di quell'encoder e **i suoi filtri audio** (volume,
  normalizzazione del volume, canali/downmix, frequenza di campionamento, personalizzati) — non più per tutto il lavoro
  nella scheda Filtri. **+** accanto alle schede aggiunge una traccia del file o di un file aggiunto, duplica quella
  attuale o aggiunge file esterni; **✕** su una scheda la toglie; **← →** decidono l'ordine nel file di output.
  **Duplica traccia**: la stessa traccia sorgente due volte con impostazioni indipendenti (es. italiano in Opus e in
  Vorbis, un sottotitolo come ASS e come SRT), la copia intitolata con il suo codec ("Italiano (Vorbis)"); fdkaac/qaac,
  l'audio degli script VapourSynth e l'OCR gestiscono ogni copia. Sottotitoli: la stessa struttura, con formato,
  hardsub ed editor OCR in ogni scheda. Desktop e web.
- **Filtri**: i veri **filtri GPU** dell'encoder — quelli di FFmpeg (scale_cuda, vpp_qsv, denoise_vaapi, libplacebo…,
  fotogrammi caricati sulla GPU subito prima dell'encoder) o i --vpp-* di rigaya — e un **elenco di filtri
  VapourSynth / AviSynth+** come quello di StaxRip (QTGMC, Bwdif, IVTC, KNLMeansCL, DFTTest, SMDegrain, neo_f3kdb, CAS,
  LSFmod, AWarpSharp2, DeHalo_alpha, ridimensiona, ritaglia, livelli, grana…) con un modulo per ogni filtro; lo script
  viene scritto dall'elenco, oppure a mano.
- **Output** propone solo i contenitori che possono contenere tutti gli stream finali (es. niente MP4 con FFV1, niente
  WebM con FLAC).

**Video GPU-first con NVEncC / QSVEncC / VCEEncC**
- **Il fotogramma resta sulla GPU**: i filtri di KnA diventano i filtri GPU dell'encoder, così l'encoder legge il file
  da sé (`--avhw`; `--avsw` per i formati che la sua GPU non decodifica) anche con i filtri: deinterlacciamento
  (`--vpp-bwdif`), ritaglio, HDR → SDR (`--vpp-colorspace hdr2sdr`, Hable / Mobius / BT.2390), riduzione rumore
  (`--vpp-hqdn3d`, gli stessi valori dell'hqdn3d di FFmpeg), deband, ridimensionamento (`--output-res` + Lanczos),
  nitidezza (`--vpp-cas`), sottotitoli impressi (`--vpp-subburn`, testo e PGS) e il taglio (`--trim`, fotogrammi
  esatti). Ogni opzione verificata sui documenti ufficiali delle opzioni di NVEncC 9.41, QSVEncC 8.38 e VCEEncC 9.23.
- **Nessun ripiego silenzioso**: la scheda Filtri mostra dove gira ogni passo (GPU / CPU) e perché; un filtro senza
  equivalente GPU (filtri FFmpeg personalizzati, cambio di frame rate, tone mapping HLG, rotazione, taglio di video
  VFR…) è nominato nell'editor, negli avvisi e nel log, con il filtro GPU da usare al suo posto quando esiste.
- **Script letti dall'encoder**: gli script VapourSynth / AviSynth vanno direttamente all'encoder (`--vpy` / `--avs`,
  `--vsdir` per il VapourSynth portable su Windows) invece di vspipe → FFmpeg → pipe; una catena del catalogo fatta
  solo di filtri che anche la GPU ha (Bwdif, ritaglio, ridimensionamento, CAS, profondità di bit) gira sulla GPU senza
  lo script. I filtri solo CPU (QTGMC, SMDegrain…) restano in VapourSynth e ognuno mostra la sua alternativa GPU
  (`--vpp-rtgmc`, `--vpp-degrain`, `--vpp-nlmeans`…) con il pulsante **"Usa invece il filtro GPU"**.
- **Lo script è sempre mostrato**: tutta la catena dell'immagine come script VapourSynth, ogni passo con il punto in
  cui gira (scheda Filtri).
- **Profili velocità / qualità** per encoder — Qualità massima, Bilanciato, Veloce — costruiti sui valori di StaxRip
  e spostati verso il lavoro sulla GPU (P7 + tune UHQ, lookahead, AQ temporale, `--split-enc` per HEVC/AV1 su NVENC;
  preset QSV/AMF con B-frame a piramide / VBAQ / pre-codifica), spiegati e modificabili. **Valori iniziali dalla GPU
  rilevata** (le generazioni con AV1 hardware partono un passo più accurate); **AV1 solo dove la GPU lo codifica in
  hardware**.
- **Mini benchmark GPU facoltativo**: una clip 1080p di 10 secondi codificata con ogni profilo dà il tempo previsto
  di questo lavoro con ciascuno e il profilo consigliato (Video → Qualità e velocità). Desktop e web.
- **VapourSynth in ogni pacchetto** (Windows x64/ARM64, Linux x64/ARM64, macOS, Docker): un Python 3.13 portable con
  VapourSynth R83, vsjetpack e tutti i plugin del catalogo dei filtri (wheel ufficiali, versioni fisse, verificati
  caricandoli all'installazione), niente installato nel sistema; su Linux/macOS KnA scrive la configurazione di
  VapourSynth all'avvio, così la cartella si può spostare. QTGMC, SMDegrain, DFTTest, LSFmod → FineSharp,
  AWarpSharp2, DeHalo_alpha, f3kdb e la grana del catalogo usano ora vsjetpack (le vecchie funzioni di havsfunc non
  esistono più); aggiunto "NLMeans (CPU)" per i computer senza OpenCL; i filtri il cui plugin manca sono segnalati.
  L'indice di L-SMASH va nella cartella di KnA, non accanto al video.
- **VapourSynth legge il video delle codifiche su CPU** (come StaxRip; Impostazioni → Elaborazione, attivo di
  predefinito): lo script è il frameserver e i filtri di KnA seguono. Gli encoder GPU mantengono la decodifica sulla
  GPU; le sorgenti HDR, a frame rate variabile, interlacciate, ruotate e anamorfiche, i dischi e i flussi MPEG restano
  al lettore di FFmpeg, e l'editor e il log dicono chi legge il video e perché.

**Codifica a segmenti e avanzamento**
- Le codifiche che non si possono scrivere a pezzi ripristinabili (encoder senza keyframe forzati) usano la logica dei
  segmenti con un solo processo: uno stop o un crash perde solo il segmento in corso.
- Segmenti in parallelo come una coda costante (stile av1an): almeno tre segmenti per processo, lunghezze variate, più
  corti alla fine e prime partenze sfalsate, così gli encoder non partono e finiscono tutti insieme.
- La barra della scheda in coda segue ogni fase con il suo nome: OCR e download del modello AI con la percentuale, unione,
  controllo del risultato; le fasi non misurabili mostrano una barra in movimento. Desktop e web.

**Assistente AI: configurazione guidata**
- Impostazioni → AI → "Configurazione guidata…" (e nell'assistente quando non c'è un modello): quale programma esegue
  il modello, come installarlo e avviarlo, indirizzo e chiave con una verifica della connessione che spiega a parole
  cosa non va (non avviato, porta sbagliata, chiave richiesta, /v1 mancante), modello di testo con una vera domanda di
  prova, modello vision facoltativo, riepilogo. Desktop e web.

**Wizard dei preset, dettagliato**
- Fino a 20 domande, solo quelle pertinenti: a cosa serve il risultato, tipo di immagine (tune), codec, encoder (solo
  GPU funzionanti), 8/10 bit, come si decide la qualità (livello, valore CRF/CQ, bitrate o dimensione del file),
  risoluzione, HDR, pulizia dell'immagine, contenitore, codec / bitrate / canali / volume dell'audio, lingue da tenere,
  commenti, sottotitoli, sottotitoli esterni, OCR, codifica a segmenti; poi un riepilogo di cosa farà il preset. Stessi
  passi su desktop e web.

**Editor**
- Una scheda per tipo di flusso: Tracce · Taglio · **Video** · **Audio** · **Sottotitoli** · Filtri · Uscita · Anteprima.
  Ogni impostazione sta in un solo posto: livello di qualità e controllo del bitrate a mano sono una sola scelta; codec e
  bitrate di ogni traccia audio, formato e impressione di ogni sottotitolo sono passati da Tracce alle loro schede.
- **Tutti i parametri di tutti i programmi**: le opzioni dell'encoder che verrà usato (encoder FFmpeg, NVEncC/QSVEncC/VCEEncC),
  degli encoder audio (FFmpeg, fdkaac, qaac), dell'encoder dei sottotitoli e del contenitore vengono lette dall'help del
  programma, con ricerca e valori ammessi; oppure scritte come testo.
- **Dimensione massima del file**: il bitrate video è calcolato dalla dimensione meno audio (tracce copiate al loro bitrate
  reale), sottotitoli e overhead del contenitore, con un margine del 3 %; una dimensione più grande del necessario viene limitata.
- **Stima della dimensione** (compressibility check): qualche secondo codificato in più punti prevede la dimensione finale.

**Taglio**
- Le miniature arrivano per prime e in parallelo (HDR con tone mapping), un'anteprima segue il puntatore, il fotogramma
  si adatta alla finestra.
- Pulsante **Taglia** su ogni lavoro: solo il taglio, senza l'editor avanzato (anche nell'interfaccia web).

**OCR dei sottotitoli (come Subtitle Edit)**
- I sottotitoli immagine dei Blu-ray (PGS) diventano testo: KnA decodifica da sé le immagini e le legge con **Tesseract 5**
  e il modello della lingua della traccia (tessdata_best ufficiali, scaricati al primo uso). Per traccia ("Testo (OCR)"
  nella scheda Sottotitoli), per ogni file ("Converti i sottotitoli immagine in testo" nelle impostazioni e nei preset)
  oppure come esportazione "OCR → .srt". MP4 e i lettori senza PGS ottengono sottotitoli veri.
- Impostazioni → Componenti: Tesseract (Windows: lo stesso pacchetto di Subtitle Edit; Linux/macOS: pacchetto di
  sistema, installato dall'installer Linux e nell'immagine Docker) e i modelli di 12 lingue. I pacchetti Windows includono
  Tesseract; tutti i pacchetti includono i modelli italiano e inglese.

- Anche i **sottotitoli dei DVD (VobSub)**, da MKV, VOB/MPEG e .sub/.idx: KnA decodifica le immagini con la loro palette.
- **Editor OCR**, la finestra OCR di Subtitle Edit migliorata: ogni immagine accanto al suo testo, colori di confidenza e
  filtro "righe da controllare", corsivo per riga, rilettura delle sole righe selezionate, trova/sostituisci (anche regex),
  Invio = conferma e prosegui, poi "Salva SRT" o "Usa in questo lavoro" (l'SRT sostituisce la traccia immagine). Desktop e web.
- **Corsivi**: Tesseract 4/5 non riconosce più gli stili, quindi KnA misura l'inclinazione delle lettere sull'immagine e
  scrive da sé i tag `<i>`.
- **PaddleOCR** (PP-OCRv6, la build standalone usata da Subtitle Edit) come secondo motore, CPU o GPU NVIDIA, Windows e
  Linux x64; i suoi pacchetti 7-Zip li apre un nuovo **motore archivi**: il programma di 7-Zip nella cartella di KnA, niente installato
  nel sistema.

**Automazione**
- Comandi dopo ogni lavoro e a coda finita, con macro ({output}, {status}, {done}…).
- Riga di comando: `kna-server --encode <file> [--preset …] [--size MB] [--trim a-b] …`, `--list-presets`.

**File di lavoro e aggiornamenti**
- File di lavoro accanto al video sorgente (cartella nascosta `.kna-work`: file temporanei, segmenti paralleli, pezzi
  ripristinabili): stesso disco del video, niente di pesante sul disco di sistema; cartelle di sola lettura e dischi usano
  da soli la cartella dati. Rimossi a fine lavoro o quando il lavoro esce dalla coda; mai presi come sorgenti.
- **Aggiornamenti automatici** integrati: controllo una volta al giorno, installazione fatta da KnA stesso quando la
  cartella del programma è scrivibile (niente script, niente PowerShell, nessun programma d'appoggio lanciato dalla
  cartella temporanea, impronta SHA-256 del pacchetto verificata: ciò che antivirus/EDR come Sophos MDR segnalano non c'è).
  Senza permessi (Programmi senza amministratore, /opt/kna, Docker) ti avvisa soltanto. I server installati come
  servizio ripartono con la nuova versione a coda vuota.

**Release e installazione**
- Un pacchetto completo per sistema: 9 download invece di circa 26 (KnA-Windows-x64.zip, KnA-macOS-AppleSilicon.zip,
  KnA-Linux-x64.tar.gz, KnA-Server-…); fdkaac per il component manager in una pre-release "components" separata.
  L'aggiornamento interno della 3.2.1 e precedenti non conosce i nuovi nomi: scarica la 3.3.0 a mano una volta.
- **Ogni pacchetto completo** (CLAUDE.md): Tesseract compilato statico per Linux e macOS, FFmpeg compilato da KnA
  dentro `KnA.app` (macOS 15+, senza Homebrew), il motore archivi (7-Zip) e i modelli OCR
  ovunque, strumenti x64 nel pacchetto Windows su Arm. Restano fuori solo PyTorch (upscaler AI) e PaddleOCR: KnA li
  offre con un clic dove servono.
- Docker: immagine pronta `ghcr.io/konjikinoyami1991/kna` (amd64 + arm64), PUID/PGID/UMASK, gruppi GPU aggiunti da soli;
  guide per Synology, QNAP, UGREEN, Unraid, Portainer (docs/DOCKER.it.md).
- L'installer Linux/LXC usa il pacchetto completo (FFmpeg ed encoder GPU inclusi); server Windows come servizio
  (deploy/install-windows-server.ps1).

## v3.2.1 — 2026-11-14

### English

- **VapourSynth (Windows)**: R74 and later ship as a pip package; KnA now installs it into a portable Python (3.12+) inside
  tools\vapoursynth, with BestSource and L-SMASH-Works in its autoload folder, so it is included again in the Windows
  portable packages and installs from Settings → Components. Also found when installed in the per-user data folder.

### Italiano

- **VapourSynth (Windows)**: dalla R74 è un pacchetto pip; KnA ora lo installa in un Python portabile (3.12+) dentro
  tools\vapoursynth, con BestSource e L-SMASH-Works nella sua cartella di caricamento automatico, quindi torna nei pacchetti
  portable per Windows e si installa da Impostazioni → Componenti. Viene trovato anche se installato nella cartella dati dell'utente.

## v3.2.0 — 2026-11-14

### English

**Resumable encodes**
- Every video encode can be stopped and continued: one FFmpeg writes the video in 60 s pieces (forced IDR at each cut), and after a
  stop, a crash or a restart the next run starts exactly after the last finished piece (frame-exact, no quality loss, no extra
  cost while it runs). *Start* continues stopped jobs by itself, without asking. Audio and subtitles are made alongside the video.

**Speed**
- **Hardware decoding**: with GPU encoders the source is decoded on the GPU (NVDEC, D3D11VA, VA-API, VideoToolbox). A UHD HEVC remux
  decoded by the CPU was what limited NVENC encodes (and every parallel segment decoded its own part). Setting: with GPU encoders /
  always / off.
- Parallel (segmented) encoding: split points found by seeking near each step instead of reading the whole file first; no preroll
  per segment unless temporal filters are on.
- **Previews**: a still frame no longer decodes and filters ~8 s of video first (5 frames instead of ~200 through tone mapping,
  scaling and subtitles); a frame the playhead already left is cancelled; frames never wait behind the thumbnails and the waveform.

**Encode settings and presets**
- **Advanced encoder** (editor ✎ → Output, preset manager): constant quality value (CRF/CQ/ICQ/QP) or average bitrate with maximum,
  encoder speed preset, tune, keyframe interval, B-frames, lookahead, extra encoder options.
- **Track selection** in presets: audio and subtitle languages to keep (in order of preference), leave out commentaries and
  attachments; applied to every file's automatic track plan.
- **Preset manager**: every setting of a preset editable, new / duplicate / rename / update from the side panel / delete,
  import and export; **apply only some parts** (video, audio, subtitles, picture filters, track selection) to the selected files,
  or to the open file from the editor.

**rigaya's GPU encoders: NVEncC, QSVEncC, VCEEncC** (Windows and Linux x64)
- New *Encoder program* in the advanced encoder settings: FFmpeg or NVEncC (NVIDIA) / QSVEncC (Intel) / VCEEncC (AMD).
- When no FFmpeg filter is needed (a plain resize at most) the encoder reads the source itself with GPU decoding (--avhw),
  resizes on the GPU, copies **Dolby Vision (profile 8.1) and HDR10+** and, with *parallel encoding* on, splits the file between
  the GPU's encoder engines (--parallel): the StaxRip way. Otherwise FFmpeg decodes, filters, burns subtitles and trims, and
  sends y4m frames to the encoder. If the GPU reader refuses a file, the FFmpeg path runs by itself.
- Installed from Settings → Components (Windows .7z, Linux .deb unpacked in tools\); a GPU whose FFmpeg encoder fails
  (old driver) can still be chosen when its rigaya encoder is installed. macOS keeps VideoToolbox (rigaya has no macOS builds).

**Audio: qaac**
- **qaac** (Apple Core Audio AAC / HE-AAC, Windows) is the first AAC choice, then libfdk_aac / fdkaac, then FFmpeg's own.
  Apple's CoreAudioToolbox is extracted on your PC from the official iTunes x64 installer (makeportable2 method); KnA never
  redistributes Apple's files.

**Models**
- Settings → Components lists the **Real-ESRGAN upscale models** (download / reinstall, also while the queue runs) and the
  **assistant models** (qwen3, qwen2.5-vl, qwen3-vl, gemma3) pulled through **Ollama** with progress; the first pulled text /
  vision model becomes the assistant's model when none is set.

**CPU**
- x86-64 level detection (v2 / v3 AVX2 / v4 AVX-512), shown with the hardware info; on v4 CPUs (Ryzen 7000/9000, Intel with
  AVX-512) x265 runs its AVX-512 kernels (asm=avx512). .NET, FFmpeg, SVT-AV1 and dav1d pick AVX2/AVX-512 by themselves.

**Previews: no rendering while zapping**
- While the playhead or a trim handle is dragged only the nearest timeline thumbnail is shown; the real frame is rendered when
  the pointer is released (desktop and web). Keyboard steps still render after a short pause.

**Portable, Docker, Proxmox**
- One executable plus a few native libraries. The portable packages (desktop **and now server**) contain FFmpeg, fdkaac,
  NVEncC / QSVEncC / VCEEncC, qaac (without Apple's files), **VapourSynth portable with embedded Python, BestSource and
  L-SMASH-Works** (Windows), dovi_tool, hdr10plus_tool, the Anime4K / FSRCNNX shaders and the five Real-ESRGAN models; they are
  filled by KnA's own component manager (`kna-server --bundle`). PyTorch stays a download (its build depends on the GPU).
- Docker image: NVEncC / QSVEncC / VCEEncC installed with their dependencies (build argument RIGAYA); docker-compose has an
  optional **Ollama** service (`--profile llm`).
- Linux / Proxmox installers: rigaya encoders for the GPUs found, the AnimeVideo v3 model, and the system libraries they need.


**HDR → SDR**
- The SDR picture was too bright: libplacebo measured every scene (dynamic peak detection) and stretched dim ones towards white,
  and its contrast recovery lifted flat areas further. Now the brightness follows the mastering metadata and stays stable;
  scene-by-scene detection is an option (*Adapt brightness scene by scene*).
- **Tone-mapping curve** to choose: Spline (default, balanced), BT.2390 (the previous curve, brighter), BT.2446 method A (ITU, darker),
  Hable (filmic), Mobius (brightest). Measured on a 100-nit grey: 70 % (Mobius), 69 % (BT.2390), 56 % (Spline), 53 % (Hable), 51 % (BT.2446a).
- **No HDR metadata in SDR files**: recent FFmpeg versions passed the source's mastering display and MaxCLL/MaxFALL on to the encoder,
  so a BT.709 file was labelled "HDR SMPTE ST 2086" and some players/TVs showed it with the wrong brightness. They are removed now.

**Queue**
- Finished jobs are recognisable at a glance: coloured status badge with an icon (✓ done, ✓ done with warnings, ✕ error, ■ stopped,
  ▶ running) and a coloured card border, on desktop and web.

**Fixes**
- Editor: "Don't burn any subtitle" stays available after a subtitle is chosen again; opening a tab no longer turns the automatic
  track plan or the file's chapters into custom ones.
- Segmented encoding: audio codec chosen for the final container (WebM), attachment MIME types, delayed tracks kept.

### Italiano

**Codifiche riprendibili**
- Ogni codifica video si può fermare e continuare: un solo FFmpeg scrive il video in pezzi da 60 s (IDR forzato a ogni taglio) e
  dopo uno stop, un crash o un riavvio la codifica riparte esattamente dopo l'ultimo pezzo completato (al fotogramma, senza perdita di
  qualità, senza costi aggiuntivi mentre gira). *Avvia* riprende da solo i lavori fermati, senza chiedere. Audio e sottotitoli
  vengono preparati in parallelo al video.

**Velocità**
- **Decodifica hardware**: con gli encoder GPU la sorgente viene decodificata dalla GPU (NVDEC, D3D11VA, VA-API, VideoToolbox). Era la
  decodifica CPU di un remux UHD HEVC a limitare NVENC (e ogni segmento parallelo decodificava la sua parte). Impostazione: con gli
  encoder GPU / sempre / spenta.
- Codifica parallela (a segmenti): i punti di taglio si trovano con un seek vicino a ogni passo invece di leggere prima tutto il
  file; nessun preroll per segmento salvo con filtri temporali.
- **Anteprime**: un fotogramma non decodifica e filtra più ~8 s di video prima (5 fotogrammi invece di ~200 attraverso tone mapping,
  scala e sottotitoli); il fotogramma di una posizione già lasciata dalla testina viene annullato; i fotogrammi non aspettano più
  miniature e forma d'onda.

**Impostazioni di codifica e preset**
- **Encoder avanzato** (editor ✎ → Uscita, gestione preset): valore di qualità costante (CRF/CQ/ICQ/QP) o bitrate medio con massimo,
  preset di velocità dell'encoder, tune, intervallo dei keyframe, B-frame, lookahead, opzioni extra dell'encoder.
- **Selezione tracce** nei preset: lingue audio e sottotitoli da tenere (in ordine di preferenza), esclusione di commenti e allegati;
  applicata al piano tracce automatico di ogni file.
- **Gestione preset**: ogni impostazione modificabile, nuovo / duplica / rinomina / aggiorna dal pannello laterale / elimina,
  importa ed esporta; **applica solo alcune parti** (video, audio, sottotitoli, filtri immagine, selezione tracce) ai file selezionati,
  o al file aperto dall'editor.

**Encoder GPU di rigaya: NVEncC, QSVEncC, VCEEncC** (Windows e Linux x64)
- Nuovo *Programma di codifica* nelle impostazioni dell'encoder avanzato: FFmpeg oppure NVEncC (NVIDIA) / QSVEncC (Intel) / VCEEncC (AMD).
- Quando non serve alcun filtro FFmpeg (al massimo un ridimensionamento) l'encoder legge da solo la sorgente con decodifica GPU
  (--avhw), ridimensiona sulla GPU, copia **Dolby Vision (profilo 8.1) e HDR10+** e, con la *codifica parallela* attiva, divide il file
  tra i motori di codifica della GPU (--parallel): il metodo di StaxRip. Altrimenti FFmpeg decodifica, filtra, imprime i sottotitoli e
  taglia, e passa all'encoder i fotogrammi y4m. Se il lettore GPU rifiuta un file, parte da solo il percorso FFmpeg.
- Si installano da Impostazioni → Componenti (Windows .7z, Linux .deb estratto in tools\); una GPU il cui encoder FFmpeg fallisce
  (driver vecchio) si può scegliere lo stesso se il suo encoder rigaya è installato. Su macOS resta VideoToolbox (rigaya non ha build macOS).

**Audio: qaac**
- **qaac** (AAC / HE-AAC di Apple Core Audio, Windows) è la prima scelta per l'AAC, poi libfdk_aac / fdkaac, poi l'encoder di FFmpeg.
  CoreAudioToolbox di Apple viene estratto sul tuo PC dall'installer ufficiale di iTunes x64 (metodo makeportable2); KnA non
  ridistribuisce mai i file di Apple.

**Modelli**
- Impostazioni → Componenti elenca i **modelli di upscale Real-ESRGAN** (scarica / reinstalla, anche con la coda in corso) e i
  **modelli per l'assistente** (qwen3, qwen2.5-vl, qwen3-vl, gemma3) scaricati tramite **Ollama** con avanzamento; il primo modello
  testo / visivo scaricato diventa quello dell'assistente se non ce n'è uno impostato.

**CPU**
- Rilevamento del livello x86-64 (v2 / v3 AVX2 / v4 AVX-512), mostrato con le informazioni hardware; sulle CPU v4 (Ryzen 7000/9000,
  Intel con AVX-512) x265 usa i suoi kernel AVX-512 (asm=avx512). .NET, FFmpeg, SVT-AV1 e dav1d scelgono AVX2/AVX-512 da soli.

**Anteprime: nessun rendering durante lo zapping**
- Mentre si trascina la testina o una maniglia del taglio si vede solo la miniatura più vicina della timeline; il fotogramma vero
  viene generato al rilascio del puntatore (desktop e web). I passi da tastiera generano il fotogramma dopo una breve pausa.

**Portable, Docker, Proxmox**
- Un solo eseguibile più poche librerie native. I pacchetti portable (desktop **e ora anche server**) contengono FFmpeg, fdkaac,
  NVEncC / QSVEncC / VCEEncC, qaac (senza i file di Apple), **VapourSynth portable con Python incorporato, BestSource e
  L-SMASH-Works** (Windows), dovi_tool, hdr10plus_tool, gli shader Anime4K / FSRCNNX e i cinque modelli Real-ESRGAN; li riempie il
  gestore componenti di KnA stesso (`kna-server --bundle`). PyTorch resta da scaricare (la build dipende dalla GPU).
- Immagine Docker: NVEncC / QSVEncC / VCEEncC installati con le loro dipendenze (argomento di build RIGAYA); docker-compose ha un
  servizio **Ollama** facoltativo (`--profile llm`).
- Installer Linux / Proxmox: encoder rigaya per le GPU trovate, il modello AnimeVideo v3 e le librerie di sistema che servono.


**HDR → SDR**
- L'immagine SDR era troppo luminosa: libplacebo misurava ogni scena (rilevamento dinamico del picco) e spingeva quelle scure verso il bianco,
  e il suo contrast recovery schiariva ancora le zone piatte. Ora la luminosità segue i metadati di mastering e resta stabile;
  il rilevamento scena per scena è un'opzione (*Adatta la luminosità scena per scena*).
- **Curva di tone mapping** a scelta: Spline (default, bilanciata), BT.2390 (la curva precedente, più luminosa), BT.2446 metodo A (ITU, più scura),
  Hable (cinematografica), Mobius (la più luminosa). Misurato su un grigio a 100 nit: 70 % (Mobius), 69 % (BT.2390), 56 % (Spline), 53 % (Hable), 51 % (BT.2446a).
- **Niente metadati HDR nei file SDR**: le versioni recenti di FFmpeg passavano all'encoder mastering display e MaxCLL/MaxFALL della sorgente,
  così un file BT.709 risultava "HDR SMPTE ST 2086" e alcuni player/TV lo mostravano con la luminosità sbagliata. Ora vengono rimossi.

**Coda**
- I lavori conclusi si riconoscono a colpo d'occhio: badge di stato colorato con icona (✓ completato, ✓ completato con avvisi, ✕ errore,
  ■ fermato, ▶ in corso) e bordo della scheda colorato, sia nell'app desktop sia nel web.

**Correzioni**
- Editor: "Non imprimere sottotitoli" resta disponibile dopo aver scelto di nuovo un sottotitolo; aprire una scheda non rende più
  personalizzati il piano tracce automatico o i capitoli del file.
- Codifica a segmenti: codec audio scelto per il contenitore finale (WebM), MIME type degli allegati, tracce con ritardo mantenute.

## v3.1.0 — 2026-11-13

### English

**Per-file editor — Tracks**
- Every stream of the file is listed (video, audio, subtitles, attachments) in every profile, **Demux included**; plans saved by
  older versions get the missing tracks back (unticked).
- **Copy or convert each track from the list**: video *copy* (no re-encoding), audio *copy* or AAC / HE-AAC / Opus / AC-3 / E-AC-3 /
  FLAC / … with its own bitrate, subtitles *copy* or SRT / ASS / WebVTT / mov_text, checked against the container.
- **Attachments**: add any file (fonts, covers, text…) with the right MIME type, remove the added ones, untick the file's own.
- **Chapters**: listed with time and title; add, remove, rename, move, "every 5 minutes", back to the file's chapters.
- **Demux**: the ticked tracks, attachments and chapters are what gets extracted (the old "Streams to extract" box is gone).

**Trim with several segments**
- Keep as many parts as you like: they are **joined into one file** (each part made with the job's settings, then joined without
  re-encoding; chapters are moved onto the joined timeline) or turned into **N queue jobs**, one per segment ("… - part N").

**AI upscaler runtime (Python + PyTorch)**
- **No Python needed**: when no suitable Python (3.11–3.14) is installed, KnA downloads a portable one (python-build-standalone,
  SHA-256 verified) into its data folder. Current PyTorch requires Python 3.11+: older environments are rebuilt.
- PyTorch build matched to the machine: the newest **CUDA build the NVIDIA driver supports** (RTX 50 / Blackwell included),
  newest ROCm on AMD/Linux, MPS on macOS, CPU otherwise; the GPU is checked after installing.
- Update check against PyPI: *Components* shows installed vs latest PyTorch and offers the update.

**Installers**
- Native installers: Proxmox VE container script and a wizard for Linux / LXC (Debian, Ubuntu, Fedora, Arch).
- Proxmox script: single review screen, language choice, rollback on failure, bind mounts picked from the host's mount points,
  resize and update of existing KnA containers, disk sized from the choices.

**Fixes**
- Editor: the selected buttons (segment, *Final*) were unreadable in the desktop app.
- ShellCheck warnings in the installers.
- fdkaac for macOS is built again (one build per architecture joined with `lipo`): it was missing from v3.0.0.

### Italiano

**Editor per file — Tracce**
- Vengono elencati tutti i flussi del file (video, audio, sottotitoli, allegati) in ogni profilo, **Demux compreso**; i piani salvati con
  le versioni precedenti riottengono le tracce mancanti (senza spunta).
- **Copia o converti ogni traccia dalla lista**: video *copia* (senza ricodifica), audio *copia* oppure AAC / HE-AAC / Opus / AC-3 / E-AC-3 /
  FLAC / … con il proprio bitrate, sottotitoli *copia* oppure SRT / ASS / WebVTT / mov_text, verificati con il contenitore.
- **Allegati**: aggiungi qualsiasi file (font, copertine, testi…) con il MIME type corretto, rimuovi quelli aggiunti, escludi quelli del file.
- **Capitoli**: elencati con tempo e titolo; aggiungi, rimuovi, rinomina, sposta, "ogni 5 minuti", torna ai capitoli del file.
- **Demux**: vengono estratti tracce, allegati e capitoli spuntati (il vecchio riquadro "Flussi da estrarre" non c'è più).

**Taglio a più segmenti**
- Tieni quante parti vuoi: vengono **unite in un unico file** (ogni parte prodotta con le impostazioni del lavoro, poi unite senza
  ricodifica; i capitoli vengono spostati sulla nuova timeline) oppure diventano **N elementi in coda**, uno per segmento ("… - parte N").

**Runtime dell'upscaler AI (Python + PyTorch)**
- **Python non serve**: se non c'è un Python adatto (3.11–3.14), KnA ne scarica uno portabile (python-build-standalone, verificato con
  SHA-256) nella sua cartella dati. L'attuale PyTorch richiede Python 3.11+: gli ambienti più vecchi vengono ricreati.
- Build di PyTorch adatta alla macchina: la **build CUDA più recente supportata dal driver NVIDIA** (RTX 50 / Blackwell comprese),
  ROCm più recente su AMD/Linux, MPS su macOS, CPU negli altri casi; dopo l'installazione viene verificata la GPU.
- Controllo aggiornamenti su PyPI: *Componenti* mostra la versione di PyTorch installata e la più recente e propone l'aggiornamento.

**Installer**
- Installer nativi: script per container Proxmox VE e procedura guidata per Linux / LXC (Debian, Ubuntu, Fedora, Arch).
- Script Proxmox: schermata di riepilogo unica, scelta della lingua, ripristino in caso di errore, bind mount scelti tra i punti di mount
  dell'host, ridimensionamento e aggiornamento dei container KnA esistenti, disco dimensionato in base alle scelte.

**Correzioni**
- Editor: i pulsanti selezionati (segmento, *Finale*) erano illeggibili nell'app desktop.
- Avvisi ShellCheck negli installer.
- fdkaac per macOS torna a essere compilato (una build per architettura unite con `lipo`): mancava nella v3.0.0.

## v3.0.0 — 2026-11-13

First release of KnA 3 (Konjiki no Autoencoder): desktop app and web server on .NET 10, rewritten from Tanoshimi no Autohardsubber.
See the [README](README.md) for the full feature list.
