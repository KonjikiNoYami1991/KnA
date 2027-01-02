# KnA — notes for Claude sessions

## Releases: always completely standalone

A person downloads **one** package, extracts it and uses KnA: nothing else to install, nothing missing, no hunting
for programs. Every package of `.github/workflows/release.yml` must already contain everything the features need:

- FFmpeg + FFprobe, fdkaac, sacd_extract (SACD ISO reader), Tesseract + the Italian and English OCR models, the archive engine
  (7-Zip's own program), dovi_tool / hdr10plus_tool, the GPU encoders where the platform has them, shaders and upscale models,
  VapourSynth with the filter catalogue's plugins (component "vapoursynth": portable Python + wheels, every package);
- macOS: the tools live inside `KnA.app` (our own static FFmpeg and Tesseract, mkvmerge from MKVToolNix's Mac package; nothing from Homebrew);
- Linux: self-built static programs (fdkaac, Tesseract) so no system package is needed;
- Windows on Arm: native where possible, x64 builds (emulated) otherwise.
- Windows and macOS: `tools/foo_kna/foo_kna.fb2k-component` (KnA's companion for the user's own foobar2000, built by
  `.github/workflows/foo_kna.yml`); foobar2000 itself is never shipped (its licence).

Only two things stay outside the packages, because they weigh gigabytes and depend on the GPU: **PaddleOCR** and
**PyTorch** (AI upscaler). They install with one click from Settings → Components, and KnA says so clearly when a
feature needs them.

Before tagging a release, check that a feature added since the last one does not depend on something the packages
lack. Releases are made only when the user asks (tag `v*` → draft release, published by hand).

**Breaking changes are always pointed out in the release notes** (asked by the user, 2027-01-02): a section of their own, before what is
new, in both languages; anything that stops working, disappears, needs a manual step or gives a different result after the update.
Notes: `docs/releases/<tag>.md` when the version's changelog is over GitHub's 125,000 characters, else its section of `CHANGELOG.md`.

## Working style

- The user writes in Italian; answers in Italian. Code, comments and commit messages in English.
- Work on `master`; commit and push automatically after every change so nothing is lost (asked by the user,
  2026-12-19); `git pull --rebase` before pushing. Never publish releases unless asked.
- UI text goes through `L.T(...)` with the Italian translation in `src/KnA.Core/Localization/L.it.cs`.
- Always check the sources (official docs, upstream code, changelogs) before relying on a third-party tool's options,
  defaults, ranges or behaviour — they change and gain additions; cite them and say plainly what could not be checked.
  Asked by the user for every project.
- Desktop (Avalonia, `src/KnA.App`) and web (`src/KnA.Server/wwwroot`) must offer the same features.
- **Tests, to save the user's usage limits** (asked by the user, 2026-12-09): while working, build and run only the
  tests of what changed (`dotnet test tests/KnA.Core.Tests --filter "FullyQualifiedName~Music"` and the like). The
  **full suite** (`dotnet test KnA.slnx`, about 3 minutes) runs **once, right before the commit**; again only if
  that run failed and code was changed to fix it.
- **One slice per session**: take the next unticked slice of docs/TODO.md's "Session plan", do only that, commit,
  push, tick it. Keep sessions short; a slice that grows is split in the TODO instead of finished in one long session.

## Principle: it is an *auto*encoder

The user is never forced to do anything for an encode to come out right. KnA finds out by itself what the source has
(HDR10 / HDR10+ / Dolby Vision, colours, interlacing, tracks…) and carries it through every path (GPU, CPU, scripts)
without losses; extra tools run by themselves when needed. Study other programs (StaxRip, Hybrid) for their *logic*,
not their interface or workflow (no manual demux / indexing / extraction steps). Optional controls are fine; a
required manual step, or a silent loss the user would have to notice and fix, is a bug. When something really can't
be done automatically, KnA says so plainly and does the best safe thing. Confirmed by the user.

## Decisions

- **Subsonic SSRF default**: administrators' libraries are unlimited; a user's own library is read only from the
  servers in `AppSettings.SubsonicAllowedHosts` (empty = none). Confirmed by the user.

- **Blu-ray profiles (Blu-ray AAC / AC-3)**: keep KnA's values (H.264 High@4.1, `-maxrate 40000k -bufsize 30000k`,
  `-bluray-compat 1` with x264, see `VideoEncoders.AddProfileConstraints`), not the old TnA ones (50000k / 70000k).
  Confirmed by the user.

## Pending work

The user's open requests are in `docs/TODO.md`; `/master` resumes them.
