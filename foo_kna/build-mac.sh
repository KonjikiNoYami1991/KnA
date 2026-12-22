#!/bin/bash
# Builds foo_kna.component (arm64 + x86_64) for foobar2000 for Mac and packs it as foo_kna.fb2k-component.
# usage: build-mac.sh <the foobar2000 SDK's root (the folder with "foobar2000" and "pfc")> <output folder>
# The SDK's own sources are compiled here directly, the files its Xcode projects list: only the core parts foo_kna uses
# (no UI helpers), with one set of flags.
set -euo pipefail
sdk=$(cd "$1" && pwd)
mkdir -p "$2"; out=$(cd "$2" && pwd)
here=$(cd "$(dirname "$0")" && pwd)
version=$(sed -n 's/^#define KNA_COMPONENT_VERSION "\(.*\)"$/\1/p' "$here/main.cpp")
flags=(-std=c++20 -O2 -DNDEBUG -fvisibility=hidden -fvisibility-inlines-hidden -arch arm64 -arch x86_64 -mmacosx-version-min=11.0
       -I"$sdk/foobar2000" -I"$sdk" -w)
obj=$(mktemp -d)
sources=("$here/main.cpp" "$sdk"/foobar2000/foobar2000_component_client/*.cpp)
for d in "$sdk/pfc" "$sdk/foobar2000/SDK" "$sdk/foobar2000/shared"; do
  # the files its Xcode project builds: the folders also hold Windows-only ones
  project=$(find "$d" -maxdepth 2 -name project.pbxproj | head -1)
  [ -n "$project" ] || { echo "no Xcode project in $d"; exit 1; }
  while read -r name; do
    f=$(find "$d" -name "$name" | head -1)
    [ -n "$f" ] || { echo "$name of $project not found"; exit 1; }
    sources+=("$f")
  done < <(sed -nE 's|.*/\* (.*\.(cpp|mm|m)) in Sources \*/ = .*|\1|p' "$project" | sort -u)
done
echo "${#sources[@]} files to compile"
compile() {
  extra=(); case "$1" in *.mm|*.m) extra=(-fobjc-arc) ;; esac
  clang++ "${flags[@]}" ${extra[@]+"${extra[@]}"} -c "$1" -o "$obj/$(basename "$(dirname "$1")")-$(basename "$1").o"
}
fail=0; n=0
for s in "${sources[@]}"; do
  compile "$s" & n=$((n+1))
  if [ $((n % $(sysctl -n hw.ncpu))) -eq 0 ]; then for j in $(jobs -p); do wait "$j" || fail=1; done; fi
done
for j in $(jobs -p); do wait "$j" || fail=1; done
[ "$fail" = 0 ] || { echo "compilation failed"; exit 1; }

b="$out/mac/foo_kna.component"
rm -rf "$b"; mkdir -p "$b/Contents/MacOS"
clang++ -bundle -arch arm64 -arch x86_64 -mmacosx-version-min=11.0 -Wl,-dead_strip "$obj"/*.o -framework Cocoa -o "$b/Contents/MacOS/foo_kna"
cat > "$b/Contents/Info.plist" <<P
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleDevelopmentRegion</key><string>en</string>
<key>CFBundleExecutable</key><string>foo_kna</string>
<key>CFBundleIdentifier</key><string>io.github.konjikinoyami1991.foo-kna</string>
<key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
<key>CFBundleName</key><string>foo_kna</string>
<key>CFBundlePackageType</key><string>BNDL</string>
<key>CFBundleShortVersionString</key><string>$version</string>
<key>CFBundleVersion</key><string>$version</string>
<key>LSMinimumSystemVersion</key><string>11.0</string>
</dict></plist>
P
codesign --force --sign - "$b"
lipo -info "$b/Contents/MacOS/foo_kna"
nm -gU "$b/Contents/MacOS/foo_kna" | head
(cd "$out" && rm -f foo_kna.fb2k-component && zip -qry foo_kna.fb2k-component mac)
