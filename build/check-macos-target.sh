#!/usr/bin/env bash
# Checks that every program and library of a Mac package still runs on the oldest macOS KnA promises. The packages are
# built on a much newer system and Xcode: a missing deployment target, or a Python wheel that pip picked for the build
# machine's macOS, would raise the minimum without a word, and KnA would only fail on the user's Mac.
#
# Usage: build/check-macos-target.sh <folder> <arm64|x86_64> <oldest macOS, e.g. 14.0> [<subfolder>=<macOS>]
#   the last one: a subfolder whose files are known to need a newer macOS, up to that one
# Needs: macOS with the Xcode command line tools.
set -euo pipefail
DIR="${1:?folder}" ARCH="${2:?architecture}" MAX="${3:?oldest macOS}" EXCEPT="${4:-}"

# 14.2.1 -> 140201, to compare versions as numbers
num() { echo "$1" | awk -F. '{ printf "%d%02d%02d\n", $1, $2, $3 }'; }
# the macOS allowed for a file: the promised one, or its subfolder's exception
allowed() { if [ -n "$EXCEPT" ]; then case "$1" in "$DIR/${EXCEPT%=*}"/*) echo "${EXCEPT##*=}"; return ;; esac; fi; echo "$MAX"; }
bad=0; seen=0; highest=0.0

while IFS= read -r -d '' f; do
  lipo -archs "$f" >/dev/null 2>&1 || continue   # not a program: a script, a data file
  # LC_BUILD_VERSION (platform 1 = macOS, "minos") or, in older files, LC_VERSION_MIN_MACOSX ("version")
  min=$(otool -arch "$ARCH" -l "$f" | awk '
    $1 == "cmd" { cmd = $2; platform = "" }
    cmd == "LC_BUILD_VERSION" && $1 == "platform" { platform = $2 }
    cmd == "LC_BUILD_VERSION" && $1 == "minos" && (platform == "1" || platform == "MACOS") { v = $2 }
    cmd == "LC_VERSION_MIN_MACOSX" && $1 == "version" { v = $2 }
    END { print v }')
  seen=$((seen + 1))
  if [ -z "$min" ]; then echo "no minimum macOS recorded: ${f#"$DIR"/}"; continue; fi
  if [ "$(num "$min")" -gt "$(num "$highest")" ]; then highest=$min; fi
  max=$(allowed "$f")
  if [ "$(num "$min")" -gt "$(num "$max")" ]; then echo "::error::${f#"$DIR"/} needs macOS $min, allowed: $max"; bad=1; fi
done < <(find "$DIR" -type f \( -perm -u+x -o -name '*.dylib' -o -name '*.so' \) -print0)

# Python wheels name the macOS they are made for, whatever their files say
while IFS= read -r -d '' f; do
  tag=$(sed -nE 's/^Tag: .*-macosx_([0-9]+)_([0-9]+)_.*/\1.\2/p' "$f" | sort -t. -k1,1n -k2,2n | head -1)
  max=$(allowed "$f")
  if [ -n "$tag" ] && [ "$(num "$tag")" -gt "$(num "$max")" ]; then
    echo "::error::$(basename "$(dirname "$f")") is a wheel for macOS $tag, allowed: $max"; bad=1
  fi
done < <(find "$DIR" -type f -name WHEEL -path '*.dist-info/*' -print0)

[ "$seen" -gt 0 ] || { echo "::error::no program found in $DIR"; exit 1; }
echo "$seen programs and libraries checked: the newest macOS any of them needs is $highest (allowed: $MAX${EXCEPT:+, $EXCEPT})"
[ "$bad" = 0 ]
