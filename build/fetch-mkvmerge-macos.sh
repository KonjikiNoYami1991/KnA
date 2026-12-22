#!/usr/bin/env bash
# mkvmerge for KnA.app (macOS arm64 / x86_64, native): taken from MKVToolNix's own notarized package
# (mkvtoolnix.download/macos, macOS 13+), with only the libraries it loads, copied next to it and referred to by
# relative paths. Homebrew publishes no Intel builds any more (docs.brew.sh/Support-Tiers) and fails to compile it there.
# Version and SHA-256 are those of Homebrew's cask "mkvtoolnix-app" (2026-12-22).
#
# Usage: build/fetch-mkvmerge-macos.sh <output-dir>
# Needs: macOS with the Xcode command line tools.
set -euo pipefail
mkdir -p "${1:?output dir}"
OUT="$(cd "$1" && pwd)"
VER=104.0
PKG=104.0-1
ARCH="$(uname -m)"
case "$ARCH" in
  arm64)  SUM=ce35092310e8f51a0cc0a1b5ba52fe2ca8fea8af4a8c0e4cf9f07bb70ecd3bd5 ;;
  x86_64) SUM=50a09c0906eeab4f96b4447457b362056f1da4899fe526f7c72d9d3e1c7ff42b ;;
  *) echo "unknown architecture $ARCH" >&2; exit 2 ;;
esac
WORK="$(mktemp -d)"
trap 'hdiutil detach "$WORK/mnt" >/dev/null 2>&1 || true; rm -rf "$WORK"' EXIT
curl -fsSL --retry 4 --retry-all-errors -o "$WORK/mkv.dmg" "https://mkvtoolnix.download/macos/releases/$VER/MKVToolNix-$PKG-$ARCH.dmg"
[ "$(shasum -a 256 "$WORK/mkv.dmg" | cut -d' ' -f1)" = "$SUM" ] || { echo "Checksum mismatch for MKVToolNix $PKG" >&2; exit 1; }
# (a disk image with a licence asks for a "Y" before it is mounted)
yes | hdiutil attach -nobrowse -readonly -mountpoint "$WORK/mnt" "$WORK/mkv.dmg" >/dev/null || [ -d "$WORK/mnt/MKVToolNix.app" ]
APP="$WORK/mnt/MKVToolNix.app"

mkdir -p "$OUT/libs"
cp "$APP/Contents/MacOS/mkvmerge" "$OUT/mkvmerge"
chmod 755 "$OUT/mkvmerge"
queue=("$OUT/mkvmerge")
while [ ${#queue[@]} -gt 0 ]; do
  f="${queue[0]}"; queue=("${queue[@]:1}")
  while IFS= read -r dep; do
    case "$dep" in /usr/lib/*|/System/*) continue ;; esac
    name="$(basename "$dep")"
    if [ "$name" = "$(basename "$f")" ]; then continue; fi   # a library's own name
    if [ ! -f "$OUT/libs/$name" ]; then
      src="$(find "$APP/Contents" -name "$name" ! -type d | head -1)"
      [ -n "$src" ] || { echo "$name (loaded by $(basename "$f")) is not in the package" >&2; exit 1; }
      cp -L "$src" "$OUT/libs/$name"
      chmod 755 "$OUT/libs/$name"
      install_name_tool -id "@executable_path/libs/$name" "$OUT/libs/$name" 2>/dev/null
      queue+=("$OUT/libs/$name")
    fi
    install_name_tool -change "$dep" "@executable_path/libs/$name" "$f" 2>/dev/null
  done < <(otool -L "$f" | tail -n +2 | awk '{print $1}')
done
# the changed files need a new signature (ad hoc), which Apple Silicon requires
find "$OUT" -type f \( -name mkvmerge -o -path '*/libs/*' \) -exec codesign --force --sign - {} \; 2>/dev/null
lic="$(find "$APP" -iname 'COPYING*' -type f | head -1)"
if [ -n "$lic" ]; then cp "$lic" "$OUT/COPYING.txt"; fi
printf '%s\n' "mkvmerge $PKG from MKVToolNix's macOS package (https://mkvtoolnix.download/macos/releases/$VER/), GPLv2; source code:" \
  "https://mkvtoolnix.download/sources/mkvtoolnix-$VER.tar.xz. KnA runs it as a separate program." > "$OUT/SOURCE.txt"
"$OUT/mkvmerge" --version
