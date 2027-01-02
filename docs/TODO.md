# KnA — next work (requested by the user)

Work through it in order, on `master`; ask before releasing. Every point is confirmed by the user. Guiding rule for
all of them: CLAUDE.md, "it is an *auto*encoder" — the user is never forced to do anything for an encode to come out
right; optional controls are fine, a required manual step or a silent loss is a bug.

## Session plan: one slice per session (usage limits)

Asked by the user (2026-12-09): the 5-hour and weekly usage limits are shared with the user's chats, and a long session
(context summarised, the full suite run many times) uses a lot of them. So the open work is cut into slices that each
fit one session: **start a new session for each slice**, do only that slice, run the tests as CLAUDE.md says (the full
suite once, before the commit), commit, push, tick it here. `/master` takes the first slice not ticked. A slice that
turns out bigger is split here before going on, not finished in an overlong session.

Point 7 — audio converter (details in point 7 below):
- [x] **7.S1 Subsonic: account and connection** — check the Subsonic / OpenSubsonic docs first; settings entry (URL,
  user, password in the keychain / server secrets), token + salt auth, API key extension, `ping` +
  `getOpenSubsonicExtensions`, test button saying what the server supports; desktop + web; tests against a fake server.
- [x] **7.S2 Subsonic: browse and convert** — artists / albums / songs / search / playlists / starred, select and
  convert with a preset or quick destination; originals through `download` (JSON error with HTTP 200 handled);
  result downloaded; playlist folder with `.m3u8`.
- [x] **7.S3 Subsonic: write back (mounted folder)** — path mapping from the API's `path`, write test, atomic write,
  rescan (`startScan` / `getScanStatus`); "downloaded / written back / both" per job.
- [x] **7.S4 Subsonic: SFTP / SMB client** — check licence and platforms of the libraries (SSH.NET, SMBLibrary…) before
  choosing; host key pinned; same write test and atomic write; bundled in every package.
- [x] **7.S5 Subsonic: automatic rules** — polling for new albums, conditions and actions, dry run, log, idempotent,
  offline / revoked password said.
- [x] **7.A1a Autotagger engine: MusicBrainz lookup by tags and durations** — MusicBrainz's API rules checked
  (1 request/s, a meaningful User-Agent, 503 when exceeded); release search + lookup; match scoring on track count,
  durations, titles, album and artist; tags written per format (TagLibSharp, LGPL-2.1: checked) with MBIDs as Picard
  names them; undo (previous tags kept); written on a copy then swapped in.
- [x] **7.A1b Autotagger: review list on desktop and web** — pick an album, candidates side by side with the current
  tags, pick the release, edit fields, write; undo button; "Fix the tags" in quick mode.
- [x] **7.A2a Autotagger: covers** — Cover Art Archive's front image for the chosen release: `cover.jpg` and embedded
  pictures added where there are none (never replaced), undoable.
- [x] **7.A2b Autotagger: acoustic fingerprints** — Chromaprint (`fpcalc` bundled in every package, or FFmpeg's
  `chromaprint` muxer) + AcoustID lookup. Checked 2026-12-19 (acoustid.org/webservice): an application key registered
  by whoever ships KnA (acoustid.org/new-application; asked to the user), at most 3 requests/s, non-commercial / open
  source free; **from 1 January 2027 every lookup needs the person's own user key** — got with AcoustID's link flow
  (`user/request_link`, a code the person approves at acoustid.org/link, `user/link_status`), kept in the keychain /
  server secrets. Then the automatic mode above the threshold.
- [x] **7.A3 Autotagger: in jobs, rules and Subsonic libraries** — a step of the conversion, "Fix the tags" in quick
  mode, rules on libraries (needs 7.S3).
- [x] **7.F0 foobar2000: study only** — design written in point 7 (licence, command line, SDK, 64-bit, Mac).
- [x] **7.F1 foobar2000: find the user's install** — detection (Windows paths / registry / portable, macOS app), version
  and x86/x64, list of installed components; Settings → foobar2000 on desktop and web; said plainly when missing.
- [x] **7.F2a foobar2000 decode, KnA's side** — protocol (docs/foo_kna-protocol.md), `Foobar2000Companion`, music jobs
  decode what FFmpeg cannot read through foo_kna (WAV in the work folder, tags from foobar2000), tested with a fake.
- [x] **7.F2b foo_kna component itself** — C++ (SDK 2026-12-03) speaking that protocol (input_helper decode, float32
  blocks, meta); a Windows CI workflow building x64 / x86 (the SDK downloaded there: foobar2000.org is not reachable
  from Claude's container); the `.fb2k-component` in KnA's Windows packages; Settings → foobar2000 "Install foo_kna"
  (copy into the profile's user-components folder while foobar2000 is closed). FFmpeg stays the default.
- [x] **7.F3a foo_kna: "Send to KnA"** — foobar2000's context menu starts KnA's desktop app with the selected files.
- [x] **7.F3b foo_kna: the user's DSP chain on the way** — study first: the SDK exposes the playback chain
  (`dsp_config_manager`) and `dsp_manager` to run one; whether named DSP presets (Preferences → DSP Manager) can be
  read through documented APIs is not known. Then: an optional "dsp" field in the decode request, the music panel
  choosing it, the log saying which chain ran.
- [x] **7.F4a foo_kna: tags** — read / write through foobar2000's tag engine (optional).
- [x] **7.F4b foo_kna: macOS** — the macOS build (SDK sources), checked in CI against a real foobar2000 for Mac; detection
  of its components (`~/Library/foobar2000-v2/user-components`), install from Settings, in the macOS packages.

Asked for in point 7 but never cut into slices until now (2026-12-22; the user says which come next):
- [x] **7.F5 foobar2000's converter presets** — imported as music presets (Settings → foobar2000, desktop and web). Since
  2.26 each preset is `<profile>/converter presets/<name>.ini`; the undocumented `encodingParams` blocks were worked out from
  presets a real 2.26.4 saved in CI (2026-12-24): all its encoders, plus the "Custom" command lines KnA recognises. A block
  not as expected is refused, never guessed; every difference is said before importing. The DSP chain is kept and runs in
  foobar2000 (foo_kna 1.4, `chain:<base64>`). Older foobar2000 (presets inside `config.sqlite`) is not read.
- [x] **7.M1 Music presets of the user's own** — saved from the Music window, listed with the destinations everywhere.
- [x] **7.F6 "Send to KnA" with a destination** — a preset or quick destination chosen in foobar2000's menu; album + CUE.
- [x] **7.S6 Subsonic from the desktop in client mode** — browse, convert and rules through the server.

Point 8 — *arr integration (questions answered by the user on 2026-12-24, see point 8):

- [x] **8.1 Engine** (`src/KnA.Core/Arr/`) — client of the three APIs, rules, folders found by themselves, the service: imports
  read from the history, conversion, swap with a way back, rescan, image + CUE given to Lidarr track by track.
- [x] **8.2 Server and web page** — `ArrHost` (Core, shared with the desktop), `ArrEndpoints`, `arr.js`: instances, rules, webhook, dry run, library.
- [x] **8.3 Desktop** — `ArrPanel`: the same in Settings, keys in the keychain, no webhook (it looks every 10 minutes); in client mode the server's apps.
- [x] **8.4 The three real programs in CI** (`tests/arr/e2e.py`, workflow `arr.yml`: Radarr 7.1.2, Sonarr 4.0.20, Lidarr 3.1.6),
  and docs/ARR.md. Checked there: the webhook KnA makes, folders found by themselves, replacement with the same name and with another
  one (MP4 to MKV), quality / group / languages / monitoring kept, a hard-linked download untouched, `kna-skip`, both files
  kept, a whole album to Opus, an image with its CUE sheet split into the right release, no loops. Found on the way: folders
  named "… [FLAC]" were taken for KnA's own output and skipped.

Point 2 — the result sent back while it is written (the user gave the go-ahead on 2026-12-25; design in point 2):

- [x] **2.R1 Engine, FFmpeg encoders** — `ResultPieces`, `PieceReceiver`, the file made on the client; chosen by itself.
- [x] **2.R2 NVEncC / QSVEncC / VCEEncC** — each segment of `ChunkedEncoder` is one run of FFmpeg's y4m pipe into the encoder
  (`RigayaRunner.EncodePipeAsync`); HEVC gets Dolby Vision / HDR10+ on the client, AV1 with them is refused, and so is a variable
  frame rate (y4m has no times: each piece would round, the sound would drift). Checked with a stand-in encoder, client gone and
  back included; never on a real card (point 5).
- [ ] **2.R2b Joined cuts sent back in pieces** — still refused plainly. Each kept part encoded as pieces, the rest and the
  chapters remapped on the client.

- [x] **2.R1b Pieces sent back: the encode can stall** (2026-12-29) — found by running the test 12 at a time on a busy machine (1 in
  12 failed after 3 minutes, now 24 of 24 pass). `StreamRelay` handed out the last request first: with segments side by side one
  reader could be overtaken without end, and its wait ran out although the client was there and sending; the job then stopped
  with "the computer stopped sending". The stall was in the first run, the test only waited on: it now ends at once. Requests are
  served in order, the wait counts only when nothing at all arrives, what an absent client had been asked for is asked again for
  every reader, and a program that closes its connection no longer leaves a read behind that times out in the next run.

Point 5 — a test anybody can run (asked by the user, 2026-12-25: "a test for every platform, automatic, to give you the
results and for people who want to know whether KnA is for them on their devices", then "compatibility and also flows").
"Flows" is read as KnA's whole paths, from a source file to the finished and checked result; stream extraction is among them.
- [x] **5.C1 The answer in plain words** — button on desktop and web (empty queue, Hardware panel, Settings → General): what
  works, what doesn't, how long a film takes on the graphics card and on the processor; the report saved by the person,
  never sent; the technical details on request.
- [x] **5.C2 Video flows** — `HardwareCheckFlows.cs`, in the same test and report, with a "Whole jobs" line in the answer: a
  film made there (5.1 and stereo audio, ASS with a font of its own, PGS, chapters; the font and the pictures are embedded,
  made by `build/make-check-assets.py`) through quick mode (size limit kept; every destination in the full test, one per
  group in the short one), remux to MKV / MP4 (PGS read by OCR), demux, a trimmed encode keeping everything, burned text
  and picture subtitles, a VapourSynth chain, an encode stopped and continued.
- [x] **5.C2b Stop and continue with NVEncC / QSVEncC / VCEEncC** — one file at full speed as before; after a stop or a crash
  `RigayaRunner.ContinueAsync` keeps what is before its last closed keyframe and the encoder goes on with `--trim` (its own
  reader) or FFmpeg seeks (pipe). `--trim` decodes from the start of the file: some minutes on a long 4K film; `--seek` is quicker
  but not exact (rigaya's documentation). Starts again, and says why, with VFR, discs, a changed frame count and HDR10+ copied into AV1.
  Checked frame by frame with a stand-in encoder, stopped twice, with and without a trim; **not on a real card**, nor `--trim`
  together with `--dolby-vision-rpu` after a stop. VideoToolbox, tried on GitHub's
  virtual Mac (2026-12-29, FFmpeg 9.1): forced keyframes are real IDR frames (H.264 and HEVC), but with HEVC and B-frames the
  first piece of the segment muxer had 93 frames of 96 (negative times refused). So it stays out of
  `CommandBuilder.ResumableEncoder` and goes on by segments (`CanResumeOneByOne`, over two minutes: the test's clip is shorter,
  hence its warning). Not tried: HEVC with `-flags +cgop`.
- [x] **5.N1 NVEncC conversions that stopped on a real NVIDIA card** (2026-12-31, first report from one) — five whole jobs failed
  with "non monotonically increasing dts". With exactly one B-frame, which NVIDIA's H.264 presets P1–P3 choose, NVEncC counts no
  reordering delay (`videoDelay`, NVEncUtil.cpp, the same in 9.45 and 9.46) and writes the times 0, 2, 1. KnA now asks for 3 B-frames
  there, as P4–P7 do by themselves, turns a hand-set 1 into 2 and says so, and encodes again without B-frames if the error comes
  all the same (`RigayaRunner.RunEncoderAsync`). The sixth, "stopped, then continued", was a false alarm: the repeated clip had a
  gap at every repeat, two frames rounded to one number in the check's decode, and for the same gaps the encode could not go on.
  Looked at and left: a raw stream muxed afterwards, as Av1an does with x264 / x265 (`output_extension`; MKV with FFmpeg's
  encoders): H.264 / HEVC raw has no times, so gaps and variable frame rates would be lost, and what a stop left could not be counted.
  **Not on a real card yet**: the fix, and a real continuation, wait for the next report.
- [ ] **5.C2c Small things seen by the whole jobs** — on one Linux run with FFmpeg 9.1 the encode stopped and continued had
  385 frames instead of 384 (384 on Windows and here): find whether the join or the looped test clip adds it
  (since 5.N1 the clip has no gaps: look again first).
  `FilterPresetUiTests.A_gpu_filter_parameter_is_set_with_a_control` failed once in the full suite on a busy machine and
  passes alone.
- [x] **5.G1 Every maker of graphics cards the same way** (asked by the user, 2026-12-28: not NVIDIA only, also Intel, AMD and
  integrated cards) — `GpuMakersTests`: a whole command for each hardware encoder, the card taken with one card of any maker
  and with two (integrated + dedicated), the CPU when the card does not answer, the makers read on Windows and Linux.
  `EncoderCommandCheck` holds every command against the encoder's own table (`ffmpeg -h encoder=…`: names, ranges, named
  values, pixel formats), in the suite with the FFmpeg installed (Ubuntu's: NVIDIA, Intel, VA-API) and in the hardware
  check with the package's FFmpeg (AMD, Vulkan, Apple too). Found and fixed: the VA-API render node fixed to `renderD128`
  (now every node is tried: `FfmpegCapabilities.VaapiDevice`), 10 bit lost with two cards, a false "AMD's encoder does not
  answer" on every Linux with Mesa, Quick Sync VP9 / MPEG-2 with a lookahead, CineForm's "film1++"; and, read from the
  tables of the Windows package's FFmpeg 9.1 on GitHub's runner: a bitrate with the Vulkan encoders (`-rc_mode VBR`; theirs is
  `vbr`, FFV1's alone `VBR`), VVC's quality range (63, not 255), "uhq" offered for H.264 on NVENC. AMD AMF's 64 commands, Quick Sync's 124 and
  VA-API's 89 are accepted there. Without the cards it
  proves that the commands are well formed and that KnA picks and falls back as written; that the cards then encode is
  still point 5's "Intel" and "AMD" lines.
- [x] **5.G3 AMD next to another maker's card, from the first report of a real PC with two cards** (2026-12-31) — (1) FFmpeg's AMF
  with GPU decoding: `-hwaccel d3d11va` opened the other card and AMF refused it; the device is now picked by its maker
  (`-init_hw_device d3d11va=…,vendor_id=`, ffmpeg.org/ffmpeg.html), for Quick Sync too, which did not fail but decoded on the
  wrong card. (2) The before/after frame of the GPU filters failed with every rigaya encoder: their `--seek` starts at the
  first keyframe after the time (rgy_input_avcodec.cpp), and the test clip has one, at the start; FFmpeg now cuts the
  frames (right frame also in a long GOP). A failure brings the command and the encoder's whole output to the report.
  (3) "This GPU does not encode HEVC": the check only tried 10 bit; it now checks at 8 bit what works at 8 bit. Not run on a
  card: the next report confirms.
- [x] **5.G3b 10 bit that only rigaya's encoder makes** (2026-12-31) — on the integrated AMD card FFmpeg's `hevc_amf` fails at
  Init with 10 bit, VCEEncC wrote 10-bit samples but announced the profile "Main" (it keeps Main when the driver does not list
  Main 10: vce_core.cpp), which is not valid for 10 bit. The hardware test now asks rigaya's encoder too, with the options of a
  real job (`--profile main10` named, then left to the encoder), opens the file again and accepts it only at 10 bit, with
  the right profile and decoding clean (`RigayaTenBit`, `EncoderCapability.Rigaya10`). Then the job stays on the card;
  otherwise it goes to another encoder as before. Every rigaya encode at 10 bit is checked again at the end. Size and quality
  samples, made by FFmpeg, are measured at 8 bit on such a card (the quality check says so). Third report
  (2027-01-01): HEVC Main 10 by VCEEncC confirmed on the integrated AMD card.
- [ ] **5.G2 What 5.G1 left open** — NVENC's tune "uhq" (HEVC, AV1) is offered for every FFmpeg, but FFmpeg has it from 7.1:
  with an older FFmpeg of the user's own the check warns; offer the tunes the installed encoder lists, desktop and web.
  Done (2026-12-28, the user: "fallo proseguire"): a job or preset that names a card which does not answer here goes on
  with another card at the same bit depth, else the processor, and says so (`EncoderFallback`); it stops only when
  nothing makes the codec. The order with two cards is fixed (NVIDIA,
  Intel, AMD, Apple, VA-API, Vulkan), not measured: an Intel integrated card comes before a dedicated AMD one.
- [x] **5.S1 The maximum size is kept** (2026-12-31, from the first hardware report on a real NVIDIA card) — quick mode asked for
  3 MB and NVEncC made up to 3.2, with the job "Done": in one pass its average was 11-14 % too high on an 8 s clip, and nothing
  looked at the finished file. Now the file is measured, with every encoder (NVEncC, QSVEncC, VCEEncC, FFmpeg's, joined cuts,
  segments): over the limit, it is encoded again with the video lowered by what was missed (`SizePlanner.Lower`);
  if it still does not fit (an encoder that does not follow the bitrate, a copied video, pieces encoded by a server, a size too
  small) the file is kept and the job ends with a warning that says both sizes. A stop during the new encode goes on from there
  (`SizeFix`, in the saved queue). Megabytes to MiB is no longer rounded up. Tried with a simulated encoder that misses by
  30 %. **Second report, same day**: two of the four fit; the other two stayed at 3.01 and 3.03 MB, because NVEncC asked for 2-3 %
  less made the same file and KnA stopped there. Now a new go lowers the video by at least 5 %, then 15 % and 30 % while the size
  does not move, up to four times; the log lists every go in one line and the check says how many. Tried with a simulated
  encoder that moves in steps. Third report (2027-01-01): every limit kept on the real cards, in at most three goes.
- [ ] **5.T1 Tests that pass without running** — about 60 tests return at once when a program is missing (`if (tools is
  null) return;`): in CI's `test` job only FFmpeg and fdkaac are installed, so the Dolby Vision mux, OCR, VapourSynth and
  mkvmerge tests are green there without having run (2026-12-28: 698 "passed" here and in CI). Install mkvmerge,
  Tesseract, dovi_tool, hdr10plus_tool and VapourSynth in that job and make a missing program a failure there
  (an environment variable), a visible skip elsewhere.
- [x] **5.C3 Music and folder flows** — in the check (`HardwareCheckMusicFlows.cs`): an album whose CUE names the wrong file to
  FLAC (sample by sample) / Opus / AAC with tags, cover and gains held against FFmpeg's own loudness; a film copied slowly into a
  watched folder. In the suite, against a real kna-server started there (`KnaServer`, `ServerFlowTests`): the desktop app
  sends a film and an album, uses a shared folder in place, is closed and finds its result later; the server's watched
  folder. Two `ClientModeTests` that wanted `KNA_TEST_SERVER` now always run. New tests without FFmpeg are skipped, not
  passed (`FfmpegFact`, `AvaloniaFfmpegFact`: 5.T1 can use them). Found and fixed: a watched folder converting its own results
  without end (names of the user's own), or converting nothing (output folder = the folder), or ignoring folders with a similar
  name; an upload whose answer was lost sent and queued twice, its first result never home.
- [x] **5.C3b A watched folder across a restart** — reproduced first (`WatchFolderRestartTests`): closed or killed in the middle, the
  film waited for a Start and its source was never put away. Now the folder a job came from is saved with it
  (`QueueJob.Watched`), the queue goes on by itself unless the person had stopped or paused it, and what is still to be done
  with a source is done at the next start. A source goes only when every job made from it has finished, it is still the same
  file, and the results are there and as long as it (probed); otherwise it stays and the job says why. Found on the way and
  fixed: a film cut into parts lost its source after the first part, so the others failed; a share not mounted at the start
  lost what waited there, and what was done could be converted again. A shared file or an album whose answer from the server
  is lost is not queued twice (`UploadService.Once`).
- [x] **5.R1 The queue's events** (2026-12-31, from two tests failing now and then in CI; both were real, not the load) — the desktop
  app could close when the queue's order came before a new job's own event (`MainViewModel.OnQueueChanged`); Start pressed
  while files were still being sent to a server was forgotten and they waited there for ever (`RemoteQueue.StartsWhenSent`,
  kept across a restart for films; albums: see 5.C3c); a job removed during its analysis came back into the lists as a
  ghost; what happened while the connection to the server was opening was missed; a file sent during a sync could lose its
  way home. Checked with eight copies of the server tests at once.
- [ ] **5.C3c Small things seen by 5.C3b** — with "restore the queue" off, files a watched folder had queued and not finished
  are forgotten at a restart (they are remembered as seen). An album waiting to be sent is not kept when the app is closed:
  dropped again, it is a new request and may be queued twice. Done: a result that lost something (`ValidationIssue.Loss`: Dolby Vision, HDR10+, HDR, a
  subtitle or audio track, channels, glyphs) keeps its original in the watched folder; mere notes do not.
- [ ] **5.C4 Every platform** — the release workflow runs the check on each package (Mac Apple Silicon / Intel, Linux x64 /
  ARM64, the Docker image), not only Windows; `check-hardware.cmd` dropped or kept as a shortcut; test packages for the
  user's machines (an NVIDIA card, an Apple Silicon Mac, an AMD mini PC).
  Done (2027-01-01): `check-mac` in release.yml, Apple Silicon on macOS 26 and 27 and Intel on 26 (signature, window, the full
  test with VideoToolbox). Left: Linux and the Docker image.
  First run: every AV1 film stopped on a Mac whose chip does not decode AV1 (FFmpeg has no way back to the CPU for that format
  once a card is asked). Now the hardware test tries it on every card (`FfmpegCapabilities.Av1Decoding`) and dav1d reads it
  otherwise. Not checked: rigaya's own reader (`--avhw`) with AV1 on a card without it.
  2027-01-02 audit of the real packages: the Mac one had no `ai/kna_upscale.py`, Windows and Linux had the models in `ai/ai/models`,
  the Mac FFmpeg could not open DVD images. Fixed, and `build/check-package.sh` stops a package with any of these; the Mac
  FFmpeg reads a small DVD image (`build/dvd-sample.iso.gz`, made with dvdauthor) after it is built.
  First report from a real Apple Silicon Mac (2027-01-02): nothing failed. Fixed from it: the window hung at the end of the test;
  placebo.Deband had no Vulkan driver (MoltenVK now in `tools/vapoursynth/vulkan`, announced as Vulkan 1.3: as 1.4 it crashed on
  GitHub's Macs) and refused 10-bit films everywhere; quality and time in the comparison came from different settings; the GPU's name.
  The server flow is not in the check itself (from 5.C3b): the desktop packages have no server; the server packages could
  start a second copy of themselves.

A richer test and a nicer screen (asked by the user, 2026-12-31: "deepen and enrich them, add others, and make their screen
nicer"). 5.C4 stays apart: it is about where the test runs, these are about what it tries and shows.
- [x] **5.E1 The screen** — `CheckSummary.cs`, `HardwareCheckWindow`, `check.js`: what is tried shown before and filled in while it
  runs, part and time, the answer with the speeds as bars, failures gathered by cause (`CheckCause`: the known ones in plain
  words, an unknown message quoted as it is; also in the report), every test grouped by area, only the bad ones on request.
- [x] **5.E2 More videos in** (2026-12-31) — `HardwareCheckSources.cs`: DVD (MPEG-2, anamorphic, program stream), VC-1, VP9 with an odd
  size, AV1, ProRes 4:2:2, 10-bit H.264, a phone's turned video with uneven frames, a screen recording; the short test on the main
  encoder, the full one on every card. Each result is seen next to its source as a player shows it (shape, pictures, times:
  `CompareLookAsync`; what it must catch is in `HardwareCheckSourceTests`). FFmpeg has no VC-1 encoder: that clip was made with
  Windows' own on GitHub's runner (`build/make-vc1-sample.cs`) and is embedded, 146 KB. 4K timed with HEVC 10 bit, result checked; an
  estimate ("≈") only under 4 fps in Full HD. Found and fixed, in the processor's path and in segments: the times of DVD and transport
  streams (they do not start at 0) cut the end off (0.5 s, 1.4 s, in a segment each), a seek there lost what came before the next
  keyframe, a video that begins after its sound moved ahead of it, a variable frame rate evened out by the segment muxer
  (`InputTable.ToArgs` begins, `VideoStream.Late`, `ResumeTests`). **Not run on a card.**
- [x] **5.E2c Two videos the Windows package got wrong** (2026-12-31) — found by 5.E2 on GitHub's runner, where the processor's path reads
  through VapourSynth: a web video of 853x481 stopped the job (VapourSynth refuses odd sizes), a VC-1 film came out twice as fast,
  without a word (.wmv gives no average rate; 48 was taken for 24). FFmpeg reads both now, and also whatever KnA's own script
  cannot open or reads with another length (`JobRunner.ProbeExternalsAsync`); a rate without an average counts as variable, so the
  graphics card's reader does not trim it by frame number.
- [x] **5.E2d The twelve failures of "videos of every kind" on real cards** (2027-01-01, third report: NVIDIA and integrated AMD) —
  (1) Nine were the check's own: in HD a source that declares no colours was compared as BT.601 (FFmpeg's default) with a result
  rightly declared BT.709, which gives exactly those 9.2 levels. It is now seen as players see it (`VideoColours`). The VC-1 length
  on AMD too (a quarter of a second was the finest it could tell). (2) Real: VCEEncC reading the file itself gave a variable frame
  rate back as constant (3 s became 2), NVEncC read a .wmv VC-1 twice over (3.9 s for 2): both now go through FFmpeg.
  (3) Real, found on the way: these encoders were told the colours by the size, not by the source, so a full-range video, BT.601
  in HD (phones) or BT.709 in SD came out with other colours without a word. Now what is declared is kept, in both paths.
  (4) `VideoLength`: in every job of these encoders the video's length is measured against the source's; wrong, FFmpeg reads
  instead; still wrong, the job says so. The phone and AV1 clips now declare full range and BT.601. **Confirmed
  on both cards by the fourth report, the same day**: sixteen of sixteen, the lengths right, ±0.2 to ±0.8 but for the odd size (5.E2g).
- [x] **5.E2f The processor's path lost the colours too** (2027-01-01, seen on GitHub's Windows runner: AV1 at ±5.3, called right) — real:
  a script hands its pictures over without colours and only HDR got them back, so with VapourSynth, the processor's usual reader, a
  full-range or BT.601 HD video came out with other colours. They are put back first thing (`VideoColours.Restore`): ±5.5 → ±1.0,
  tried with VapourSynth on Linux. The check's tolerance goes from 6 to 4.5, and its tests now include a wrong range and a wrong matrix.
- [x] **5.E2g A picture of an odd size on NVIDIA** (2027-01-01) — VP9 of 853x481 was ±3.8 on NVIDIA in two reports, ±1.3 on AMD, called right.
  Not a harmless crop (at most ±2.5 in a simulation): NVEncC asks the card for 481 rows and looks for the colours right after them, while FFmpeg
  always asks for an even number; the colours then sit two rows too low. The simulation gives about as much more as the card did; that it is
  this, only the card can say. An odd size now goes through FFmpeg with these encoders (±0.5), as on the processor; the
  check's tolerance goes from 4.5 to 3. **Not enough** (fifth report, the same day): still ±3.8, because FFmpeg decoded with the card too.
- [x] **5.E2h Odd sizes, one rule for every path** (2027-01-01, asked by the user) — NVIDIA's decoder gives no odd size and rounds it down
  (FFmpeg's own commit, ffmpeg-devel 2017-11, 220832), while FFmpeg looks for the colours after a size rounded up: the likely cause of the
  ±3.8, not proven on the card. `VideoEncoders.HwDecodeArgs` gives nothing for an odd size: no card decodes it, for any encoder, preview
  or measure. `EvenSize`: 4:2:0 needs both sides even, 4:2:2 the width, 4:4:4 nothing; the last column / row is repeated plane by plane
  before every other filter. Measured: every source pixel identical in the three chromas (the resize of before changed the whole picture, 42 dB;
  a cut loses the edge; FFmpeg's pad alone paints over the last column of colours). The user is told. The steps and the warning of a GPU
  job say who decodes. **Confirmed on both cards by the sixth report, the same day**: 150 passed, none failed, VP9 854x482 at ±1.3 on
  NVIDIA (it was ±3.8) and ±1.6 on AMD; the wrong picture came from the card's decoder.
- [x] **5.E2j The commands of an encoder without its card, tried together** (2027-01-01) — QSVEncC's 71 took 43 s instead of 3 in two
  reports. The commands and the program were the same as before; on GitHub's Windows they always took 30-40 s (VCEEncC 120-290), so
  it is the program without its card, why is not known. Now up to eight at a time, the report says how many never ended, and what
  those wrote is read: before, a refusal followed by a hang would have passed for accepted. **Measured on GitHub's Windows** (four
  threads): QSVEncC 34 → 6.5 s, none hung (half a second a command, each of them), VCEEncC 216 → 31 s with 24 stopped, NVEncC 1.6 → 0.8 s.
- [ ] **5.E2i Left open by 5.E2h** — CineForm only takes widths that are multiples of 16 (FFmpeg's cfhd encoder stops: 1366 or 854 wide
  videos fail); a VapourSynth chain of the user's on an odd 4:2:0 video stops, because VapourSynth refuses the size (KnA's own
  standard script already leaves those to FFmpeg): say it, or hand it over even.
- [ ] **5.E2e Left open by 5.E2d** — VC-1 in .wmv: FFprobe says 48 for a film of 24, so every frame is encoded twice (right to the
  eye, twice the work): measure the rate from the packets' times. Why VCEEncC loses the times is not known (its source keeps
  them as far as AMF's decoder; the driver there was old): with a new driver try again, the card's own reader is faster. RGB sources (4:4:4 screen recordings)
  go to YUV with FFmpeg's default matrix: check what the encoder is told.
- [ ] **5.E2b Left open by 5.E2** — (1) MKV with a variable rate and a "default duration" is taken for constant (FFprobe gives the same
  `r_frame_rate` and `avg_frame_rate`): with NVEncC / QSVEncC / VCEEncC a trim counts frames, so it would cut in the wrong place;
  read some packets' times instead. (2) A video that begins after its sound (recordings) with those encoders' own reader: see on a
  card whether they keep the start (`RigayaRunner`, `State.Start`); only the FFmpeg pipe is fixed. (3) Their pipe (y4m) has no
  times: a phone's turned video, which goes that way, comes out at a constant rate.
- [ ] **5.E3 More of the graphics cards** — Vulkan encodes (found by the test, never tried), every codec of the second card, two encodes
  at once, a card that does not answer replaced by another or by the processor (`EncoderFallback`) in a real job.
- [ ] **5.E4 Sound, codecs and disk** — every audio encoder, 5.1 to stereo, loudness, audio and video in step after a trim; VVC,
  VP9, ProRes, FFV1 on the processor; whether the disk keeps up and has room for a film.
- [ ] **5.E5 Compared with last time** — the last result kept and shown when the window opens; after an update, what works now
  and what no longer does; a button that repeats only what failed.
- [x] **5.E6 Component by component, and their health** (asked by the user, 2026-12-31, server included) — `CheckComparison.cs`: each card
  by its own name and the processor side by side (codecs, HEVC 10 bit, HDR, filters, a film's times), "it cannot" / "the test failed" /
  "not tried" told apart, the differences in one line each; the processor is now tried next to a card (from 5 fps in Full HD).
  `HardwareCheckHealth.cs`, `ComponentHealth.cs`: free memory (a container's limit too), room and write speed of the disks, disk health as
  Windows and macOS tell it, NVIDIA heat / power / PCIe lanes during the speed test (`nvidia-smi -q`), Intel's heat counters on Linux,
  AMD's driver against the AMF version VCEEncC is made for, a card a container cannot use. No administrator's rights: what cannot be
  read is said. The window, the page (the server's machine, administrators only) and the report. **Not run on a card, on Windows or on a Mac.**
- [ ] **5.E6b Left open by 5.E6** — heat of AMD and Intel cards and of AMD processors (Linux `hwmon`; Windows gives none without
  administrator's rights); a laptop on battery or in power saving; the driver's age for Intel; two cards of one maker told apart; the
  comparison's missing part, "videos of every kind" and whole jobs on each card, comes with 5.E3.

KnA diagnoses itself (asked by the user, 2026-12-31: "KnA must be able to diagnose itself"). Not a test to start by hand: KnA notices
what is wrong, in itself or in the computer, says it with the remedy, on the desktop and on the server; a safe remedy is applied by KnA,
which says so. Nothing is sent; nothing heavy while it converts.
- [x] **5.D1 At the start and once a day** — `SelfCheck.cs`, for both: 15 s after the start and the detection, then every day (every hour while
  something is wrong, so a notice goes with its cause): the programs are there and start (`ProgramCheck.cs`, shared with the test), the data
  and temporary folders can be written, room, disks the system calls failing, a card that stopped encoding, a driver that changed (from → to,
  tested again). While the queue runs no program starts. Notices with why and what to do in the main window and in the web page's
  overview (administrators), "do not tell me again" until the cause goes and comes back, the server's log; what cannot be read is said.
  **Not run on a card, on Windows or on a Mac.**
- [ ] **5.D2 Where else it is seen** — the desktop's system notification when the window is not in front; the notifications of a
  watched-folder server; a sign on the page's "Overview" button while the queue is open. (The notices themselves came with 5.D1.)
- [x] **5.D3 A failed job explains itself** — `KnownCauses.cs`, one list for the test, the self-check and the jobs: what happened and what to do in the
  queue (window, page, the page's overview), the original message and the log below. A job is read by its message, then by the last program's
  lines in the log, then by the system's error number; the cause is kept in the saved queue. Not recognised: said, never guessed; KnA's own plain
  sentences are left as they are. FFmpeg's messages checked in its source. An account that does not run the server reads the cause without
  the machine's folders, programs and versions. What a finished file lacks is explained too. **Not seen on a real failure of a card.**
- [ ] **5.D3b Left open by 5.D3** — NVEncC / QSVEncC / VCEEncC's own messages (only FFmpeg's and the system's are known); a file that
  cannot be read explained as soon as it is added, not when it is converted; the reason also in notifications and Radarr / Sonarr's list;
  a job's log, which its owner can open, still names the server's folders.
- [ ] **5.D4 Safe remedies by itself** — a missing program restored from its official download, left-over temporary files removed
  when the disk is full, the detection repeated after a driver stops answering; each told, none that touches a person's files.
- [ ] **5.D5 During a conversion** — much slower than that machine usually is, heat or a disk filling up noticed while it works, and said
  before it fails.

Quality profiles out of the test (asked by the user, 2027-01-01: "from these tests you could also draw quality profiles, without upsetting the
program"). Ordinary built-in presets, no new screen, nobody's settings changed; they must fit any computer, tested or not.
- [x] **5.Q1 Three profiles fitted to the machine** (2027-01-01) — `MachineProfiles.cs`: "This computer — Fast / Balanced / Best quality", first among the
  presets (window, page, command line, watched folders), marked `Preset.Machine`. HEVC 10 bit on the card the test timed fastest, else
  in the usual order; a card with 8 bit only is not "Best quality". The test times each profile with the encoder KnA really uses (about a
  minute more with two cards); "Fast" takes Balanced's steps where its own save under 10 %, "Best" where its own would take over twelve hours.
  The speeds are kept with the cards' names (`AppSettings.ProfileSpeeds`), not with the driver. The times are said to be estimates, or
  missing. Only from the button: `--check-hardware` by hand writes the profiles in the report and keeps nothing.
- [x] **5.Q1b The right card for "Best quality"** (2027-01-01) — first report from cards (a dedicated one and an integrated one, all three
  profiles timed on both): "Best quality" went to the integrated one for a few frames per second more, because makers' slowest steps are not
  the same work. It now goes to the card that is faster at "Balanced"; worked out from the speeds already kept, no new test.
- [x] **5.Q2 Quality at the same size** (2027-01-01) — `EncoderQuality.cs`, `QualityClip.cs`, `HardwareCheckQuality.cs`: with two encoders or more that
  make HEVC at 10 bit, the test encodes a four-second clip drawn by KnA (night, movement, close-up; grain, 1080p) as whole jobs, with the encoder and
  the steps of "Best quality", at four quality levels; VMAF (the "neg" model, made for judging encoders) against weight, scene by scene, compared
  where the lines overlap. "Best quality" moves to another card only for at least one VMAF point more, in every scene, and a film under
  twelve hours; otherwise the faster card stays. The processor is measured from 25 fps in Full HD and never takes a card's place: what it
  would save and how long it would take are said. Shown in the comparison (window, page, report) and in the preset's note, as an estimate. Checked with
  x265 only: against itself at other levels 0.05 points, presets in their known order. **Not run on a card.**
- [ ] **5.Q2b Left open by 5.Q2** — the quality level of each profile aimed at the same VMAF on every card (today "very high" weighs and looks
  different from maker to maker); "Fast" and "Balanced" measured too; the clip held against a few freely licensed films, to see
  whether one point is the right margin; VMAF does not see banding well, and the night scene would need a measure that does.
- [ ] **5.Q3 Where else the measures serve** — quick mode: Fast / Balanced / Best for "TV" and "Archive", and its card chosen by the measured
  speed, not by the makers' order (`QuickMode.PickEncoder`, `EncoderFallback`); AV1 offered where the card makes it and the
  measure says it is smaller; 4K times in the profiles' line.

Dependencies ("update the dependencies of everything", asked by the user on 2026-12-28). FFmpeg on Windows / Linux, NVEncC, QSVEncC,
VCEEncC, dovi_tool, hdr10plus_tool, qaac, mkvmerge (Windows, Linux x64) and the portable Python are always the newest
release when a package is built: nothing is pinned there.
- [x] **D1 Everything but the interface toolkit** — NuGet packages, VapourSynth R83 and its plugins, LAME 4.1, x265 4.4,
  Tesseract 5.5.6, zlib 1.4, the GitHub Actions still at v4. Checked and already the newest: the other libraries of
  `build/build-ffmpeg-macos.sh` (Homebrew's formulae), MKVToolNix 104.0, fdkaac / FDK AAC, libxml2, libiconv, Leptonica,
  libpng, Chromaprint. Left behind on purpose: **vapoursynth-vszip 25** renames `Deband` and `Bilateral` (`DebandF3K`,
  `BilateralRecursive`), which vsjetpack 3.0.0, the newest, still calls: f3kdb would stop working. Take it with the
  vsjetpack that knows the new names. **.NET stays on 10**, the long-term release (so WindowsServices 10.0.x, not 11).
- [x] **D2 Avalonia 12** — Avalonia 12.2.2 (docs.avaloniaui.net/docs/avalonia12-breaking-changes), `Tmds.DBus.Protocol` 0.94.2
  (Avalonia 12.2.2 asks for 0.94.1; not 0.95, another minor), both test projects on **xunit.v3 3.2.2**: `Avalonia.Headless.XUnit`
  12.2.2 accepts [3.2.2, 4.0.0), so xunit 4 waits for it. Every window and tab compared before / after in both languages:
  `WindowTourTests` opens them all (with `KNA_SCREENSHOTS`, pictures `tour-<language>-…`). Checked on a Linux desktop (Xvfb):
  paste of files and of a path, drag & drop in the file manager, GNOME Keyring (written, read, replaced, deleted; secret-tool
  reads the same entry) and a notification. Not checked: drag & drop and paste on Windows and macOS, a locked keyring's
  prompt (its signal handler was rewritten). Seen, there before: in Italian, with a job in the queue, the main window's
  default width cuts the Settings button at the right end of the top bar.
- [x] **D3 What D1 could not check** — PaddleOCR-Standalone v3.7.0 (its version now follows PaddleOCR's; one PP-OCRv6 model
  pair for the Latin alphabet, Chinese and Japanese, PP-OCRv5 per script for the rest), Tesseract 5.5.6 on Windows (Subtitle
  Edit's package), sacd-ripper already at its newest commit (c9af7d4). Docker image on Ubuntu 26.04: .NET 10, Intel's
  drivers, mkvtoolnix, Mesa and 7-Zip are in its archive (Intel's for amd64 only, as before), rigaya publishes one .deb for
  every Ubuntu (glibc 2.31 or later), fdkaac and sacd_extract build with its CMake 4. Found on the way: py7zr cannot open
  PaddleOCR's archives (BCJ2 filter), so the archive engine is now 7-Zip's own program (github.com/ip7z/7zip); PaddleOCR's
  results are read from its JSON files, not from the console, which drops letters outside the system's code page.
  Still to try on real hardware: the CUDA build of PaddleOCR.

Point 9 — a richer web page for the server (asked by the user, 2026-12-31: "a rich and functional web server"). Read as the page
of kna-server, not its engine (Kestrel stays); the later slices are KnA's proposal, the user may reorder or drop them:
- [x] **9.W1 Overview and phone** — `home.js`, `ServerOverview`, `MachineLoad`: the page opens on what is being encoded with its
  picture, the time to the end of the queue, what needs attention, the latest results with what they saved, room on the disks
  and, for administrators, the machine's load; the commands in a side bar, at the bottom on a phone, where the page was wider
  than the screen (buttons and sign-in form cut off). Web only: on a desktop the queue is in front of the person and the disks
  and load are the system's to show; the latest results come there with 9.W3. The load on Windows and macOS is read as their
  documentation says but not tried there.
- [ ] **9.W2 A safe first start** — the server listens on every interface and whoever opens the page first becomes the
  administrator: from another machine ask for a one-time code written in the server's log (this machine, `KNA_PASSWORD` and SSO
  as now); then three steps: folders, where files go, the compatibility test.
- [ ] **9.W3 History and figures** — finished jobs kept after "Clear finished" (each account its own): search, encode again,
  space saved, a chart by day or month. Desktop and web.
- [ ] **9.W4 A handier queue** — drag to reorder (also by touch), search and filter by state, albums and seasons grouped.
  Desktop and web.
- [ ] **9.W5 Tell me when it is done** — browser notifications (they need HTTPS) and a webhook for ntfy / Gotify / Discord /
  Telegram, for a finished queue or an error. Official docs of each to be checked first.
- [ ] **9.W6 Watch the result in the page** — play it (converted on the fly when the browser cannot) and compare it with the
  source on a slider.
- [ ] **9.W7 The server from the page** — its log live, who is signed in, graphics card load and temperature, backup and restore of
  settings and presets.

Point 10 — a main window easier to follow (asked by the user, 2027-01-01: the settings running down the right "are not intuitive";
of two drawings they chose the column in tabs). Desktop and web:
- [x] **10.H1 The column in tabs** — one group at a time: where, limits, music (quick mode); preset, video, quality, audio and
  subtitles, other (Pro; a tab the profile has nothing for is not shown). What KnA will do and the buttons stay in sight at the
  bottom; the hardware, the compatibility test and KnA's own check are behind "This computer" (web: "Hardware") in the top bar.
  At 1320x840 no tab scrolls with the default settings; before, the column was 1448 px (quick) and 1286 px (Pro) in 743.
- [x] **10.H2 What was changed, at a glance** — `SettingsOverview` (KnA.Core, desktop and web; the page asks
  `/api/settings/overview`): a gold dot on the changed tabs, a line naming what, and in Pro a sentence saying what will come out.
  Compared with the preset picked last, else the person's own defaults; "Save as default" and "Save as preset" start again from
  there. An encoder KnA replaced because it is not here, or a value without effect, is not a change. Quick mode: limits other than
  the destination's first one, and a music destination. A new `JobSettings` property needs a tab there (a test checks it).
- [x] **10.H3 Fewer menus to open** — the three profiles made for the machine are cards at the top of the preset tab (`Preset.Card`: one
  line, a film's time or "time not measured", with the test one click away). Codec, encoder, resolution, quality, subtitles and the
  quick mode's account are buttons (`Ui.Choice`, web `.picks`), in the side column only: the editor keeps its lists. Still lists: the
  other presets, profile, audio codec, editing codecs and music destinations (too many, or as many as one likes). Encoders that do not work here are named with the
  reason under the buttons. No tab scrolls at 1320x840, nor at the window's first size 1280x800 (a test checks the desktop).

Point 11 — music in Pro with the same control as video, besides the presets (asked by the user, 2027-01-01). The engine (point 7)
already had nearly everything, but behind the Music window. Desktop and web:
- [x] **11.M1 The music's own side column** — in Pro a Video / Music switch on top of the side column: preset (destinations, saved
  presets, adding music), format (codec, quality, CBR / VBR, sample rate, bit depth, channels), sound (loudness, ReplayGain, SACD /
  DSD, foobar2000's DSP), tags, folders; only what the format has (`MusicSettings.Effective`, `MusicFormats.RateLimits`). Sentence and
  gold dots (`SettingsOverview`, `/api/music/overview`). Albums added take the column's settings; "apply" touches only the jobs of
  that kind, and the column follows a selection of one kind. An album's own settings still open from its card (`MusicForm` /
  `renderMusicForm`, the same form). No tab scrolls at 1280x800 (a test checks the desktop). Column and defaults are two things, as for video.
- [ ] **11.M2 The encoders' finer options** — Opus: VBR / constrained VBR / CBR (FFmpeg's `-vbr on|constrained|off`), music or speech
  (`-application`), complexity (`-compression_level` 0-10); MP3: ABR (`-abr 1`) besides CBR and V0-V9; AAC: VBR 1-5 with fdkaac / libfdk_aac
  (qaac's `--tvbr` to be checked in its own docs) and which encoder makes it; WavPack's level; free loudness target and cover size.
  Options read on 2027-01-01 from ffmpeg.org/ffmpeg-codecs.html (libopus, libmp3lame, libfdk_aac) and `ffmpeg -h encoder=`; the
  effect of WavPack's `-compression_level` is still to be read there. Only what the encoder found on the machine takes is offered.
- [x] **11.M3 Say it before Start** — `MusicAdvice` (Core): lossy to lossy, the same at a bitrate above the source's, a lossless copy of a
  lossy source; said as soon as the files are read (`MusicTrack.Origin`; a Subsonic song's from what its server says), on the album's card
  (with how many tracks, when mixed) and in a note above the queue that names the albums; with albums selected the note tries the side
  column's settings on them before they are applied. Never a question. "Copy without encoding again" on the card when every track is
  lossy. The runner says the same sentences. The note is not in the side column: its tabs would scroll. Web also on the overview page
  (`/api/music/advice`). Bitrates: MP3 V0-V6 from wiki.hydrogenaudio.org (LAME), Vorbis as libvorbis writes its nominal one
  (read with ffprobe); MP3 V7-V9 have no figure there, so their bitrate is not compared. Under 15 % more is not called bigger.
- [ ] **11.M3b Mixed albums: lossy tracks copied, the others converted** — an option (an idea, not asked yet): in an album of FLAC and MP3
  going to MP3, the MP3s could be copied as they are instead of losing quality again.
- [ ] **11.M4 An editor for the album** — the music's equivalent of the video editor: which tracks, tags by hand, the cover, a name preview
  from the template, the FFmpeg command, listening to some seconds of the result next to the source.

Point 12 — cutting made smarter (asked by the user, 2027-01-02): say in words what to cut and a language model finds it; and cutting on
keyframes only, for those who use no AI model. After 3.3.0, not part of it. Desktop and web. Already there, to build on: several kept
parts on the timeline, joined or one job each (`JobEdit.Segments`, `TrimTimeline`, the trim in `editor.js`, `RunSegmentsAsync`); the
keyframe near a given time (`ChunkedEncoder.KeyframesNearAsync`); the AI assistant with its servers, local or cloud (`LlmClient`,
`AiSettings`, text and vision models), which today proposes settings, not cuts. The "Keyframes (Aegisub)" profile is
another thing: it lists scene changes, not the file's keyframes. 12.K1 and 12.K2 need no model and come first.
- [ ] **12.K1 Cut on keyframes: the engine** — both ways, decided by the user (2027-01-02): with the video copied, not encoded again,
  and with the video encoded, where the cuts can fall on the source's keyframes too instead of on the exact frame (the same rule moves the
  times; the encode itself already cuts anywhere). Today a copied video cut elsewhere loses its picture at the start: `TrimArgs` puts `-ss` after the input, FFmpeg drops the frames before
  the next keyframe and keeps the sound (tried 2027-01-02 with FFmpeg 6.1.1, keyframes every 10 s, `-c copy -ss 13 -t 15`: 7 seconds of
  sound without picture), while KnA only says "the first frames may look broken". So: start moved back to the keyframe at or before it, end
  on to the next one, so that nothing asked for is lost; sound, subtitles and chapters cut at the same points; several parts
  joined; the real times and the difference said before Start. Two ways to compare: `-ss` before the input, which with stream copy
  starts at the seek point before the time asked (ffmpeg.org/ffmpeg.html, `-ss`, `-copyinkf`), or, for MKV, mkvmerge's `--split parts:`, which
  cuts at keyframes only and joins with `+` (mkvtoolnix.download/doc/mkvmerge.html). To try: open GOPs, B-frames, MP4 edit lists,
  TS, Dolby Vision, sources with a keyframe every many seconds.
- [ ] **12.K2 Cut on keyframes: the timeline** — a "Keyframes only" switch in the trim tab and in the trim opened alone (✂): handles and
  typed times go to the keyframes, marks on the strip (only the part in view is read: a whole UHD remux is tens of GB),
  previous / next keyframe buttons, the exact cut next to the time asked. Next to it the choice "without encoding again" / "encode": copying
  always cuts on keyframes, encoding cuts on the exact frame unless the switch is on. Says which of the two it is and how far the cut moved.
- [ ] **12.A1 Cut by describing it: words and sound** — a text box in the trim tab: "drop the opening and the credits", "keep only the
  interview". The model gets what KnA already knows, with times: length, chapters, text subtitles (picture ones through the OCR), silences and
  black or still pictures (FFmpeg's `silencedetect`, `blackdetect`, `freezedetect`: ffmpeg.org/ffmpeg-filters.html), in pieces when it is
  too long for the model. It answers in JSON with parts to drop or keep and why; KnA checks every time, turns them into kept
  parts and moves each edge to the nearest silence or scene change. Shown on the timeline with the reason, to adjust; "not found" is
  said, never guessed. With the keyframes switch on, the parts follow 12.K1. No model set up: the box says so and the rest of the trim works.
- [ ] **12.A2 Cut by describing it: the picture** — for what is only seen ("the parts with the dog", "where the screen is shared"): frames with
  their times to the vision model, few over the whole film first, then closer around what was found; how many frames and about how long,
  said before starting; can be stopped. Needs 12.A1.
- [ ] **12.A3 Cut by describing it: speech without subtitles** — the sound written down with its times, then as 12.A1. Two ways, checked on
  2027-01-02: FFmpeg's `whisper` filter (SRT or JSON out; needs a build with `--enable-whisper` and a model file, `model` is mandatory:
  ffmpeg.org/ffmpeg-filters.html; no FFmpeg of KnA has it: BtbN's builds keep it switched off, `scripts.d/50-whisper.sh`, and
  `build/build-ffmpeg-macos.sh` does not enable it, so whisper.cpp's own program would have to be shipped; models from 75 MiB to 2.9 GiB, github.com/ggml-org/whisper.cpp), or the AI server's `/v1/audio/transcriptions` (Ollama
  documents it, WAV in, no SRT: docs.ollama.com/api/openai-compatibility; the other servers to be checked). Needs 12.A1.

Open, for the user to decide (point 12):
- A cut between two keyframes: keep a little more (proposed, nothing is lost) or go to the nearest one?
- The model: any server already set up in Settings → AI, local or cloud (proposed), or local only? With a cloud one the subtitles, frames or
  sound of the video leave the computer: say it every time, or once?
- The parts found: shown and confirmed before Start (proposed), or applied by themselves?
- 12.A3: the speech model downloaded with one click from Settings → Components (proposed), or inside the packages, which grow by its size?

## 1. Web server: separate user accounts

Done (see "Done" below): accounts, roles and permissions, security, migration from `KNA_PASSWORD`; each user's own
queue, presets and settings, advanced fields locked in the editor; reverse-proxy compatibility; proxy single sign-on.

## 2. Desktop app on a KnA server (client mode)

Done (see "Done" below): connection, discovery, keychain, version check, certificate pinning, the server's queue in the
main window, uploads and results back home (also after the laptop was off); editor, previews, OCR, AI assistant,
presets, wizard and the server's own files through the server; files of a shared NAS folder used in place; the outbox;
streaming mode for servers with little space (chosen by KnA, bandwidth measured, the PC kept awake); the Linux keyring
and notifications over D-Bus. What is left to check on real machines is in point 5 (Windows Credential Manager, macOS
Keychain, the Windows / macOS notifications, the keep-awake on each system, a locked Linux keyring's prompt).

A server without room even for the result (2.R1, 2026-12-25): the result goes back **as it is written**.
`QueueJob.ReturnPieces` (set by `POST /api/streams` with `pieces`): only the video is encoded, by `ResumableEncoder` or
`ChunkedEncoder`, and each finished piece goes to `ResultPieces` (`/api/jobs/{id}/pieces`), deleted when the client has
confirmed its SHA-256. With two waiting, or little disk, `StreamRelay.Hold` holds the reads of the source, so the encoder
waits. On the desktop `PieceReceiver` takes them next to the result and `QueueJob.Received` makes `JobRunner` do everything
but the encode, with the local source (a job of its own, `QueueService.FinishReceivedAsync`). `StreamRelay.StalledSince`
keeps FFmpeg from taking an absent client for the end of the file; `Returned` starts the job again. The browser can't make
the file: the web page says to use the desktop app. Checked against a real server on an 800 MB disk (`SmallServerTests`:
KnA closed halfway and opened again, a subtitle added on the server, every frame there, at most 12 MB used on the server).
Dolby Vision / HDR10+ on this path only by the planner, not on a real file (point 5). Still open: 2.R2b.

The original request, for reference:

When the user asks for it, the desktop app uses a KnA server as its engine instead of the local one: e.g. a powerful
PC (or homelab server) runs kna-server, and a laptop or an older PC runs the desktop app. Not a bare remote control:
the desktop app stays the same program with the same features, only the work (analysis, previews, encodes,
components, GPU) happens on the server.

- **Connection**: Settings → "Encode on a KnA server": address, account (the accounts of point 1), "remember";
  servers on the local network found by themselves (e.g. mDNS / a broadcast answer of kna-server), typed by hand
  otherwise. The password is kept in the system's keychain (Windows Credential Manager, macOS Keychain, libsecret),
  never in plain text. Switching back to "This computer" is always one click.
- **Same features as local**: queue, editor (tracks, trim, filters, parameter pages), previews and waveforms, OCR,
  presets, wizard, AI assistant — through the server's API (the same one the web UI uses), with live progress (SSE).
  The editor's options and the hardware shown are the server's (its GPU, its encoders, its components).
- **Autoencoder rule, no manual transfers**: a file of the laptop is uploaded by itself (chunked, resumable, already
  in the server) and the result comes back by itself into the output folder chosen on the laptop; files the server
  can already reach (the same NAS share) are used in place, without copying (KnA recognises them — path mapping
  found automatically, e.g. same size and checksum — never a path to type). Files of the server can be browsed and
  added too, like in the web UI.
- **The laptop can be switched off**: once sent (files uploaded), the jobs belong to the server; the results wait
  there in the account's outbox and, at the next connection, come back by themselves into the chosen output folders
  (resumable downloads, a notification when they are home), then are removed from the server. Outbox kept for a set
  time / up to a quota, said in Settings; the web UI shows it too.
- **Server with little space: streaming mode.** Only the server's engine (GPU, encoders) is used and it keeps
  nothing: the source is read from the client while it encodes and the encoded streams are sent back as they come
  out, written on the client. Notes for the design:
  - the source must be seekable (analysis, previews, two passes, chunked encoding, keyframe search, Dolby Vision /
    HDR10+ extraction): the client serves it with range requests (FFmpeg and the other readers open it as a URL) or
    through a small virtual file, not a one-way pipe;
  - the server sends back the elementary streams / an MKV written as it goes; what needs the whole file (MP4 index,
    mkvmerge, metadata injection, remux) runs on the client, which has the same tools in its package;
  - a dropped connection resumes from the last finished segment (the resumable / chunked encoding already there),
    never from scratch;
  - a middle way for long jobs: segments sent ahead and deleted on the server as soon as they are encoded and
    returned, so the server holds only a few at a time;
  - bandwidth: fine on wired gigabit even for UHD Blu-ray remuxes, Wi-Fi may be the bottleneck — KnA measures it and
    says the expected time.
- **KnA chooses by itself** (autoencoder rule), the user may override: full upload when the server has room for the
  source and the estimated output (so the laptop may then be switched off), streaming or segment-by-segment when it
  hasn't; streaming means the client must stay on and connected, and KnA says so before starting (and keeps the PC
  awake meanwhile).
- **Clear when it can't**: server unreachable, signed out, wrong version (API version check, with the update
  offered), a folder the account may not use, not enough space even for streaming — KnA says so plainly and offers to
  encode on this computer instead.
- **Security**: HTTPS when the server has it (reverse proxy of point 1), a self-signed certificate accepted once
  and pinned; HTTP only on the local network, with a warning.

## 3. Filter presets and before/after preview

Done (see "Done" below).

## 4. Quick use first, "Pro" for the rest

Done (see "Done" below): quick mode, the global "Pro" switch, the quality check.

Users often just want something fast ("compress this for WhatsApp, done"), but KnA must also have a Pro side that can
one day match StaxRip (which doesn't exist for Linux/macOS; there the reference is Hybrid).

- **Quick mode**: drop the file, pick the destination (WhatsApp, Telegram, Discord, YouTube, TV, archive…), optional
  maximum size, Start: KnA picks the GPU, a compatible codec and the size. The apps' size limits change: keep them
  verified and updatable, not hard-coded guesses.
- **Global "Pro" switch**: in quick mode the full editor, parameter pages and filter catalogue stay hidden.
- Optional (Pro): **quality check** (VMAF/SSIM on a few sample seconds) to compare presets and filters with a number.

## 5. Checks on real hardware and runners

Not verifiable in the development container; do them when a test release (workflow input `test_package`) or the
user's machines are available.

**For everybody (2026-12-25, slices 5.C)**: the same check answers "does KnA suit this device?" in plain words
(`CheckVerdict`: each `CheckResult` has a topic; "Technical" ones never change the answer) behind a button of the desktop
app and the web page. `HardwareCheckHost` runs it as a second KnA process (`--check-hardware --json`), so a driver that crashes
takes down the check only. Without the technical box ticked it is `--quick`. Speed: two lengths of the same clip encoded by the
queue, their difference leaves the start-up out; 4K is a quarter of the measured 1080p. Nothing is ever sent.

**How (2026-12-25)**: `--check-hardware` (`HardwareCheck`, in KnA and KnA-server) makes its own clips, encodes them with
every GPU encoder found (NVIDIA, Intel, AMD, VideoToolbox; the CPU when there is none), opens every output again and
writes one report without the user's names or paths. Test packages for Windows have `check-hardware.cmd`: double click,
or drop films on it. It covers, of the list below: "Automatic" picking rigaya's encoder, the GPU reader against the FFmpeg
pipe, `--vpp-*` presets one by one, trim + burned subtitles, the before/after frame, the mini benchmark, VMAF, KNLMeansCL
and placebo.Deband, HDR10 / HDR10+ / Dolby Vision 8.1 with a trim and a crop (every shot and frame has its own values, so a
shifted RPU is seen). Not covered: real films (drop them), TVs and players, telecine, the keep-awake, driver updates.
- [ ] **NVIDIA** (a recent desktop card): first report 2026-12-31, defects being fixed; a new one after them.
- [ ] **AMD** (VCEEncC, AMF, VA-API on Linux): a card or an integrated one, Windows and Linux; an integrated one on Windows reported
  2026-12-31 (5.G3 and, on 2027-01-01, 5.G3b confirmed there); Linux and dedicated cards not yet. Checked without
  the card: see 5.G1 and the Intel line.
- [ ] **Intel** (QSVEncC): the same Windows x64 package on a PC with Intel graphics; nobody with one yet. GitHub's runners have
  no Intel GPU. Checked without the card (2026-12-25): QSVEncC 8.41, NVEncC 9.44 and VCEEncC 9.25 accept every speed profile and
  filter preset KnA writes (71 commands each); encoding, quality and HDR on the card remain.
- **Windows on Arm**: the release workflow's `check-windows` job starts the package on GitHub's `windows-11-arm` (window,
  programs, the check on the CPU). Not covered: a Snapdragon's GPU, which KnA has no encoder for.

- The release workflow on the macOS (arm64 / Intel), Windows (x64 / ARM64) and Linux ARM runners: the VapourSynth
  component (portable Python + wheels, plugin check), signing inside KnA.app, package sizes.
- Point "autoencoder review" on real machines: GPU-first "Automatic" picking NVEncC/QSVEncC/VCEEncC, the hardware
  fingerprint after a driver update (Windows registry / Linux sysfs), telecine detection on real NTSC DVDs and anime
  (idet thresholds), the automatic crop on real films (scope, 4:3 pillarbox, films with variable bars), qaac's
  automatic install on Windows.
- rigaya's commands on real GPUs (NVIDIA / Intel / AMD): GPU filters, `--trim`, `--vpp-subburn`, `--vpy` with
  `--vsdir`, the speed/quality profiles, `--split-enc`, the mini benchmark; the GPU filter presets (`VppPresets`: each
  option and value accepted by NVEncC / QSVEncC / VCEEncC, the encoders that lack a filter) and their before/after
  frame (`--seek`, `--frames`, `--cqp 1` through the encoder). The parameters were checked against
  NVEncC_Options.en.md, QSVEncC_Options.en.md and VCEEncC_Options.en.md (2026-11-29): only VCEEncC's NNEDI differs
  (no bob fields); running them on the real encoders is what remains.
- Streaming mode and D-Bus on real machines: the keep-awake (Windows SetThreadExecutionState, macOS caffeinate,
  Linux logind's inhibitor lock — no system bus in the container), a locked GNOME Keyring / KWallet / KeePassXC prompt,
  rigaya's encoders fed by the FFmpeg pipe from a streamed source, streaming over Wi-Fi and through a reverse proxy
  with a small body limit (blocks shrinking by themselves).
- The result sent back in pieces (2.R1) with a real HEVC HDR10+ / Dolby Vision film: the metadata injected on the client.
- The quality check with VMAF: whether the packaged FFmpeg builds (BtbN gpl, Homebrew) have the libvmaf filter, and the
  JSON log read (`pooled_metrics.vmaf.mean`, per-frame `metrics.vmaf`) on a real run.
- KNLMeansCL (OpenCL) and placebo.Deband (Vulkan) in the portable VapourSynth with a GPU driver present: both work on a real
  Apple Silicon Mac (2027-01-02, 10 bit too); Windows and Linux left for placebo.Deband with 10 bit.
- HDR with real HDR10 / HDR10+ / Dolby Vision samples (through a catalogue chain, a trim, a crop, chunked encoding,
  hevc_nvenc and NVEncC): RPU / JSON extraction, the editor's frame ranges, `inject-rpu` / `inject` and the remux;
  NVEncC's `--dolby-vision-rpu <file>` together with `--trim` (KnA gives the uncut RPU to the encoder's own reader,
  because rigaya numbers the frames from the start of the source — verify); players / TVs recognising Dolby Vision in
  the output (configuration record written by mkvmerge).
- mkvmerge in the packages: Windows x64/ARM64 from MKVToolNix's portable zip (only the static mkvmerge.exe is kept:
  it could not be started in the development container — check the bundle log and run it on Windows / Windows on
  Arm), Linux x64 from the AppImage (installed and verified in the development container), Linux ARM64 from Ubuntu's
  package with its libraries (needs the runner's glibc: check on older distributions), macOS from Homebrew with
  dylibbundler (Qt frameworks); package sizes.

## 6. Theme: Golden Darkness (last of the queue)

Done (see "Done" below) as a theme of its own, colours only, as the user asked ("un tema a parte, anche senza sfondi").
Still possible later: background pictures, only ones the user provides or that may be redistributed.

The original request: a UI theme dedicated to Golden Darkness (Yami) from *To LOVE-Ru*: colours from the character (black, gold, deep red),
suitable backgrounds, desktop and web, next to the current light/dark themes. Mind the artwork's rights: use images
the user provides or that may be redistributed; nothing scraped.

## 7. A plain audio converter, but smart and robust

Asked by the user (2026-12-03): besides video, KnA converts music — as simply as "drop the album, pick the format,
Start" — and gets the hard cases right by itself, CUE sheets included (also the wrong ones). The same engine serves
Lidarr (point 8). Desktop and web, quick mode and Pro.

- **Input**: single files, folders, whole albums and discographies (recursive), any format FFmpeg reads (FLAC, WAV,
  AIFF, ALAC, APE, WavPack, TAK, DSD (DSF/DFF and SACD ISO, below), MP3, AAC/M4A, Opus, Vorbis, WMA…), audio tracks of
  video files, and **image + CUE** with the CUE handling below (wrong extension, stale paths, encodings, HTOA,
  multi-file sheets, embedded CUE, two sheets for one rip). Smart drop: a CUE dropped alone finds its audio; an image
  dropped alone finds its CUE.
- **Music with a CUE sheet** (asked by the user, 2026-12-03; **done**, see "Done" below — only Lidarr's metadata for the tags is left, with point 8): an album often comes as one file plus a CUE (Lidarr
  downloads them too) — `flac+cue`, `wav+cue`, `ape+cue`, `wv+cue`, anything+cue — and **the CUE often points to the
  wrong file**. KnA must understand it by itself and never ask the user to fix the sheet:
  - **Finding the real file** when `FILE "…"` does not exist: the same name with another extension (the CUE says
    `.wav`, the rip was compressed to `.flac` afterwards — the most common case), a different case, a stale or absolute
    path from the ripping PC (`C:\Users\…\Album.wav`), the CUE's own name with an audio extension, the only audio
    file in the folder; several candidates → the one whose **duration** covers the last `INDEX` of the sheet (and the
    track count matches). Several `FILE` entries (one file per track, "noncompliant" EAC sheets) are resolved the same
    way, one by one. KnA says what it matched ("the CUE names Album.wav: using Album.flac").
  - **Reading the sheet right**: its text encoding (UTF-8 with or without BOM, Windows-1252, Shift-JIS, GBK, CP1251…
    detected, not assumed: the titles must not come out garbled), `INDEX 00` pregaps and hidden track one audio
    (HTOA), `PREGAP` / `POSTGAP`, frames as 1/75 s, `REM` lines (genre, date, disc number, ReplayGain), `PERFORMER` /
    `TITLE` / `SONGWRITER` / `ISRC` per track, `CATALOG`, multi-disc sets (`CD1`/`CD2` folders or `DISCNUMBER`), a CUE
    embedded in the FLAC itself (the `CUESHEET` metadata block or a `CUESHEET` tag) when there is no separate file,
    and a second CUE of the same rip (e.g. one for the image, one for split files: pick the one that matches).
  - **What to do with it**: split the image into tracks, **sample-exact** (no lost or doubled samples at the cuts,
    gapless kept; pregaps where the sheet puts them), each track tagged from the CUE (and from Lidarr's metadata when it
    comes from there: album, artist, track and disc numbers, cover art). **Default: copy** — lossless sources keep their samples bit for bit:
    WAV / AIFF are cut as they are, FLAC is cut and written again as FLAC (a cut falls inside a FLAC frame, so the
    frames are rebuilt; the decoded samples are identical — checked with a sample hash per track), WavPack likewise
    where FFmpeg's encoder exists; formats FFmpeg cannot write (APE, TAK, OptimFROG) become FLAC, still lossless, and
    KnA says so. Lossy images (MP3 / AAC + CUE) cannot be cut sample-exact without re-encoding: copied at the nearest
    frame (≈ 20–26 ms) and said, or re-encoded if the preset / rule asks. A preset or rule may instead encode the
    tracks, or keep one file with chapters / an embedded CUE.
  - **When it really can't**: a sheet that matches no file (durations differ, track count impossible) or a damaged
    image — KnA says so plainly, leaves the files untouched and marks the job, instead of splitting at wrong places.
  - Tests with real-world broken sheets: wrong extension, absolute path, Windows-1252 and Shift-JIS titles, HTOA,
    multi-file EAC sheets, two CUEs for one rip, CUE embedded in FLAC.
- **Output**: FLAC (level), ALAC, WAV/AIFF, WavPack, Opus, AAC (qaac / fdkaac / FFmpeg, as for video: the best one
  present), MP3 (LAME, CBR/VBR), Vorbis; **copy** (split / retag / re-mux without re-encoding). Quick mode
  destinations for audio too (phone, car stereo / USB stick, archive, streaming-friendly), with the formats and limits
  each one needs. **Done** (see "Done" below).
- **Smart by itself** (autoencoder rule):
  - **Tags and cover art** carried over (Vorbis comments ⇄ ID3v2 ⇄ MP4 atoms ⇄ APE tags), multi-value fields, disc /
    track numbers with totals, embedded and folder art (`cover.jpg`, `folder.jpg`), resized where a device needs it.
  - **Gapless**: encoder delay and padding written so live albums and DJ mixes play without clicks (LAME / iTunSMPB /
    Opus pre-skip); split tracks keep the joins exact.
  - **Sample rate and bit depth**: kept when the target can hold them; lowered with proper resampling (SoX-quality)
    and **dither** when it can't (e.g. 24/96 → 16/44.1 for a car stereo); DSD converted to PCM at a sensible rate.
  - **Lossy → lossy** said plainly (quality is lost twice), and lossless → same lossless offered as "copy";
    a "transcode" that would make the file bigger for nothing is pointed out.
  - **ReplayGain / R128** computed per track and album when asked, or carried over; loudness normalisation optional.
    **Done** (see "Done" below).
  - **Channels**: multichannel → stereo downmix with the standard coefficients when the target is stereo.
  - **Names and folders** from a template (`{albumartist}/{year} - {album}/{disc}{track} - {title}`), safe on every
    file system (FAT32 / exFAT for car sticks: forbidden characters, path lengths).
  - **Verification**: lossless outputs checked against the source samples (hash), damaged inputs (bad FLAC frames,
    truncated files) found before converting and reported track by track.
- **Speed**: many tracks in parallel (one per core), resumable like the video queue; an album is one job with a
  progress bar per track.
- **SACD ISO images (DSD)** (asked by the user, 2026-12-03; **done**, see "Done" below — real discs still to try): FFmpeg reads DSF / DFF but not a SACD ISO, so KnA needs a
  reader for it (e.g. `sacd_extract` of the sacd-ripper project — licence, maintained fork and builds for every package
  to check; by CLAUDE.md it must be **inside every package**, nothing to install). By itself: list the ISO's areas
  (**stereo** and **multichannel**) and take the stereo one unless a rule or the user says otherwise; DST-compressed
  discs decoded; one track per SACD track with the disc's text (album, artist, titles) as tags; output **DSF / DFF**
  (DSD kept, "copy": **the default, decided by the user on 2026-12-06**) or, when a preset or rule asks, **PCM** (FLAC / WAV… at 88.2 or 176.4 kHz, 24-bit, with the low-pass and level DSD needs —
  values to take from the tools' documentation, not guessed); a damaged or non-SACD ISO said plainly. The same
  DSD → PCM path serves DSF / DFF files.
- **Subsonic libraries** (asked by the user, 2026-12-03; **redefined on 2026-12-08**: no integration specific to
  Navidrome — KnA must **read any library exposed through the Subsonic / OpenSubsonic API** (Navidrome, gonic,
  Airsonic-Advanced, Ampache, LMS…) and convert from it):
  - **Account**: URL, user, password in the keychain / server secrets; the API's token + salt auth, OpenSubsonic's API
    key extension where the server offers it (read `getOpenSubsonicExtensions`); test button that also says what the
    server supports. Names, parameters and extensions **to check against the Subsonic and OpenSubsonic docs** before
    relying on them.
  - **Browse and pick**: artists, albums, songs, search, **playlists** (wanted by the user) and starred items; select
    albums, tracks or a whole playlist and convert them with a preset or a quick destination (phone, USB stick for the
    car… with the folder template and device limits of quick mode). A playlist converted keeps its order and can come
    out as a folder with an `.m3u8` beside it.
  - **Source file**: the original file, never a server-side transcode (`download`, not `stream` — check that each
    server returns the original bytes and handle a JSON error sent with HTTP 200 instead of audio); the server's
    `path` / `suffix` / bit depth / sample rate used to plan the job before downloading.
  - **Where the result goes, chosen by the user per job (and per rule)**: **downloaded** (to the user's output folder,
    or the browser for the web UI), **written back into the source folder** next to the original (or replacing it, if
    asked), or **both**.
  - **Write access — to design**: the Subsonic API has no upload (confirm against the OpenSubsonic extensions list), so
    writing back needs a file-system path to the server's music folder that KnA can write: a local folder, an SMB / NFS
    share, or the KnA server mounted next to the music server (Docker volume). KnA maps the API's `path` to its own
    view (learnt from one match and checked by size / duration, as `ServerPaths` does in client mode), **tests write
    permission** (a temporary file created and removed) when the library is added and before each job, and says
    plainly what is missing ("read-only", "folder not reachable from here") while still offering the download. Writing
    is atomic (temporary name, then rename), never over a file the server is scanning or another job writes, and the
    server is then asked to rescan (`startScan` / `getScanStatus` where implemented, otherwise its own watcher).
    **Also a built-in SFTP / SMB client** (decided by the user, 2026-12-08) for servers KnA cannot mount: host, port,
    user, password or SSH key in the keychain / server secrets, the share or remote folder, the SSH host key pinned at
    the first connection (as the self-signed certificate in client mode); the same write test, atomic write (upload
    under a temporary name, then rename) and path mapping; reading the originals through it too when that is faster
    than the API. Libraries to choose after checking licence, maintenance and support on every platform of the
    packages (e.g. SSH.NET for SFTP, SMBLibrary for SMB2/3 — to check), nothing for the user to install.
  - **Automatic rules, smart and robust** (wanted by the user), like point 8: new albums found by polling the library
    (`getAlbumList2` by newest / a library scan's changes — the API has no webhook), conditions on format, bit depth /
    sample rate, genre, artist, tags, playlist membership, and actions (preset or destination, download / write back /
    both). Nothing active before the user confirms a rule; dry run first ("these 23 albums would be converted"); a log
    of what each rule did; idempotent (an album already converted is recognised and not done again, also after a
    restart); a file that changes or disappears during a job, a server offline or a revoked password handled and said.
- **Autotagger** (asked by the user, 2026-12-08): tags and cover art looked up and written by KnA itself,
  **automatic** (a job or rule does it with no question when the match is certain) or **manual** (the user sees the
  candidates side by side with the current tags, picks the release, edits fields, then writes).
  - **Providers**: MusicBrainz first (releases, recordings, disc / track numbers, MBIDs; Cover Art Archive for the
    pictures), identified by **acoustic fingerprint** (Chromaprint / AcoustID: `fpcalc` or FFmpeg's `chromaprint` muxer,
    then the AcoustID lookup) when the tags are missing or wrong, by existing tags / disc TOC / track count and
    durations otherwise; Last.fm (genres from tags, artist info), Discogs and others after. Their terms, API keys,
    rate limits (MusicBrainz: one request per second and a meaningful User-Agent) and licences **to check before
    building**; keys kept in the keychain / server secrets; nothing the user must sign up for to use MusicBrainz.
  - **Smart and safe**: a match scored on album length, track count and durations, fingerprints, artist / title
    similarity; automatic only above a high threshold, otherwise the job asks (manual review list) instead of guessing;
    multi-disc sets, compilations ("Various Artists"), featured artists, classical (work / composer) handled; the
    tags of every format written correctly (Vorbis comments, ID3v2.3/2.4, MP4 atoms, APE), multi-value fields, MBIDs
    kept for later; **undo**: the previous tags saved so a wrong match can be put back; dry run first for whole libraries.
  - **Where**: local files and folders, the outputs of a conversion (as a step of the job), and **Subsonic libraries**
    (below) — written in place only when KnA has write access to the library's folder (mounted folder or KnA's
    SFTP / SMB client, the same write test; otherwise said plainly), then the server asked to rescan. Automatic rules
    may tag new albums of a library. Desktop and web, quick mode (one button "Fix the tags") and Pro (the review list).
- **foobar2000 and its components — all of it** (asked by the user, 2026-12-03: many components are excellent, for
  SACD ISO decoding, dithering and resampling, tagging and more; **the ones he uses, 2026-12-06: DSP plugins,
  resamplers and some decoders such as the SACD one** — these come first, tagging and the rest after). KnA works with the user's foobar2000, never ships it
  (its licence and the components' ones to check; an optional integration like PaddleOCR, said plainly when missing):
  - **Decoding** through foobar2000's input components where they beat FFmpeg or FFmpeg lacks the format: SACD ISO /
    DSD (`foo_input_sacd`), TAK, OptimFROG, tracker / game formats (`foo_input_vgmstream`…), and whatever the user has
    installed — KnA lists the inputs it finds and uses them for those formats, its own decoders for the rest.
  - **DSP**: foobar2000's resamplers and dither (and other DSP components the user trusts) usable as a step of the
    conversion, chosen per preset, next to KnA's own (SoX-quality resampling, dither).
  - **Tagging**: foobar2000's tagging components (e.g. MusicBrainz / Discogs taggers) and its tag engine available to
    KnA's jobs — tags looked up and written the way the user already does in foobar2000; KnA keeps its own tag handling
    when foobar2000 is not there.
  - **From foobar2000 to KnA**: a KnA component for foobar2000 — "Send to KnA" on files, playlists, album + CUE, with
    a preset or a quick destination.
  - **Presets**: foobar2000's converter presets (format, encoder command line, DSP chain, naming pattern) imported as
    KnA presets.
  - **How, to check before designing**: what foobar2000 exposes to other programs (its command line, e.g.
    `/runcmd-files`, the converter, a companion component written with its SDK that decodes / runs DSP / tags on
    KnA's request); 64-bit foobar2000 v2 and which components exist for it; foobar2000 for Mac (fewer components);
    Linux only through Wine (said, not assumed). Where foobar2000 is not available, every feature still works with
    KnA's own engine.
  - **Design (slice 7.F0, study of 2026-12-19; no code)**. What was checked, and where:
    - *Licence* (foobar2000.org/license): "Only unmodified installers can be redistributed; redistribution of
      foobar2000 binaries in any other form is not permitted". So KnA **never ships foobar2000 nor its components**:
      it finds the user's own (Windows: `%ProgramFiles%\foobar2000`, portable folders the user points to, the
      registry's install path; macOS: `/Applications/foobar2000.app`) and says plainly when it is missing.
    - *Command line* (hydrogenaudio wiki, "foobar2000: Commandline Guide", switches since v1.1): `/add`, `/immediate`,
      `/play`…, `/show`, `/hide`, `/exit`, `/command:<menu command>`, `/context_command:<context command> <files>`;
      `/runcmd…` comes from the Run Commands component (foo_runcmd), `/tag:` from Masstagger. **Nothing documented
      starts the Converter with a preset and an output folder and waits for it**, and the core has no "decode to
      stdout". `/context_command:"Convert/<preset>"` opens the converter's own dialog / works with its last settings
      (not checked: to try on a real install) — not good enough for an autoencoder (no progress, no result, no error).
    - *SDK* (foobar2000.org/SDK): latest 2026-12-03, project files for Visual Studio 2022/2026 and Xcode 13–27 (C++).
      Its licence (`sdk-license.txt`, as found in component repositories; the 2026 copy itself not checked): BSD-style,
      redistribution of source and binaries allowed, components must stay within documented APIs. A KnA component is
      therefore possible and may be shipped **by KnA** (it is ours, not foobar2000's).
    - *64-bit*: foobar2000 v2 has x64 builds that load only x64 components; many old components are 32-bit only (the
      SACD decoder `foo_input_sacd` has x64 builds; per component to check when used). *Mac*: foobar2000 for Mac runs
      components built with the Xcode SDK, far fewer exist. *Linux*: only through Wine (not assumed to work).
    - **Plan**: a small companion component **`foo_kna`** (C++, foobar2000 SDK; x64 and x86 builds, macOS later) that
      KnA installs into the user's foobar2000 profile on request and talks to over a local pipe: (1) *decode* any file
      foobar2000 can play, through the user's input components, to PCM (with ReplayGain / DSP chain optional) streamed
      to KnA, which encodes it as usual — so TAK, OptimFROG, SACD ISO through `foo_input_sacd`, tracker / game formats
      become sources; (2) *DSP*: run a named DSP preset of the user's (resamplers like SoX / PPHS, dithering) on the
      way; (3) *tags*: read / write through foobar2000's tag engine (optional; KnA's TagLibSharp stays the default);
      (4) "Send to KnA" context menu: files, playlists, album + CUE, with a preset or quick destination. KnA's own
      engine remains the default; foobar2000 is used only when the user turns it on or when a file is something only
      foobar2000 can read (said in the job log). Packages: the component's `.fb2k-component` ships inside KnA's
      packages (Windows; macOS when built), foobar2000 itself never does.
- **Checks to do when implementing**: FFmpeg's support for each codec in the packaged builds (WavPack/ALAC encoders,
  APE/TAK/DSD decoders), qaac / fdkaac for AAC, a CUE parser tested on a corpus of real broken sheets, gapless and
  sample-exact cuts verified by decoding and comparing samples. The SACD reader in every package (Windows x64 / ARM64,
  macOS, Linux x64 / ARM64), tested on real ISOs (stereo-only, multichannel, DST); the Subsonic API against
  Navidrome (the user's server), gonic and another server; foobar2000 on a real Windows install.
- **Open questions for the user**: none for now. (Decided: write access to a Subsonic library through a mounted
  folder or KnA's own SFTP / SMB client (2026-12-08); foobar2000 integration means
  all of it, starting with DSP plugins, resamplers and decoders such as the SACD one; no Navidrome-specific
  integration, any Subsonic / OpenSubsonic library read and converted, with playlists and smart automatic rules, the
  result downloaded, written back into the source folder or both, chosen by the user (2026-12-08); SACD ISO keeps DSD
  by default.)

## 8. Integration with Radarr, Sonarr and Lidarr

Requested by the user (2026-12-03). The *arr apps download and import films (Radarr), series (Sonarr) and music
(Lidarr); KnA should encode what they import by itself, with no step for the user (autoencoder rule), and the *arr app
should then know the new file.

- **Trigger**: the *arr's own webhook (Settings → Connect → Webhook, event *On Import*, which the payload calls
  `Download`; `IsUpgrade` says when a better release replaced an older one). Checked in their sources
  (`src/NzbDrone.Core/Notifications/Webhook/`, 2026-12-03): Radarr sends `movie`, `movieFile.path` / `relativePath`,
  `deletedFiles`; Sonarr `series`, `episodes`, `episodeFile.path`; Lidarr `artist`, `album`, `trackFiles[].path`. KnA
  gets an endpoint for it (e.g. `/api/hooks/radarr`, a per-hook secret in the URL or a header, as the *arr webhook
  sends only fixed headers/basic auth), runs the **automation rules** below on the file, maps the *arr's path to KnA's (different container mounts: path mapping, as in client mode) and answers the
  *arr's **Test** event.
- **Automation rules, decided by the user and proposed by the integration.** Not one fixed preset per app: an ordered
  list of rules per *arr instance, the first that matches decides, and "do nothing" when none does (nothing is encoded
  until the user has confirmed at least one rule).
  - **Conditions** (all of a rule must hold) on what the *arr sends — checked in the payload classes of the three
    sources (2026-12-03): new import or upgrade (`IsUpgrade`); the item's **tags** (the simplest way to steer single
    films / series / artists from the *arr itself), **genres**, year, original language / country; Sonarr's series
    type (standard / daily / **anime**); the file's **quality** name (e.g. `Bluray-2160p`, `WEBDL-1080p`, `FLAC`),
    release group, size, **custom formats** and their score; its media info: resolution, video codec,
    **dynamic range** (SDR / HDR and its type: HDR10, HDR10+, Dolby Vision), audio codec / channels / languages,
    subtitle languages; Lidarr: album type, genres, artist tags. KnA also analyses the file itself, so the same
    conditions can use its own probe (bitrate, interlacing, Dolby Vision profile…) where the *arr's is missing or rough.
  - **Actions**: a preset or a quick-mode destination; "leave it as it is"; what to do with the file — **replace it
    (the default, decided by the user on 2026-12-03)**, keep both, or write elsewhere; optionally a job priority and a
    notification.
  - **Proposed by the integration**: when an instance is added, KnA reads what it has (tags, quality profiles, root
    folders, through its API) and its library's files, and proposes rules with what they would do, e.g. "anime series
    → anime preset", "H.264 1080p over 8 GB → HEVC 10-bit (about −55 % on 112 films)", "Dolby Vision / HDR remuxes →
    leave as they are", "tag `kna-skip` → never". The user accepts, edits or drops each one; nothing is active before.
  - **Before turning a rule on**: a dry run on the library ("these 37 films would be encoded, about 410 GB saved") and
    on the last imports; later, a log of what each rule did. Optionally the rules can be applied once to the existing
    library, in the background, with the same rules.
  - Same rule editor on desktop and web, also for the quick-mode users (rules with destinations instead of presets).
- **After the encode**: the file the *arr manages is **replaced** by default (same name, or the new extension; a rule
  may keep both or write elsewhere), and the *arr is made to see it: its API command to rescan the item (Radarr
  `RescanMovie`, Sonarr `RescanSeries`, Lidarr a refresh/rescan of the artist — **to check against their API docs**
  before relying on the names), with the *arr's URL and API key stored in KnA's settings (never in logs). A file still
  being seeded by the download client must not be touched (the *arr imports by hardlink/copy: KnA works on the
  imported copy only).
- **Configuration in KnA** (desktop and web, Settings): one entry per *arr instance (URL, API key, test button), its
  rules (above), and the webhook URL to paste in the *arr with a
  "copy" button; optionally KnA adds the webhook to the *arr by itself through its API (Settings → Connect).
- **Lidarr is music** (decided by the user, 2026-12-03): by default an image + CUE is **split into tracks and
  copied** — the audio is not re-encoded, every sample stays as it was (see the CUE item below for what "copy" means
  for each format); an encode (FLAC → Opus / AAC / MP3…) happens only where a rule asks for it. Both use point 7's
  audio engine (KnA has no audio-only path today).
- **Music with a CUE sheet**: Lidarr's image + CUE releases go through point 7's CUE handling (wrong references
  found by themselves, sample-exact split); by default split into tracks and copied, then Lidarr rescans the album.
  What Lidarr itself does with image + CUE releases (import, reject, partial) must be checked in its sources before
  deciding the flow.
- **Safety**: the endpoint is reachable only with its secret; only files inside KnA's media roots are touched; an
  upgrade (`IsUpgrade`) that replaces a file KnA is encoding cancels or requeues that job.
- **Decided by the user (2026-12-24)**: KnA may add the webhook to the *arr itself, with one click (the address to copy
  stays too); the proposed rules are the cautious ones: `kna-skip` never touched, HDR / Dolby Vision left as they are,
  large H.264 to HEVC, anime with its own preset, image + CUE split into tracks; none is on until the user turns it on.
  (Before: the default for the file is to replace it; Lidarr splits image + CUE into tracks and copies them, encodes only
  through rules.)

## Packaging: macOS follow-ups (found 2026-12-08)

- [x] **libplacebo on macOS** (2026-12-25): `build/build-ffmpeg-macos.sh` links MoltenVK 1.4.2 (Khronos' static library, as
  `libvulkan.a`: FFmpeg 9.1's configure finds nothing else with `--enable-vulkan-static`), shaderc and libplacebo. MoltenVK
  has no Vulkan Video, so the `*_vulkan` encoders and hwaccels are off, and `VK_EXT_host_image_copy` too (it crashed on Apple Silicon).
  `build/check-libplacebo.sh` runs the filters in the release workflow and compares the pictures. The app needs nothing of
  its own: the hardware test runs the filter and says when it does not work.
  Run on GitHub's Macs (test run 51777744258: Apple Silicon with macOS 26, Intel with macOS 15; virtual GPUs, Intel's without
  Metal argument buffers): EWA Lanczos, Anime4K A, FSRCNNX, HDR to SDR and Dolby Vision profile 5 give the pictures Linux
  gives. The packages' complete FFmpeg passes the check on macOS 26 too (runs 51805010099 Apple Silicon, 51805012430 Intel).
  Speed and a whole film on a real Mac are not checked.
- **Both Mac packages, Intel and Apple Silicon** (2026-12-22): the release workflow makes `KnA-macOS-Intel.zip` and
  `KnA-macOS-AppleSilicon.zip`, and stops when a tool is missing or built for the other processor. CI builds both on
  `macos-26-intel` (GitHub's Apple Silicon runners were not assigned for hours) and starts the Intel one;
  started by hand (Actions → CI → Run workflow) it starts the Apple Silicon one too (done in run 51067393894).
  Complete packages, without Homebrew: test runs 51093739766 (Intel) and 51093778327 (Apple Silicon).
- **macOS 26 runners** (2026-12-25): every workflow moved from `macos-15` / `macos-15-intel` to `macos-26` / `macos-26-intel`;
  GitHub retires the macOS 15 ones on 2027-11-29 (deprecated from 2027-08-02, actions/runner-images#15456).
  `build/check-macos-target.sh` stops a package when a program, library or Python wheel in it needs a newer macOS than
  Info.plist promises. Complete packages with libplacebo, no release: test runs 51780676608 (Intel)
  and 51780688539 (Apple Silicon); both start on macOS 15 and 26, with their tools and VapourSynth plugins. FFmpeg's
  libplacebo filter without an explicit Vulkan device crashed on GitHub's Apple Silicon (15 and 26 alike). KnA passes the
  device except when VideoToolbox filters hold the only one, so host image copies are now off in libplacebo too; the check
  runs that case as well. Packages with this fix: test runs 51805010099 (Apple Silicon) and 51805012430 (Intel).
- **Minimum macOS 15** (decided by the user, 2026-12-25; it was 14): ten VapourSynth plugins (BestSource, L-SMASH, MVTools,
  mvutensils, BM3D, znedi3, KNLMeansCL, subtext, vs-placebo, vszip) are built for macOS 15+ only. Info.plist, FFmpeg and
  Tesseract (`MACOSX_DEPLOYMENT_TARGET`), the README and `build/check-macos-target.sh` all say 15, with no exceptions.
  Test packages: runs 51855267736 (Intel) and 51855281018 (Apple Silicon).
- **`ffmpeg-macos` checked on GitHub's runners** (2026-12-08, test runs 48157555812 Apple Silicon and 48161081955
  Intel): both build FFmpeg 9.1 statically, pass the otool check and package `KnA.app`. Fixed on the way: libvorbis'
  `-force_cpusubtype_ALL` (Xcode 16 ld), a second Xiph mirror, Homebrew's liblzma/libX11 picked up on Intel
  (`/usr/local`), the fdkaac bundling loop failing on packages without the server. Apple Silicon runners are often
  short (jobs cancelled "not acquired by Runner"): re-run the failed jobs.

## Done (details in CHANGELOG)

- Music presets, slice 7.M1 (point 7): `MusicPreset` / `MusicPresets` in Core (id kept when saved again under its name),
  shown as `MusicDestination`s with `Own` (they also set the automatic tags and foobar2000's DSP; output folder, overwrite
  and parallel tracks stay). Desktop: `AppSettings.MusicPresets`; server: `UserSettings.MusicPresets` per user, the
  administrators' shared, `/api/music/presets` (GET, POST, DELETE) and `/api/quick`. A preset an automatic rule uses is
  not deleted; a rule whose destination is gone fails and says so. In client mode the app's own presets go with the jobs, the
  rules list the server's. Checked in a real browser with an administrator and a user.
- foobar2000, slice 7.F6 (point 7): foo_kna 1.3's submenu "Send to KnA for" (`contextmenu_group_popup_factory`, items from
  `kna-menu.txt`, written by `Foobar2000.UpdateMenu` at install and at KnA's start; read when foobar2000 starts) and
  `--music=<destination>` / `--tracks=1,3` (docs/foo_kna-protocol.md) → `LaunchArgs`, `MainViewModel.AddLaunchedAsync`,
  `MusicLibrary.KeepPicked` (also through `/api/music`, `picked`). An album waiting with other settings is a new job. Fixed
  on the way: audio files of the command line were ignored (only videos were queued), a CUE sheet alone reached a server
  without its image. Checked with foobar2000 2.26.4 in CI (a destination of the submenu on a CUE album: `--music=car …
  --tracks=1,2,3`) and end to end against a real KnA server. KnA has no music presets of the user's own, so the menu
  lists the destinations only. SACD images are converted whole whatever was selected. Not tried by hand on a Mac's menu.
- Subsonic, slice 7.S6 (point 7): the desktop app in client mode uses the libraries of the server's account.
  `SubsonicConvertRequest.ForClient` → `MusicSubsonicSource.ClientFolder` (a `kna-music-…` folder of the uploads, whatever
  the job's settings), so the outbox keeps, expires and deletes the result like an uploaded album's; the answer's `home`
  lists the jobs the app brings back (written back only: none). `GET /api/subsonic` says `clientMode` (an older server is
  refused before converting). App: `SubsonicSources.cs` (this computer's or the server's libraries and rules behind the
  same windows). Checked end to end against a real KnA server with a made-up Subsonic library (`ClientModeTests`,
  `KNA_TEST_SERVER`). Follow-up: adding a library to the server's account is still done on its web page.
- foobar2000, slice 7.F4b (point 7): foo_kna for foobar2000 for Mac (`foo_kna/platform.h`: the system's part;
  `foo_kna/build-mac.sh`: a universal `foo_kna.component`, compiled from the files the SDK's Xcode projects list, ad-hoc
  signed). KnA finds its components in `~/Library/foobar2000-v2/user-components`, installs / updates the bundle there
  (the package has it under `mac/`), starts foobar2000 in the background with `open -g -j`; the macOS packages carry it.
  **Checked in CI against the real foobar2000 2.26.4 for Mac on Apple Silicon and Intel** (`foo_kna/smoke_mac.py`):
  loaded, 44100 frames identical, playback chain, tags. **Not tried**: "Send to KnA" from its menu, installing by
  dragging the `.fb2k-component` into foobar2000 (KnA installs it itself; the package's layout for that is assumed),
  KnA.app itself starting foobar2000, a DSP preset with content.
- foobar2000, slice 7.F4a (point 7): foo_kna 1.2: `tags` / `settags` through `input_info_writer`; `FoobarTags` in "Fix
  the tags" (window, web, jobs): TAK / TTA / OptimFROG always, every format with `AppSettings.Foobar2000Tags`
  (Settings → foobar2000, desktop and web); on a copy, read back, undo through foobar2000 as well; without foobar2000
  KnA writes what it can and says so. An older installed foo_kna is updated when KnA starts foobar2000, or with
  "Update foo_kna". CI with the real foobar2000 2.26.4: fields set, read back (accents, quotes, two artists), removed,
  the others untouched. **Not tried**: real TAK / TTA / OptimFROG files (their components are not in CI); covers are
  not embedded in those formats (`cover.jpg` is still added).
- foobar2000, slice 7.F3b (point 7): foo_kna 1.1: hello lists the user's DSP presets (`dsp_config_manager_v2`,
  read on the main thread via `fb2k::inMainThread`, 10 s at most); decode takes `"dsp"` ("playback" = the core
  chain, else a preset name; unknown = error) and runs it through `dsp_manager`, flushed at the end; the header
  carries `dsp` and the DSP's output format. KnA: `MusicSettings.Foobar2000Dsp` (music panel on desktop and web,
  kept by quick destinations, presets offered when foo_kna answers; `GET /api/foobar2000/dsp` for any user): every
  track is then decoded by foobar2000, written as float WAV (dithered later by the planner), never read by FFmpeg
  instead; without foobar2000 every track fails saying why. CI with the real foobar2000 2.26.4: playback chain
  (empty) → 44100 frames, unknown preset refused, hello `dspPresets: []`. **Not tried**: a non-empty chain or a
  real preset (no way to create one headless in CI).
- foobar2000, slice 7.F3a (point 7): foo_kna's `contextmenu_item_simple` "Send to KnA" (root of the context menu)
  starts the program written in `kna.txt` next to the DLL (KnA's desktop exe, written by "Install foo_kna" from the
  desktop app) with the selected `file://` paths (deduplicated, batched under the command line's limit; archives and
  streams are said in a popup, not sent). KnA's single-instance forwarding queues them (audio files become music
  jobs). CI: `/context_command:Send to KnA` on a WAV with `kna.txt` = notepad started `notepad.exe "…\sine.wav"`.
  Installed from the web page there is no desktop program to start: the page says to install it from the desktop app.
- foobar2000, slice 7.F2b (point 7): `foo_kna/main.cpp` (+ vcxproj, Directory.Build.targets): an initquit service
  listening on the per-user pipe, one thread per connection; decode = `input_entry::g_open_for_decoding` + `get_info` +
  `initialize(input_flag_simpledecode)` + `run`, float32 blocks, meta / codec / encoding / bitspersample in the header;
  the abort callback is created in `on_init` (its constructor asks the core for `abort_notify_manager`: as a global it
  made the DLL fail to load, error 1114). `.github/workflows/foo_kna.yml` downloads the SDK from foobar2000.org/SDK
  (SDK-2026-12-03), builds x86, x64, ARM64EC with the static runtime, packages `foo_kna.fb2k-component` (x86 at the
  root, `x64/`, `ARM64EC/`, as stuerp/foo_sid's Build-FB2KComponent.ps1 does), and a **smoke job installs the real
  foobar2000 2.26.4 x64, adds the component and decodes a WAV through the pipe: 44100 frames, 0 differing** (run of
  2026-12-19). release.yml calls it and every Windows package carries `tools/foo_kna/` (missing = error).
  Settings → foobar2000 → "Install foo_kna" copies the DLL for the install's build into the profile's
  `user-components[-x64]/foo_kna/` while foobar2000 is closed. **Not tried**: the x86 and ARM64EC builds in a real
  foobar2000, the profile folder for a native ARM64 foobar2000 (assumed `user-components-arm64`, unverified),
  KnA itself (rather than the PowerShell client) against the real component.
- foobar2000, slice 7.F2a (point 7): protocol v1 in docs/foo_kna-protocol.md (per-user named pipe, one JSON line per
  message, float32 blocks with a length prefix, a trailer so a failure midway is never a short file).
  `Music/Foobar2000Companion.cs` (+ `WavWriter`: extensible WAV, 16 / 24-bit integer or float32, RF64 past 4 GB).
  `MusicRunner.DecodeWithFoobar2000Async`: files ffprobe could not read are decoded before the CUE check, probed,
  their tags taken from foobar2000 (`OwnTags`), lossy sources keep a lossy codec name so the warnings stay right. Not
  reachable: KnA starts foobar2000 `/hide` (Windows, foo_kna installed) and waits 20 s; otherwise `.ofr` / `.ofs`
  tracks say what would read them. Settings → foobar2000 shows whether foo_kna answers. Tests with a fake component
  (lossless 24-bit round trip with tags, failure midway, nothing installed). Game / tracker extensions are not imported
  yet (to add with 7.F3, when the component exists).
- foobar2000, slice 7.F1 (point 7): `Tools/Foobar2000.cs` finds the user's copy: `AppSettings.Foobar2000Path` (folder,
  foobar2000.exe or the .app), else `$KNA_FOOBAR2000`, the Uninstall keys whose DisplayName starts with "foobar2000"
  (InstallLocation, else DisplayIcon / UninstallString's folder; HKLM and HKCU, both views), Program Files (x86); macOS
  `/Applications` and `~/Applications`; Linux Wine's default prefix (said, not assumed to work). Version from the
  VS_FIXEDFILEINFO and the build from the PE header (read directly, every platform), Info.plist on macOS. Checked on
  foobar2000.org/changelog (2026-12-19): portable = "profile" subfolder (1.6); non-portable profile
  `%appdata%\foobar2000-v2` (2.0), x64 needs x64 components (2.0). `user-components-x64` comes from users' listings
  on hydrogenaudio (not an official page), so any `user-components*` folder is read when the expected one is missing;
  the `portable_mode_enabled` marker is accepted too (not checked). The macOS profile is **not** guessed (undocumented).
  Known input components mapped to the formats they add. Desktop Settings → foobar2000, web tab + `foobar2000.js`,
  `GET/PUT /api/foobar2000` (admin). **Not tried on a real Windows install.**
- foobar2000 study, slice 7.F0 (point 7, no code): licence, command line and SDK checked on the official pages; the
  design (a `foo_kna` companion component, KnA's own engine as the fallback) is in point 7 and split into 7.F1–7.F4.
- Autotagger, slice 7.A3 (point 7): `MusicSettings.AutoTag` ("Fix the tags from MusicBrainz when the match is sure",
  music panel on desktop and web; kept by quick destinations like the output folder): after the conversion, before a
  Subsonic write-back, the album's outputs are looked up (tags, then AcoustID with the job owner's link when set up);
  only a **certain** match is written (with the cover where there is none, undo in the owner's list), otherwise the
  job ends with a warning and the log names the best candidate. MusicBrainz offline never fails the job.
  `SubsonicRule.AutoTag` turns it on for a rule's jobs, so new albums of a library are converted and tagged (and
  written back tagged). `QueueService.Fingerprints` (server: the owner's AcoustID key; desktop: the keychain's).
  **Not done**: tagging a Subsonic library in place without converting (write access + rescan: a later slice if
  wanted); a whole-library dry run (the review window works one album at a time).
- Autotagger, slice 7.A2b (point 7): `fpcalc` 1.6.2 (Chromaprint, MIT; acoustid.org/chromaprint) bundled in every
  package (`tools/fpcalc`, Windows on Arm with the x64 build; `$KNA_FPCALC`), else FFmpeg's `chromaprint` muxer
  (base64, algorithm 1 as fpcalc; the packaged FFmpeg may lack it). `AcoustIdClient` (POST form, 3 requests/s gate,
  429 / code 14 waited out, code 21 "user key needed" said plainly; `meta=recordings+releasegroups+compress`), link
  flow (`user/request_link` → code + URL → `user/link_status` polled every 4 s until approved / expired). Fingerprints
  are used when the tag search finds nothing sure or there are no tags: up to 3 tracks fingerprinted, recordings with
  score ≥ 0.8, their releases (MusicBrainz browse `release?recording=`) voted, the best read and scored ("found by
  its sound"). Application key: `AppSettings.AcoustIdClientKey` (admins / desktop), else `$ACOUSTID_CLIENT_KEY`, else
  the release's (`-p:AcoustIdClientKey` from the `ACOUSTID_CLIENT_KEY` secret of release.yml, as AssemblyMetadata).
  User key: desktop keychain `acoustid-user`; server per account (`UserSettings` / `AppSettings.AcoustIdUserKey`,
  never sent to the browser). UI in the "Fix the tags" window (desktop and web). **Decided by the user** (2026-12-19):
  each person (desktop) or each server's admin registers their own free key at acoustid.org/new-application and puts
  it in the window; releases ship no key (the secret stays optional). The window says where to get it, and tells
  non-admins to ask an admin. Not tried against the real AcoustID.
- Autotagger, slice 7.A2a (point 7): Cover Art Archive checked (musicbrainz.org/doc/Cover_Art_Archive/API,
  2026-12-19): `/release/{mbid}/front-1200` (307 to archive.org, 404 when none), `/front` the original, no key.
  `MbRelease.HasFront` from the lookup's `cover-art-archive.front`; `CoverArtClient`. On "Write the tags" (option on by
  default, shown when the release has a front image): `cover.jpg` (or `.png`) in the album folder (above the disc
  folders) when no cover / folder / front image is there, and the front picture embedded in each file that has none
  (FLAC through its picture blocks) — never replaced. Undo removes the added pictures and deletes the cover file.
  `KNA_COVERART_URL` for a mirror. A cover that cannot be fetched is said and the tags are written anyway.
- Autotagger, slice 7.A1b (point 7): "Fix the tags…" in the music panel (web dialog `#dlg-tagger`, `tagger.js`;
  desktop `TaggerWindow`): an album folder (and its disc folders) looked up, the candidates with score, ✓ when certain,
  date / country / formats / label and what did not fit, a link to the release; the chosen one side by side with the
  files' titles and lengths, album / album artist / date / each title editable; written with undo kept per account
  (users: their own folder; administrators: the shared one), the list of writes to undo below. Server:
  `POST /api/tagger/lookup` (folder readable), `POST /api/tagger/write` (folder writable; the release read again by
  id), `GET /api/tagger/undo`, `POST /api/tagger/undo/{id}` (the files still writable for the account);
  `KNA_MUSICBRAINZ_URL` for a mirror of one's own. The quick mode uses the same button (the music panel is in both).
  Desktop in client mode: says to use the server's web page. **Not done**: several albums at once (7.A3), covers (7.A2).
- Autotagger, slice 7.A1a (point 7): checked first (2026-12-19): MusicBrainz's web service (musicbrainz.org/doc/
  MusicBrainz_API and …/Rate_Limiting): a meaningful User-Agent with contact ("KnA/<version> ( github URL )"), one
  request per second on average per address (503 for everything above), free for non-commercial use, no key;
  **TagLibSharp 2.3.0** (LGPL-2.1-only, netstandard2.0, no dependencies; GPL-3.0-compatible, its own DLL) for the tags.
  `MusicBrainzClient` (one gate a second apart for the whole process, 503 waited out three times, release search
  `release:"…" AND artist:"…"` with Lucene escaping, lookup `inc=recordings+artist-credits+release-groups+labels`).
  `AutoTagger`: reads an album (TagLibSharp; order by disc/track when unique, else natural path order; album/artist
  from the tags most files agree on, else the folder name "Artist - Album (year)"), reads the 5 best search results
  (right track count first), scores 0–1 (lengths 45 %, titles 25 %, album 15 %, artist 15 %, halved when the track
  count differs; Various Artists compared per track), "certain" = same count, every length within 5 s, score ≥ 0.9.
  `TagFields`: one name per tag (Vorbis style) mapped to Vorbis comments, ID3v2 (frames / TXXX / UFID, TDRC on v2.4,
  TYER on v2.3), MP4 atoms and `----:com.apple.iTunes` boxes, APEv2, as Picard writes them; written on a `.kna-tag-`
  copy, read back (length checked), then swapped in. `TagUndoStore` (`tag-undo/`, newest 100) keeps what each file
  had; undo writes it back (absent tags removed). Tested on FLAC, MP3, AAC/M4A, Opus and WavPack made by FFmpeg (the
  FLAC's decoded samples unchanged). **Not tested against the real musicbrainz.org** (the container cannot reach it).
- Subsonic, slice 7.S5 (point 7): `SubsonicRule` (library, conditions: file types, min bit depth / sample rate from
  OpenSubsonic's `bitDepth` / `samplingRate` — a server without them never matches a minimum —, genre and artist
  "contains", albums with a song in a playlist; action: quick music destination or the music settings, delivery,
  interval 15 min–7 days; off until turned on). Polling `getAlbumList2?type=newest` (300 newest per run, 25 albums
  queued at most per run), each candidate read with `getAlbum`. State in `subsonic-rules.json` (`SubsonicRuleStore`,
  atomic): albums queued (never twice, also after a restart), the baseline taken at the first run (albums already there
  are left alone unless "also the albums already in the library"), albums read and not matching (not read again until
  the conditions change; not kept for playlist rules), last run / message / failure, a log of 200 lines.
  `SubsonicRuleService` (loop every minute) runs on the server (shared rules in `AppSettings.SubsonicRules`, each user's
  own in `UserSettings.SubsonicRules`, queued as that user, users' libraries only from allowed servers) and in the
  desktop app (keychain; in client mode the server's own, 7.S6). Endpoints `GET/PUT /api/subsonic/rules`, `POST …/rules/dryrun`,
  `POST …/rules/{id}/run`. A user promoted to administrator brings their rules along with their libraries. UI on web
  (Settings → Subsonic libraries / the account dialog) and desktop (`SubsonicRulesPanel`): list with state and log,
  "Run now", form with "Try it". **Not done**: rules in desktop client mode (the server's own rules work), a condition
  on the date added (the window of the 300 newest is what "new" means).
- Subsonic, slice 7.S4 (point 7): libraries checked first (nuget.org, 2026-12-19): **SSH.NET 2026.0.1** (MIT, net8.0+,
  pure .NET) for SFTP and **SMBLibrary 1.5.8.1** (LGPL-3.0-or-later, netstandard2.0, pure .NET; SMB 1/2/2.1/3.0; KnA is
  GPL-3.0 and links it as its own DLL) for SMB: both are NuGet assemblies, so every package carries them, nothing to
  install. `SubsonicAccount.Remote` (`SubsonicRemote`: kind, host, port — SFTP only, SMBLibrary's client always uses
  445 —, user, SMB share, folder, pinned SFTP host key; the password in the keychain `subsonic-sftp|smb:<host>:<port>|<user>`
  or the server's settings, stripped like the other secrets, kept on save while host/port/user/kind are the same).
  `ISubsonicFolder` (local, `SftpSubsonicFolder`, `SmbSubsonicFolder`): write test, size lookup for the path mapping,
  upload under a temporary name then rename (SFTP's rename never replaces; SMB `FileRenameInformation` with
  ReplaceIfExists only when "Replace"; a failed SMB upload is deleted on close). SFTP host key: trust on first use at
  the "Test writing" button, a changed key refuses the connection ("Forget the key" to re-pin). On a KnA server the
  SFTP / SMB host of a user's library must be in the administrators' allowlist too. Tested against a real OpenSSH
  (internal-sftp) and Samba 4 in the container (`KNA_TEST_SFTP` / `KNA_TEST_SMB`, skipped elsewhere). **Not done**:
  reading the originals over SFTP / SMB instead of the API (the TODO's "when faster"). **SSH keys** done 2026-12-24
  (`SubsonicRemote.KeyFile` on the desktop, `Key` on a server, with a passphrase; tried against a real OpenSSH with Ed25519
  and RSA keys).

- Subsonic, slice 7.S3 (point 7): `SubsonicAccount.WriteFolder` (the library's folder as KnA sees it; on the server
  inside the account's writable roots), `SubsonicWriteBack` (write test with a temporary file; `Locate` maps the API's
  `path` by trying its ends under the folder, checked by size, the number of leading folders learnt from the first
  match; `WriteAsync` copies under a temporary name then renames, one writer per file, never over the original, an
  existing file only with "Replace"), `SubsonicDelivery` Download / WriteBack / Both per job (browser dialogs, web and
  desktop; written back only = converted in the job's own folder, then moved). Before writing KnA waits while
  `getScanStatus` says scanning (10 min at most), then `startScan` (refused by some servers to non-admins: said, the
  server's watcher sees the files). A track not written back keeps its result (kept and shown as the job's output).
  The API has no upload (no endpoint or extension on opensubsonic.github.io, 2026-12-19). **Not done on purpose**:
  replacing the originals (the TODO said "if asked"): too destructive without an undo; to add with 7.A3's undo if wanted.

- Subsonic, slice 7.S2 (point 7): `SubsonicClient` gains `getArtists` / `getArtist` / `getAlbum` / `search3` /
  `getPlaylists` / `getPlaylist` / `getStarred2` / `getSong` / `getCoverArt` and `DownloadAsync` (`download`, the
  original bytes; an XML / JSON / text answer is an error whatever the HTTP status; temporary name, then rename);
  classic Subsonic's single objects instead of arrays read too. `SubsonicImport` makes the jobs (album, playlist, songs
  → one job per album; names from the API's `path`, "CD<n>/" for several discs) in `<data>/subsonic/<id>/<Album>`;
  `MusicRunner` downloads before analysing (3 at a time, `ping` first, cover as `cover.jpg`), writes the playlist's
  `.m3u8` (UTF-8, relative "/" paths, `#EXTINF`) **inside** the playlist folder (so the folder is self-contained), and
  deletes the downloads when no track failed or the job is removed. Results: the output folder, else the queue's, else
  Music/KnA (never the download folder). Server: `/api/subsonic/{account}/browse` and `/convert`, every server-side
  contact behind one `SubsonicDenied` check: administrators' libraries unlimited, a user's own library read only
  from servers an administrator allowed (`AppSettings.SubsonicAllowedHosts`, web Settings → Subsonic libraries; empty =
  none). Default chosen on 2026-12-19 and **confirmed by the user** the same day; it lives in that one place. Desktop `SubsonicBrowserWindow` (from the Music window), web `subsonic-browse.js`. Checked
  against opensubsonic.github.io (download, search3, getStarred2, getPlaylist, getArtists, getArtist, getAlbum, Child;
  2026-12-19). Tested with a fake server (unit, a real FFmpeg run of a playlist) and in Chromium against a fake
  Subsonic (browse, tick a playlist, convert to Opus, .m3u8). **Not yet against a real Navidrome / gonic.**

- Subsonic, slice 7.S1 (point 7): `SubsonicClient` (`f=json`, `v=1.16.1`, `c=KnA`; token + salt, falling back by itself
  to `p=enc:<hex>` on errors 41 / 42 and to the server's own `v` on error 30, hex below 1.13.0; `apiKey` alone, no
  `u`), `SubsonicCheck.TestAsync` (unauthenticated `getOpenSubsonicExtensions`, `ping`, notes: API keys offered or
  missing, hex password, plain HTTP outside the LAN), error codes 0–70 and OpenSubsonic's 42–44 explained;
  `AppSettings.Subsonic` / `UserSettings.Subsonic` (`SubsonicAccount`; desktop: keychain entry
  `subsonic:<url>|<user or apikey>`; server: `Secret` kept, stripped from `/api/state`, `/api/subsonic` GET / PUT
  (empty keeps, "-" clears, a changed address or user drops it) and `/api/subsonic/test`); desktop `SubsonicPage`, web
  `subsonic.js`. Checked against subsonic.org/pages/api.jsp and opensubsonic.github.io (2026-12-09); tested against a
  fake server (unit tests), in Chromium and, since 2026-12-24, against the real Navidrome 0.66 and gonic 0.23 in CI
  (`tests/subsonic/e2e.py`, workflow `subsonic.yml`), which found two bugs: Navidrome's made-up paths (server/subsonic/helpers.go,
  `fakePath`) broke the write-back, now done by content (`SubsonicWriteBack.SearchAsync`); rules did not start the queue. The test
  (`/api/subsonic/test`) is for administrators only (asked by the user, 2026-12-12): it makes the server contact any
  address typed. Web users (not administrators) have no Settings dialog: their own libraries are in their account
  dialog, "My Subsonic libraries" (the same `#sub-box` moved there; decided by the user, 2026-12-12).

- Audio converter, slice 5 (point 7, SACD ISO): `SacdImage` (Master TOC at sector 510, area TOCs with the backup
  copy when the first is damaged, track lists, disc / album / track text in the disc's character set, `Tags`),
  `MusicLibrary.SacdTracks` (an image is an album of its own, root = the .iso, "NN - Title.dsf"), `MusicSettings.SacdArea`
  (stereo by default, the other area when missing, `MusicJob.FollowSacdArea`) and `DsdRate` (88.2 / 176.4 kHz),
  `MusicRunner.ExtractSacdAsync` (sacd_extract `-2|-m -s -c -t N -i iso -y dir`, one track at a time in its own
  working folder, the DSF deleted after use), Copy → `MusicTrackPlan.CopyFile` (DSF / DFF kept as they are), the
  50 kHz low-pass as the resampler's `cutoff` when the output's Nyquist is above it, no gain (SACD 0 dB = −6 dBFS in
  FFmpeg), routing (drops, folders, watch folders, uploads, file manager, not a video disc), the tool in Settings →
  Advanced → Companion programs and `/api/engine`, `build/build-sacd-extract.sh` + release / Docker jobs. Tests:
  `SacdTests` with a synthetic image written in the Scarlet Book layout (stereo + multichannel, DST flag, damaged
  TOC, non-SACD), and with sacd_extract built from the fork, end to end (FLAC 88.2 kHz / 24-bit with the tags, exact
  length, peak at −6 dBFS; Copy → DSF). Sources: EuFlo/sacd-ripper (GPL-2.0, maintained fork; commit c9af7d4, no
  release tags after 0.3.9.3b; its `scarletbook.h` for the on-disc layout; options, output folder and the
  `sacd_extract.cfg` it reads from the working folder checked by running it), HydrogenAudio's SACD article (low-pass
  at most 50 kHz); 0 dB SACD = 50 % modulation is the widely cited Scarlet Book value (the Scarlet Book itself is not
  public, not read),
  FFmpeg's resampler documentation (`cutoff` as a fraction of the output Nyquist) and its DSD decoder (full modulation
  = 0 dBFS, checked by measuring). **Not checked**: real discs (stereo-only, multichannel, DST — only DST *flagged* in
  the synthetic image, the decoder is sacd_extract's own), Japanese / Chinese disc text on real discs, the Windows /
  macOS / ARM64 builds running (only the Linux x64 build was run here; the others are built by the release
  workflow), non-ASCII .iso paths on Windows, DFF output (sacd_extract writes DSF; DFF sources are copied).

- Audio converter, slice 4 (point 7, quick destinations for audio): `MusicDestination` / `QuickCatalog.Music` in
  `quick-destinations.json` (phone, car, archive, streaming; `Apply` keeps output folder / overwrite / parallel,
  `QuickMode.MusicMatch` recognises them), `MusicSettings.CoverMaxSize` (`MusicPlanner.CoverCodecArgs` / `CoverFilter`:
  scale down with force_original_aspect_ratio=decrease, mjpeg yuvj420p; the Ogg picture resized the same way), the
  Music window's "Where is it going?" and quick mode's "Music goes to" on desktop and web. Sources: Kenwood DMX9724XS
  manual "About files" (formats, 16–48 kHz lossy, 8 folder levels, 9,999 files per folder, 255-character names),
  Pioneer MVH-160UI manual appendix (MP3 8–48 kHz, ID3 1.0–2.4, 500 folders / 15,000 files), Android's supported
  media formats (AAC-LC .m4a; Opus from 5.0), Xiph's Opus recommended settings (96–128 kb/s for music storage),
  Apple's Music guide (iTunes Plus = 256 kbps AAC, search snippet only). **Not checked**: the 500-pixel / baseline-JPEG
  cover limit of car stereos (common advice, in none of the manuals read); real car stereos and phones; FFmpeg 7.x's
  handling of the deprecated `yuvj420p` (tested with 6.1.1). On the desktop the destination picker does not switch
  back to "My own settings" while a field is edited (it does when the window is opened again); the web one does.

- Audio converter, slice 3 (point 7, ReplayGain / R128): `MusicSettings.ReplayGain` (Keep / Compute / Remove),
  `Normalize` (Off / Track / Album), `TargetLufs`; `MusicLoudness` (ebur128 `metadata=1` momentary values every 100 ms
  gated as BS.1770-4 for tracks and albums, astats' sample peak, tags, REPLAYGAIN ⇄ R128 conversion), `Mp4Freeform`
  (iTunes freeform atoms appended to moov/udta/meta/ilst, as FFmpeg's movenc.c writes them), `MusicLevel` given to the
  planner (`volume=…dB`, dither, `-metadata`), the runner's "Measuring loudness" step; desktop and web controls.
  Sources: FFmpeg's filters.texi (ebur128, astats, ametadata) and f_ebur128.c (metadata "%.3f", the 100 ms frames
  leave out the last partial one, so the peak is taken by astats before it), libopusenc.c (header output gain 0),
  movenc.c (custom tags dropped, freeform layout), RFC 7845 §5.2.1, rsgain's README (ReplayGain 2.0 defaults: −18 LUFS,
  sample peak, uppercase tags, clipping protection for positive gains only). **Not checked**: hydrogenaudio's
  ReplayGain 2.0 specification page (behind a Cloudflare check from the container: rsgain's README used instead);
  players reading the M4A freeform atoms written by KnA (FFmpeg reads them back; foobar2000 / iTunes not tried);
  whether a user prefers rsgain's default for Opus (REPLAYGAIN_* tags, −18 LUFS) over RFC 7845's R128 tags, which KnA
  writes: a setting could be added. Tested with the container's FFmpeg 6.1.1 (FLAC, Opus, MP3, ALAC; the track gain
  matches FFmpeg's own ebur128 to 0.1 LU; normalised tracks measure −18 ± 0.2 LUFS again) and the web dialog in Chromium.

- Audio converter, slice 2 (point 7, CUE sheets): `CueSheet` (parser, `CueText` encoding detection, `EmbeddedCue`:
  FLAC CUESHEET comment / block, APEv2 item, FLAC / WAV lengths from the header), `CueAlbum` (finding the sheet's real
  file, cuts, HTOA, tags, two sheets of one rip), `MusicCue` on `MusicTrack`, `MusicSource.ForCue` / `MusicSegment`
  (`atrim=start_sample:end_sample` — FFmpeg's filters.texi: the `_sample` options count the samples that pass — then
  `asetpts`), lossless "copy" of a cut, the runner's ffprobe check of every image against its sheet, "CUE: …" chips on
  desktop and web, `.cue` accepted by the drop, the file pickers and client mode's upload. Tested with the container's
  FFmpeg 6.1.1 (FLAC / WAV / MP3 images, embedded sheet, a sheet longer than its file, Windows-1252 sheet naming a
  `.wav`; the tracks decoded back to back equal the image) and live through the web server in Chromium. Sources:
  FFmpeg's `doc/filters.texi` (atrim) and `libavformat/flacdec.c` (the CUESHEET block becomes chapters only, so KnA
  reads the block itself); the FLAC CUESHEET layout as in RFC 9639 §8.7, cross-checked with flacdec.c's offsets.
  **Not checked**: real-world broken sheets from other rippers beyond the cases written in the tests (no corpus in the
  container), APE / TAK images (no encoder here: the APEv2 reader is tested only through the code path, not on a real
  file), Big5 / Windows-1250 / -1253 sheets (detected by the same scoring but not in the tests), the desktop window on a
  screen. The FLAC CUESHEET *block* is tested with a block the test writes into a real FLAC by the RFC's layout (FFmpeg
  reads that file fine), not with one written by `metaflac` (not in the container); the CUESHEET *comment* is tested.

- Audio converter, slice 1 (point 7, the basic engine): `KnA.Core.Music` (`MusicSettings`, `MusicProbe`,
  `MusicPlanner`, `MusicRunner`, `MusicLibrary`), `QueueJob.Music`, `QueueService.AddMusic` / `UpdateMusic`,
  `DropKind.Music`, `/api/music` and `/api/music/settings`, web `music.js` (dialog and per-track bars), desktop
  `MusicWindow` and the tracks in the queue, client mode (`RemoteQueue.AddLocalMusic`: located in a share or uploaded
  with the cover images, the uploaded album deleted by the outbox once collected). Tested with the container's FFmpeg
  6.1.1 (every format converts, lossless verified, tags / covers / Ogg picture / templates / resume) and live in
  Chromium. **Not checked**: ffmpeg.org's documentation could not be opened from the container, so the options were
  checked with the local `ffmpeg -h encoder=/muxer=` and by trying them; whether the packaged FFmpeg builds (BtbN,
  Homebrew) have libsoxr (without it KnA uses FFmpeg's own resampler and says so); qaac / fdkaac gapless after the
  re-mux; the desktop window only built and unit-tested, not run on a screen. Still to do in point 7:
  SACD ISO (done since), Subsonic, autotagger, foobar2000.

- Golden Darkness theme (point 6): "GoldenDarkness" next to System / Light / Dark — desktop `App.GoldenDarkness`
  (a ThemeVariant built on Dark, its own ThemeDictionary, keyed with x:Static), web `data-theme="golden"`; black, gold
  and crimson, no pictures. Checked headless on the desktop and in Chromium (desktop and phone width).

- Quick mode and the "Pro" switch (point 4): `QuickMode` with `quick-destinations.json` (WhatsApp, Telegram, Discord,
  YouTube, TV, archive; each limit with its source and check date; refreshed weekly from the repository's master
  branch, newer file wins), `/api/quick` and `/api/quick/plan`, `AppSettings.Pro` / `Quick` (per account on the server),
  desktop side panel and top-bar switch, web `#quick-panel` and `#btn-pro`. Checked in Chromium (Italian, both modes)
  and headless on the desktop. The official help pages of WhatsApp, Discord and YouTube could not be opened from the
  development container: WhatsApp's chat-video limit (64 MB, the lower of the reported 64 / 100 MB) and Discord's
  20 MB come from search results quoting them — check them against the pages and correct the JSON if needed.
  Then, as the user asked: the length must fit too, for every destination (`QuickFit`, `QueueService.ApplyQuickFit`
  after the analysis and after new settings: lower resolution down to 480p, then equal parts with "part N of M", or a
  warning with a larger limit of the same app; `QuickChoice.Split`), Instagram, Facebook, TikTok, X, LinkedIn, Snapchat, Pinterest, Threads, Bluesky, Twitch, Signal and email with length limits, grouped by category (`QuickCatalog.Categories`, `Groups()`)
  (`QuickLimit.Seconds`). Their help pages could not be opened either: Reels 20 min, Stories 60 s, Facebook 4 GB /
  240 min, TikTok 287 / 72 MB and 10 min from the phone app, X 140 s / 512 MB free, LinkedIn 5 GB / 15 (app 10) min, Snapchat 5 min Stories / 60 s Spotlight, Pinterest 2 GB app / 100 MB web and 5 min, Threads 5 min (size unpublished), Bluesky 10 min / 300 MB, Twitch 10 GB, Signal 100 MB, Gmail 25 MB / Outlook 20 MB come from search results and disagree in places (noted in the JSON) — check them.
  Then the quality check (`QualityCheck`, `/api/jobs/{id}/quality`, `IEditorEngine.QualityCheckAsync`, a button under
  "Estimate the final size" on desktop and web): samples encoded as the job, reference rendered with x265 lossless
  before the encoder at the original size, VMAF (libvmaf: first input distorted, second reference — FFmpeg's
  doc/filters.texi) or SSIM. Checked live in the container with SSIM only: Ubuntu's FFmpeg has no libvmaf and the
  BtbN build could not be run here (point 5).

- Desktop app on a KnA server, fifth part (point 2 finished): **streaming mode** — `/api/space`, `TransferPlanner`
  (Automatic / Whole upload / Streaming, desktop Settings → KnA server and the web upload dialog), `StreamRelay` (the
  source an empty placeholder in the uploads folder; KnA's programs get a loopback HTTP URL with ranges through
  `ProcessRunner`; blocks asked of the client, read ahead, nothing on disk), `StreamSender` / the browser's own sender,
  bandwidth test, `SleepInhibitor`, confirmation before closing, resume after the client comes back. Readers that need
  a file on disk: rigaya through the FFmpeg pipe, VapourSynth's reading switched off, a job's own script refused
  plainly. With it the server holds none of the source, only the result (kept whole until it comes home; KnA checks
  there is room for it). **Linux keyring and notifications over D-Bus** (`LinuxDBus`, `LinuxSecretService` with libsecret's DH/AES
  transfer, secret-tool's attributes). Checked in the container: FFmpeg probing and seeking a streamed source, a real
  kna-server streaming from the desktop engine (also with the client closed mid-encode and opened again: the encode
  waited and finished), the web page streaming from Chromium, GNOME Keyring read / write / replace / delete and
  passwords shared both ways with secret-tool, the Notify message on the bus. Not checked here: logind's inhibitor
  (no system bus in the container), a locked keyring's prompt, Windows / macOS keep-awake (point 5).

- Filter presets and before/after (point 3): `FilterPresets` for every catalogue filter but the custom line (levels and
  content types, explained, with their speed cost; the numbers under "Advanced"), `VppPresets` for rigaya's GPU filters
  (offered when the installed encoder lists them), "Before / after" in each filter's box (`/api/jobs/{id}/preview/filter`,
  `IEditorEngine.FilterFrameAsync`), desktop and web. Checked live with the portable VapourSynth R82 (NLMeans, DFTTest,
  CAS, f3kdb on real frames); the GPU presets only by tests and in the web UI without a GPU (point 5). Fixed on the
  way: NLMeans / KNLMeansCL with "YUV" on 4:2:0 sources (two passes), the web editor refusing to save CPU encodes read
  by VapourSynth (the job's own script was "outside the media roots"). Importing Hybrid/StaxRip presets dropped (the
  user doesn't need it).
  Then, as the user asked: no value has to be typed (GPU filter parameters as controls, `VppPresets.Params`), the order
  is the user's with a recommendation (`FilterGuide`: new filters added where they belong, a warning with the reason
  when a filter sits before one it should follow, "Apply the recommended order"), and a short explanation of every
  filter and every parameter ("What it does", the help under each field).

- Desktop app on a KnA server, fourth part: the outbox (`Outbox`, `/api/outbox`, `QueueJob.ForClient`) kept for
  `OutboxDays` and up to `OutboxQuotaGb` per account, in the web UI (Settings → Outbox, account dialog, job chip) and
  the desktop app's Settings → KnA server; results deleted unclaimed told at the next connection; system notification
  when results are home (`DesktopNotifications`). Job ids / finish times kept across a server restart. The Windows
  toast and the macOS notification to be checked on real machines (point 5).

- File manager (asked before the rest of point 2): web `explorer.js` and desktop `FileExplorerWindow` on
  `IFileSystem` (`LocalFileSystem` with the system's trash, `RemoteFileSystem`), `FileOperations` (background copy /
  move with progress, trash per root with restore, search), `FileThumbnails`; the old file and pick dialogs replaced.
  Checked in the browser (navigation, selection, copy / paste, new folder, rename, drag-move, trash and put back,
  search, thumbnails, pick mode) and headless on the desktop. The system's trash on Windows / macOS / Linux desktops to
  be checked on real machines (point 5).

- Desktop app on a KnA server, third part: files the server reaches in place (`ServerPaths`, `FileFingerprint`,
  `/api/files/locate`): mapping learnt from one match, results in the share already home. Checked live with a share
  seen under two different paths (no upload, results in the share, server files kept).

- Desktop app on a KnA server, second part: `IEditorEngine` (`LocalEditorEngine` / `RemoteEditorEngine`) for the
  editor, wizard, AI assistant and OCR editor (`IOcrSession`); `?full=true` analysis, `/api/engine`, `/api/ocr/{id}/images`;
  the server's presets in the side panel (the preset manager points to the web page); "Server files" window; local
  externals uploaded (editor, drag and drop) and removed with the job. Checked live in the container: analysis,
  parameter pages, rate, size planner and estimate, previews, crop, command, external upload, presets, OCR read on the
  server with a correction used in the job; headless editor screenshots on a server's file.

- Desktop app on a KnA server, first part: Settings → KnA server (UDP discovery on 8585, address completed by itself,
  account, password in the system's keychain, `/api/version` check, self-signed certificate pinned, plain HTTP outside
  the LAN flagged); the main window shows the server's queue live (`IQueueEngine`: `QueueService` or `RemoteQueue`);
  local files uploaded by themselves, results downloaded into the output folder and collected (`/api/jobs/{id}/collected`
  deletes the upload and its result on the server), also at the next connection. Checked end to end in the container
  (upload, encode, result home, laptop switched off in between).

- Proxy single sign-on: `KNA_SSO` (`authelia`, `authentik` or a header name) believed only from
  `KNA_TRUSTED_PROXIES`, optional shared secret, accounts created at the first visit, roles from `KNA_SSO_ADMIN_GROUP`,
  `KNA_SSO_USER_GROUP`, sign-out to the portal. Checked with nginx standing in for the portal; real Authelia /
  Authentik only from their documentation.

- Reverse proxy: `X-Forwarded-*` only from `KNA_TRUSTED_PROXIES` (loopback always; the log names an untrusted proxy),
  `KNA_BASE_PATH` or `X-Forwarded-Prefix`, cookie path / Secure from them, relative URLs in the web UI, uploads that
  shrink their pieces on HTTP 413; guide with nginx, Caddy, Traefik and Nginx Proxy Manager examples
  (`docs/REVERSE-PROXY.md`). Checked in the container with real nginx (path kept and stripped) and Caddy; Traefik and
  NPM only from their documentation.

- Web server accounts, second part: each user has their own queue (one engine encodes everybody's in order; Stop
  stops only the user's files, Pause only while their own file runs), presets (built-in, shared = the administrators',
  own) and settings (quick-form defaults, theme); administrators see every job with its owner and manage each user's
  presets, settings and queue in Settings → Accounts; deleting an account removes them. The editor locks the
  hand-written code and argument fields for users without advanced mode (the global "Pro" switch of point 4 still to
  come).

- Web server accounts, first part: administrator created at the first start (or from `KNA_PASSWORD`, which keeps old
  HTTP Basic clients working until the password changes), users / administrators, per-user allowed folders and
  advanced mode, PBKDF2 hashes, HttpOnly SameSite cookies, sign-in throttling, `--reset-password` /
  `kna-reset-password`, `KNA_AUTH=off`; Settings → Accounts and the sign-in screen in the web UI (the desktop app is
  single-user: nothing to add there).

- mkvmerge in every package and the Docker image: the Dolby Vision configuration record is written when the encoder
  leaves it out; injected metadata is remuxed by mkvmerge (FFmpeg can't time a raw HEVC stream).

- Autoencoder review: GPU first by default ("Automatic" encoder program), hardware detection that follows the machine
  (fingerprint), picture subtitles read with OCR instead of being lost, telecine detection (idet → IVTC / Bwdif /
  nothing), automatic crop of constant black bars (editable, switchable off), qaac installed by itself on first need.
  Optional by design: GPU mini benchmark, PaddleOCR / PyTorch.

- HDR carried through every path by itself: script video with the source's HDR data, explicit static metadata,
  Dolby Vision RPU / HDR10+ extracted, edited for trim and crop, given to the encoder or injected into the finished
  HEVC; frame-count changes keep static HDR and say so; HDR → SDR of script frames with the source's colours. HDR10+
  never needs rigaya's hdr10plus_gen module (HEVC: injected; AV1: copied by the encoder's own reader).

- Customization editor (the pencil) rebuilt: explicit settings only, Preset tab, encoder parameter pages, per-track
  Audio/Subtitles, GPU and VapourSynth/AviSynth filters, containers that fit the streams.
- Detailed preset wizard; AI assistant with guided set-up.
- Chunked encoding resumable with one worker, continuous segment scheduling; progress bar for every step of a job.
- Audio and Subtitles as tab views: per-track audio filters, "+"/✕/← →, duplicate tracks.
- GPU-first video with rigaya's encoders: KnA's filters as `--vpp-*`, native reading with filters/trim/burned
  subtitles, GPU/CPU pipeline with alternatives, scripts read by the encoder, speed/quality profiles, starting values
  from the GPU, AV1 only with hardware AV1, mini benchmark.
- Portable VapourSynth (Python 3.13 + R82 + vsjetpack + the catalogue's plugins) in every package and the Docker image;
  VapourSynth reads the video of CPU encodes.
