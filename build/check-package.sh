#!/usr/bin/env bash
# Stops a package that lacks something KnA looks for next to its own program, or has it in the wrong folder: the files are
# where the code reads them (AppPaths.Bundled, UpscaleSidecar.Script), not merely somewhere in the package.
# Usage: build/check-package.sh <folder with the KnA program>   (macOS: KnA.app/Contents/MacOS)
set -euo pipefail
root=${1:?package folder}; bad=0
miss() { echo "::error::$1 (${root##*/})"; bad=1; }
need() { [ -s "$root/$1" ] || miss "$1 missing from the package"; }

# AI upscaler: script, requirements, and every model of UpscaleModels.All
need ai/kna_upscale.py; need ai/requirements.txt
models=$(grep -oE '[A-Za-z0-9_.-]+\.pth' "$(dirname "$0")/../src/KnA.Core/Ai/UpscaleModels.cs" | sort -u)
[ -n "$models" ] || miss "no model found in UpscaleModels.cs"
for m in $models; do need "ai/models/$m"; done
# a Mac package with vs-placebo needs a Vulkan driver too (VapourSynthRuntime.Apply points the loader to it)
if [ -n "$(find -L "$root/tools/vapoursynth" -type d -name 'vs_placebo.dylibs' 2>/dev/null | head -1)" ]; then
  need tools/vapoursynth/vulkan/libMoltenVK.dylib; need tools/vapoursynth/vulkan/MoltenVK_icd.json
fi
# a folder copied into itself: ai/ai, tools/tools
for d in ai tools; do [ ! -e "$root/$d/$d" ] || miss "$d/$d: copied one level too deep"; done

# FFmpeg: read as a file, a package for another processor cannot be started here
ff=$root/tools/ffmpeg/ffmpeg; [ -f "$ff" ] || ff=$ff.exe
if [ -f "$ff" ]; then
  for o in libbluray libdvdnav libdvdread libass libsoxr libzimg libplacebo libdav1d; do
    LC_ALL=C grep -qa -- "--enable-$o" "$ff" || miss "FFmpeg built without $o"
  done
else miss "tools/ffmpeg/ffmpeg missing from the package"; fi
[ "$bad" = 0 ] && echo "Package complete: $root"
exit "$bad"
