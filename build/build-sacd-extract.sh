#!/usr/bin/env bash
# Builds a standalone `sacd_extract` (SACD ISO reader: Master / Area TOCs, disc text, DST decoder, DSF output) from
# the maintained fork of the sacd-ripper project (EuFlo/sacd-ripper, GPL-2.0), so every KnA package reads SACD ISO
# images without anything to install. KnA runs it as a separate program.
#
# libxml2 (the only library it needs besides iconv) is compiled here as a static library with every optional
# dependency off; Windows also gets GNU libiconv (static). Linux: one binary needing only glibc. macOS: the system's
# libiconv and libxml2 (part of every macOS), universal arm64 + x86_64.
#
# Usage: build/build-sacd-extract.sh <target> <output-dir>
#   target: linux-x64 | linux-arm64 (native) | win-x64 (MinGW-w64 cross build on Linux) | osx (universal, on macOS)
# Needs: git, cmake, make, a C compiler (mingw-w64 for win-x64), curl (win-x64: libiconv's tarball).
set -euo pipefail
TARGET="${1:?target}"
mkdir -p "${2:?output dir}"
OUT="$(cd "$2" && pwd)"
# the fork's newest commit (it has no release tags after 0.3.9.3b); bump after checking its log
SACD_REPO="${SACD_REPO:-https://github.com/EuFlo/sacd-ripper.git}"
SACD_REF="${SACD_REF:-c9af7d40a2a186aee1763ddc4c73f60c32270f8c}"
XML_REF="${XML_REF:-v2.15.4}"
ICONV_VER="${ICONV_VER:-1.19}"
JOBS="$(nproc 2>/dev/null || sysctl -n hw.ncpu 2>/dev/null || echo 4)"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
cd "$WORK"
git init -q sacd && git -C sacd remote add origin "$SACD_REPO" && git -C sacd fetch -q --depth 1 origin "$SACD_REF" && git -C sacd checkout -q FETCH_HEAD

EXE=sacd_extract
case "$TARGET" in
  linux-x64|linux-arm64)
    git clone -q --depth 1 --branch "$XML_REF" https://gitlab.gnome.org/GNOME/libxml2.git
    PREFIX="$WORK/prefix"
    cmake -S libxml2 -B libxml2/b -DCMAKE_BUILD_TYPE=Release -DCMAKE_INSTALL_PREFIX="$PREFIX" -DBUILD_SHARED_LIBS=OFF \
      -DCMAKE_POSITION_INDEPENDENT_CODE=ON -DLIBXML2_WITH_ICONV=ON -DLIBXML2_WITH_ZLIB=OFF -DLIBXML2_WITH_LZMA=OFF \
      -DLIBXML2_WITH_ICU=OFF -DLIBXML2_WITH_PYTHON=OFF -DLIBXML2_WITH_PROGRAMS=OFF -DLIBXML2_WITH_TESTS=OFF >/dev/null
    cmake --build libxml2/b -j "$JOBS" >/dev/null && cmake --install libxml2/b >/dev/null
    export PATH="$PREFIX/bin:$PATH"
    cmake -S sacd/tools/sacd_extract -B b -DCMAKE_BUILD_TYPE=Release -DCMAKE_PREFIX_PATH="$PREFIX" \
      -DCMAKE_C_FLAGS="-I$PREFIX/include/libxml2" "-DCMAKE_EXE_LINKER_FLAGS=-L$PREFIX/lib -static-libgcc" \
      "-DCMAKE_C_STANDARD_LIBRARIES=-lm -lpthread" >/dev/null
    cmake --build b -j "$JOBS" >/dev/null
    cp b/sacd_extract "$OUT/$EXE"
    strip "$OUT/$EXE" || true ;;
  win-x64)
    T=x86_64-w64-mingw32
    PREFIX="$WORK/prefix"
    curl -fsSL "https://ftp.gnu.org/pub/gnu/libiconv/libiconv-$ICONV_VER.tar.gz" | tar -xz
    (cd "libiconv-$ICONV_VER" && ./configure -q --host=$T --prefix="$PREFIX" --enable-static --disable-shared --disable-nls >/dev/null \
      && make -s -j "$JOBS" >/dev/null && make -s install >/dev/null)
    git clone -q --depth 1 --branch "$XML_REF" https://gitlab.gnome.org/GNOME/libxml2.git
    cmake -S libxml2 -B libxml2/b -DCMAKE_SYSTEM_NAME=Windows -DCMAKE_C_COMPILER=$T-gcc -DCMAKE_RC_COMPILER=$T-windres \
      -DCMAKE_FIND_ROOT_PATH="$PREFIX;/usr/$T" -DCMAKE_BUILD_TYPE=Release -DCMAKE_INSTALL_PREFIX="$PREFIX" -DBUILD_SHARED_LIBS=OFF \
      -DIconv_INCLUDE_DIR="$PREFIX/include" -DIconv_LIBRARY="$PREFIX/lib/libiconv.a" \
      -DLIBXML2_WITH_ICONV=ON -DLIBXML2_WITH_ZLIB=OFF -DLIBXML2_WITH_LZMA=OFF -DLIBXML2_WITH_ICU=OFF \
      -DLIBXML2_WITH_PYTHON=OFF -DLIBXML2_WITH_PROGRAMS=OFF -DLIBXML2_WITH_TESTS=OFF -DLIBXML2_WITH_THREADS=ON >/dev/null
    cmake --build libxml2/b -j "$JOBS" >/dev/null && cmake --install libxml2/b >/dev/null
    # the fork's own MinGW-w64 mode (CMakeLists.txt: MINGW64=YES); static libxml2 needs LIBXML_STATIC
    cmake -S sacd/tools/sacd_extract -B b -DMINGW64=YES -DCMAKE_BUILD_TYPE=Release -DCMAKE_FIND_ROOT_PATH="$PREFIX;/usr/$T" \
      -DCMAKE_PREFIX_PATH="$PREFIX" -DCMAKE_C_FLAGS="-I$PREFIX/include -I$PREFIX/include/libxml2 -DLIBXML_STATIC" \
      "-DCMAKE_EXE_LINKER_FLAGS=-L$PREFIX/lib -static -static-libgcc" \
      "-DCMAKE_C_STANDARD_LIBRARIES=-lws2_32 -lbcrypt -lm" >/dev/null
    cmake --build b -j "$JOBS" >/dev/null
    EXE=sacd_extract.exe
    cp b/sacd_extract.exe "$OUT/$EXE"
    $T-strip "$OUT/$EXE" || true ;;
  osx)
    # one build per architecture joined with lipo (the fork's CMakeLists forces macOS 10.13 as the minimum). It adds
    # -msse2 by the machine it is built on: by the target instead, so an Intel Mac can build the arm64 half too
    sed -i.bak 's/CMAKE_HOST_SYSTEM_PROCESSOR MATCHES "arm\*"/CMAKE_OSX_ARCHITECTURES MATCHES "arm"/' sacd/tools/sacd_extract/CMakeLists.txt
    grep -q 'CMAKE_OSX_ARCHITECTURES MATCHES' sacd/tools/sacd_extract/CMakeLists.txt
    for a in arm64 x86_64; do
      cmake -S sacd/tools/sacd_extract -B "b-$a" -DCMAKE_BUILD_TYPE=Release -DCMAKE_OSX_ARCHITECTURES=$a \
        -DCMAKE_C_FLAGS="-I$(xcrun --show-sdk-path)/usr/include/libxml2" >/dev/null
      cmake --build "b-$a" -j "$JOBS" >/dev/null
    done
    lipo -create b-arm64/sacd_extract b-x86_64/sacd_extract -output "$OUT/$EXE"
    lipo -info "$OUT/$EXE"
    strip "$OUT/$EXE" || true ;;
  *) echo "unknown target $TARGET" >&2; exit 2 ;;
esac

cp sacd/COPYING "$OUT/COPYING-sacd_extract.txt"
printf '%s\n' "sacd_extract from https://github.com/EuFlo/sacd-ripper (commit $SACD_REF), GPL-2.0 (COPYING-sacd_extract.txt)," \
  "with libxml2 $XML_REF (MIT)$([ "$TARGET" = win-x64 ] && echo " and GNU libiconv $ICONV_VER (LGPL-2.1)"), built by KnA's release workflow" \
  "(build/build-sacd-extract.sh). KnA runs it as a separate program to read SACD ISO images." > "$OUT/SOURCE-sacd_extract.txt"
echo "built $OUT/$EXE"
