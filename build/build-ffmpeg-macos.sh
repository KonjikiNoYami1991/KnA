#!/usr/bin/env bash
# Builds a standalone FFmpeg + FFprobe for KnA.app (macOS arm64 / x86_64, native): every library KnA's features use is
# compiled from source as a static library and linked in, so the two programs need only macOS itself (system
# frameworks, libz, libbz2, libiconv). Homebrew's `ffmpeg` formula lacks libass (hardsubs), libsoxr, libvorbis, zimg,
# aom, rav1e, vvenc, OpenJPEG, Xvid and libbluray, and Homebrew no longer builds bottles for Intel Macs nor for
# macOS 14 (docs.brew.sh/Support-Tiers), so the Mac packages build their own, like BtbN's builds for Windows / Linux.
#
# Versions and SHA-256 checksums are those of Homebrew's formulae (formulae.brew.sh, 2026-12-28); build options follow
# the same formulae (x265 8/10/12-bit in one library as in x265's build/linux/multilib.sh, libvpx's target, libass
# with CoreText instead of fontconfig on macOS).
#
# libplacebo (EWA Lanczos, Anime4K, FSRCNNX, tone mapping, Dolby Vision profile 5) needs Vulkan: macOS has none, so
# MoltenVK (Khronos' own static library, Vulkan on top of Metal) is linked into the programs, with shaderc as the
# shader compiler. No Vulkan loader and no driver file (ICD) to install.
#
# Not included: fdk-aac (non-free: KnA ships the separate fdkaac program instead).
#
# Usage: build/build-ffmpeg-macos.sh <output-dir>
# Needs: Xcode command line tools, cmake, meson, ninja, nasm (x86_64), pkg-config, autoconf, automake, libtool, Rust
# (cargo; cargo-c is installed by the script). Runs on Linux too (without VideoToolbox / CoreText), to test the script.
set -euo pipefail
mkdir -p "${1:?output dir}"
OUT="$(cd "$1" && pwd)"
OS="$(uname -s)"
ARCH="$(uname -m)"
JOBS="$( (sysctl -n hw.ncpu || nproc) 2>/dev/null || echo 4)"
WORK="${KNA_FFMPEG_WORK:-$(mktemp -d)}"
[ -n "${KNA_FFMPEG_WORK:-}" ] || trap 'rm -rf "$WORK"' EXIT
PREFIX="$WORK/prefix"
mkdir -p "$PREFIX" "$WORK/src"
export MACOSX_DEPLOYMENT_TARGET="${MACOSX_DEPLOYMENT_TARGET:-15.0}"
export PKG_CONFIG_PATH="$PREFIX/lib/pkgconfig"
export PKG_CONFIG_LIBDIR="$PREFIX/lib/pkgconfig"   # never a system library by mistake
export PATH="$PREFIX/bin:$HOME/.cargo/bin:$PATH"
export CFLAGS="-O2 -fPIC" CXXFLAGS="-O2 -fPIC"
if [ "$OS" = Darwin ]; then CXXLIB=-lc++; else CXXLIB=-lstdc++; fi
log() { printf '\n==> %s\n' "$*"; }

sha256() { if command -v sha256sum >/dev/null; then sha256sum "$1" | cut -d' ' -f1; else shasum -a 256 "$1" | cut -d' ' -f1; fi; }

# fetch <name> <url> <sha256>: downloads, checks and unpacks into $WORK/src/<name> (top folder stripped)
fetch() {
  local name=$1 url=$2 sum=$3 file="$WORK/src/$1.archive"
  [ -d "$WORK/src/$name" ] && return
  # a host can be briefly unreachable (a DNS failure on a runner killed two builds): about four minutes of tries, then the next mirror
  local u ok=
  for u in $url; do curl -fsSL --retry 8 --retry-all-errors -o "$file" "$u" && { ok=1; break; }; done
  [ -n "$ok" ] || { echo "Download failed for $name ($url)" >&2; exit 1; }
  [ "$(sha256 "$file")" = "$sum" ] || { echo "Checksum mismatch for $name ($url)" >&2; exit 1; }
  mkdir -p "$WORK/src/$name"
  tar -xf "$file" -C "$WORK/src/$name" --strip-components 1
}

# git_at <name> <repo> <tag> <commit>: a shallow clone of a tag, checked against the commit Homebrew pins
# (a tag "-": only the commit is known)
git_at() {
  local name=$1 repo=$2 ref=$3 commit=$4
  [ -d "$WORK/src/$name" ] && return
  git clone -q --depth 1 --branch "$ref" "$repo" "$WORK/src/$name" 2>/dev/null \
    || { git init -q "$WORK/src/$name" && git -C "$WORK/src/$name" fetch -q --depth 1 "$repo" "$commit" && git -C "$WORK/src/$name" checkout -q FETCH_HEAD; }
  [ "$(git -C "$WORK/src/$name" rev-parse HEAD)" = "$commit" ] || { echo "Unexpected commit for $name" >&2; exit 1; }
}

CMAKE=(-DCMAKE_BUILD_TYPE=Release -DCMAKE_INSTALL_PREFIX="$PREFIX" -DCMAKE_PREFIX_PATH="$PREFIX" -DCMAKE_INSTALL_LIBDIR=lib
       -DBUILD_SHARED_LIBS=OFF -DCMAKE_POSITION_INDEPENDENT_CODE=ON -DCMAKE_POLICY_VERSION_MINIMUM=3.5 -G Ninja)
# quiet <command...>: its output only when it fails (ninja and meson write the compiler's errors to stdout)
quiet() { "$@" > "$WORK/step.log" 2>&1 || { local e=$?; echo "Failed: $*" >&2; tail -n 60 "$WORK/step.log" >&2; return $e; }; }
cm() { local s=$1; shift; quiet cmake -S "$s" -B "$s/kna-build" "${CMAKE[@]}" "$@" && quiet cmake --build "$s/kna-build" -j "$JOBS" && quiet cmake --install "$s/kna-build"; }
ms() { local s=$1; shift; quiet meson setup "$s/kna-build" "$s" --prefix="$PREFIX" --libdir=lib --buildtype=release --default-library=static "$@" && quiet meson compile -C "$s/kna-build" && quiet meson install -C "$s/kna-build"; }
ac() { local s=$1; shift; (cd "$s" && quiet ./configure --prefix="$PREFIX" --disable-shared --enable-static "$@" && quiet make -j "$JOBS" && quiet make install); }

S="$WORK/src"

# ---------------------------------------------------------------- tools
if [ "$ARCH" = x86_64 ] && ! command -v nasm >/dev/null; then
  log nasm
  fetch nasm https://www.nasm.us/pub/nasm/releasebuilds/3.02/nasm-3.02.tar.xz 87336eba53b4acfe917424ab5d500d2b0054d9f5148d35c2273ccf2cfb712f0d
  (cd "$S/nasm" && ./configure --prefix="$PREFIX" >/dev/null && make -j "$JOBS" >/dev/null && make install >/dev/null)
fi
# cargo-c follows the newest Rust: the runner's own toolchain may be older
if command -v rustup >/dev/null; then rustup -q toolchain install stable --profile minimal >/dev/null 2>&1 && rustup -q default stable >/dev/null 2>&1 || true; fi
command -v cargo-cinstall >/dev/null || { log cargo-c; cargo install -q --locked cargo-c --features vendored-openssl; }   # no system OpenSSL needed

# ---------------------------------------------------------------- audio
log "lame, ogg, vorbis, opus, soxr"
fetch lame https://downloads.sourceforge.net/project/lame/lame/4.1/lame-4.1.tar.gz 9e429838b6f7d222c1c8b13aba22adf51a3dbb5e85ef835a1a9dc3d17967bb11
ac "$S/lame" --disable-frontend --disable-decoder
fetch ogg "https://ftp.osuosl.org/pub/xiph/releases/ogg/libogg-1.3.6.tar.gz https://downloads.xiph.org/releases/ogg/libogg-1.3.6.tar.gz" 83e6704730683d004d20e21b8f7f55dcb3383cdf84c0daedf30bde175f774638
ac "$S/ogg"
fetch vorbis "https://ftp.osuosl.org/pub/xiph/releases/vorbis/libvorbis-1.3.7.tar.xz https://downloads.xiph.org/releases/vorbis/libvorbis-1.3.7.tar.xz" b33cc4934322bcbf6efcbacf49e3ca01aadbea4114ec9589d1b1e9d20f72954b
# as Homebrew's formula: the flag is refused by Xcode 16's linker ("ld: unknown options: -force_cpusubtype_ALL")
perl -pi -e 's/ -force_cpusubtype_ALL//g' "$S/vorbis/configure"
ac "$S/vorbis" --disable-docs --disable-examples --with-ogg="$PREFIX"
fetch opus "https://ftp.osuosl.org/pub/xiph/releases/opus/opus-1.6.1.tar.gz https://downloads.xiph.org/releases/opus/opus-1.6.1.tar.gz" 6ffcb593207be92584df15b32466ed64bbec99109f007c82205f0194572411a1
ac "$S/opus" --disable-doc --disable-extra-programs
fetch soxr https://downloads.sourceforge.net/project/soxr/soxr-0.1.3-Source.tar.xz b111c15fdc8c029989330ff559184198c161100a59312f5dc19ddeb9b5a15889
cm "$S/soxr" -DWITH_OPENMP=OFF -DBUILD_TESTS=OFF -DBUILD_EXAMPLES=OFF -DWITH_LSR_BINDINGS=OFF

# ---------------------------------------------------------------- subtitles (libass)
log "freetype, fribidi, harfbuzz, libass"
fetch freetype https://downloads.sourceforge.net/project/freetype/freetype2/2.15.0/freetype-2.15.0.tar.xz 93cd47eb719c325107f2d3cf087d06299e944c3b48a40b55537302304dea1dd5
ms "$S/freetype" -Dharfbuzz=disabled -Dpng=disabled -Dbrotli=disabled -Dbzip2=disabled -Dzlib=internal -Dtests=disabled
fetch fribidi https://github.com/fribidi/fribidi/releases/download/v1.0.18/fribidi-1.0.18.tar.xz 1de5e8073d035388b71d0b2d452b1da1f8caeea8a7702997b401fe1b6250727f
ms "$S/fribidi" -Ddocs=false -Dbin=false -Dtests=false
fetch harfbuzz https://github.com/harfbuzz/harfbuzz/releases/download/15.2.0/harfbuzz-15.2.0.tar.xz e2ec49090744383cdbe7df808c1cedaafba06a97be8dc4211fe546ba585f12cb
ms "$S/harfbuzz" -Dfreetype=enabled -Dglib=disabled -Dgobject=disabled -Dcairo=disabled -Dicu=disabled -Dchafa=disabled \
  -Dtests=disabled -Ddocs=disabled -Dutilities=disabled -Dintrospection=disabled
fetch libass https://github.com/libass/libass/releases/download/0.17.5/libass-0.17.5.tar.xz 2dca25c0e0c837ddf00b52011b3f82cac1e4ddd3ad018227806b0c2288864acc
if [ "$OS" = Darwin ]; then ac "$S/libass" --disable-fontconfig --disable-libunibreak
else ac "$S/libass" --disable-fontconfig --disable-require-system-font-provider --disable-libunibreak; fi

# ---------------------------------------------------------------- video
log "x264"
git_at x264 https://code.videolan.org/videolan/x264.git stable b35605ace3ddf7c1a5d67a2eb553f034aef41d55
(cd "$S/x264" && ./configure --prefix="$PREFIX" --enable-static --enable-pic --disable-cli >/dev/null && make -j "$JOBS" >/dev/null && make install >/dev/null)

log "x265 (8, 10 and 12-bit in one library)"
fetch x265 https://github.com/Multicorewareinc/x265/releases/download/4.4/x265_4.4.tar.gz b33b181351b004994cc02a92b4d24f389c2d666caf5edb8a96a43422e0989aee
x="$S/x265"
hb=(-DHIGH_BIT_DEPTH=ON -DEXPORT_C_API=OFF -DENABLE_SHARED=OFF -DENABLE_CLI=OFF)
[ "$OS" = Linux ] && [ "$ARCH" = aarch64 ] && hb+=(-DENABLE_SVE2=OFF)
cmake -S "$x/source" -B "$x/10bit" "${CMAKE[@]}" "${hb[@]}" -DENABLE_HDR10_PLUS=ON >/dev/null && cmake --build "$x/10bit" -j "$JOBS" >/dev/null
cmake -S "$x/source" -B "$x/12bit" "${CMAKE[@]}" "${hb[@]}" -DMAIN12=ON >/dev/null && cmake --build "$x/12bit" -j "$JOBS" >/dev/null
mkdir -p "$x/8bit" && cp "$x/10bit/libx265.a" "$x/8bit/libx265_main10.a" && cp "$x/12bit/libx265.a" "$x/8bit/libx265_main12.a"
cmake -S "$x/source" -B "$x/8bit" "${CMAKE[@]}" -DENABLE_SHARED=OFF -DENABLE_CLI=OFF -DENABLE_HDR10_PLUS=ON -DLINKED_10BIT=ON -DLINKED_12BIT=ON \
  -DEXTRA_LINK_FLAGS=-L. "-DEXTRA_LIB=x265_main10.a;x265_main12.a" >/dev/null
cmake --build "$x/8bit" -j "$JOBS" >/dev/null
(cd "$x/8bit" && mv libx265.a libx265_main.a \
  && if [ "$OS" = Darwin ]; then libtool -static -o libx265.a libx265_main.a libx265_main10.a libx265_main12.a 2>/dev/null
     else printf 'create libx265.a\naddlib libx265_main.a\naddlib libx265_main10.a\naddlib libx265_main12.a\nsave\nend\n' | ar -M; fi)
cmake --install "$x/8bit" >/dev/null
# x265.pc lists only -lx265: the C++ runtime is added to FFmpeg's link below

log "dav1d, svt-av1, aom, rav1e, vpx, vvenc"
fetch dav1d https://code.videolan.org/videolan/dav1d/-/archive/1.5.5/dav1d-1.5.5.tar.bz2 afc5378daba30eafd11d7b4f0ec863270d7b175f38393a2e1e0ff76f3a45c8b9
ms "$S/dav1d" -Denable_tools=false -Denable_tests=false
fetch svtav1 https://gitlab.com/AOMediaCodec/SVT-AV1/-/archive/v4.3.0/SVT-AV1-v4.3.0.tar.bz2 9223ce06e6172ad41357ed23b3b00f036e03794b86b0e20ea9ccb3f648b8955d
cm "$S/svtav1" -DBUILD_APPS=OFF -DBUILD_TESTING=OFF
git_at aom https://aomedia.googlesource.com/aom.git v3.15.3 b141d9c45db236335351c8a4b2a14b3ade27c937
cmake -S "$S/aom" -B "$S/aom-build" "${CMAKE[@]}" -DENABLE_DOCS=OFF -DENABLE_EXAMPLES=OFF -DENABLE_TESTDATA=OFF -DENABLE_TESTS=OFF -DENABLE_TOOLS=OFF >/dev/null \
  && cmake --build "$S/aom-build" -j "$JOBS" >/dev/null && cmake --install "$S/aom-build" >/dev/null
fetch rav1e https://github.com/xiph/rav1e/archive/refs/tags/v0.8.1.tar.gz 06d1523955fb6ed9cf9992eace772121067cca7e8926988a1ee16492febbe01e
(cd "$S/rav1e" && cargo cinstall --release --library-type=staticlib --prefix="$PREFIX" --libdir="$PREFIX/lib" --jobs "$JOBS" >/dev/null)
fetch vpx https://github.com/webmproject/libvpx/archive/refs/tags/v1.17.0.tar.gz 1020f184046187baa2985dbde38e0691f49c44088bca7a1842b0236c6081dc0a
vpx=(--prefix="$PREFIX" --disable-dependency-tracking --disable-examples --disable-unit-tests --disable-docs --disable-tools --enable-pic
     --enable-runtime-cpu-detect --enable-static --disable-shared --enable-vp9-highbitdepth)
[ "$OS" = Darwin ] && vpx+=(--target="$ARCH-darwin$(uname -r | cut -d. -f1)-gcc")
mkdir -p "$S/vpx/kna-build" && (cd "$S/vpx/kna-build" && ../configure "${vpx[@]}" >/dev/null && make -j "$JOBS" >/dev/null && make install >/dev/null)
fetch vvenc https://github.com/fraunhoferhhi/vvenc/archive/refs/tags/v1.14.0.tar.gz dd43d061d59dbc0d9b9ae5b99cb40672877dd811646228938f065798939ee174
cm "$S/vvenc" -DVVENC_INSTALL_FULLFEATURE_APP=OFF -DVVENC_LIBRARY_ONLY=ON -DVVENC_ENABLE_LINK_TIME_OPT=OFF

# ---------------------------------------------------------------- filters, pictures, discs
log "zimg, vmaf, webp, openjpeg, xvid, libbluray, libdvdread, libdvdnav"
fetch zimg https://github.com/sekrit-twc/zimg/archive/refs/tags/release-3.0.6.tar.gz be89390f13a5c9b2388ce0f44a5e89364a20c1c57ce46d382b1fcc3967057577
(cd "$S/zimg" && ./autogen.sh >/dev/null 2>&1) && ac "$S/zimg"
fetch vmaf https://github.com/Netflix/vmaf/archive/refs/tags/v3.2.1.tar.gz 5df7386911bc15fd1ca783132528748d219768ae4fc5f8e0b61184f041648092
ms "$S/vmaf/libvmaf" -Denable_tests=false -Denable_docs=false -Dbuilt_in_models=true -Denable_float=true
fetch webp https://storage.googleapis.com/downloads.webmproject.org/releases/webp/libwebp-1.6.0.tar.gz e4ab7009bf0629fd11982d4c2aa83964cf244cffba7347ecd39019a9e38c4564
cm "$S/webp" -DWEBP_BUILD_ANIM_UTILS=OFF -DWEBP_BUILD_CWEBP=OFF -DWEBP_BUILD_DWEBP=OFF -DWEBP_BUILD_GIF2WEBP=OFF -DWEBP_BUILD_IMG2WEBP=OFF \
  -DWEBP_BUILD_VWEBP=OFF -DWEBP_BUILD_WEBPINFO=OFF -DWEBP_BUILD_WEBPMUX=OFF -DWEBP_BUILD_EXTRAS=OFF
fetch openjpeg https://github.com/uclouvain/openjpeg/archive/refs/tags/v2.5.4.tar.gz a695fbe19c0165f295a8531b1e4e855cd94d0875d2f88ec4b61080677e27188a
cm "$S/openjpeg" -DBUILD_CODEC=OFF -DBUILD_TESTING=OFF
fetch xvid https://downloads.xvid.com/downloads/xvidcore-1.3.7.tar.bz2 aeeaae952d4db395249839a3bd03841d6844843f5a4f84c271ff88f7aa1acff7
# shellcheck disable=SC2046   # no word at all outside macOS: quoted, configure would get an empty argument
(cd "$S/xvid/build/generic" && ./configure --prefix="$PREFIX" $([ "$OS" = Darwin ] && echo --disable-assembly) >/dev/null && make >/dev/null && make install >/dev/null)
rm -f "$PREFIX"/lib/libxvidcore.so* "$PREFIX"/lib/libxvidcore*.dylib   # link the static one
fetch bluray https://download.videolan.org/videolan/libbluray/1.5.0/libbluray-1.5.0.tar.xz f676408e91a5d321abf8b8d4dfdae36205c297dab5c54c3ec519639025f474a2
ms "$S/bluray" -Dbdj_jar=disabled -Dfontconfig=disabled -Dfreetype=disabled -Dlibxml2=disabled -Denable_tools=false
# DVD images and folders (FFmpeg's dvdvideo demuxer needs both). libdvdcss is not linked: libdvdread looks for the user's own
# copy when it opens a protected disc (its meson.build: "loaded dynamically if it is not found or requested")
fetch dvdread https://download.videolan.org/pub/videolan/libdvdread/7.1.1/libdvdread-7.1.1.tar.xz a0d47876548bec806774bbf8dbf20bb19ba139464383156b32eb8e59915b90a9
ms "$S/dvdread" -Dlibdvdcss=disabled
fetch dvdnav https://download.videolan.org/pub/videolan/libdvdnav/7.0.0/libdvdnav-7.0.0.tar.xz a2a18f5ad36d133c74bf9106b6445806fa253b09141a46392550394b647b221e
ms "$S/dvdnav"
rm -f "$PREFIX"/lib/*.dylib "$PREFIX"/lib/*.so "$PREFIX"/lib/*.so.*   # static libraries only

# ---------------------------------------------------------------- libplacebo (Vulkan through MoltenVK)
log "shaderc, lcms2, MoltenVK, libplacebo"
# revisions: shaderc's own DEPS file; one library with glslang and SPIRV-Tools inside (libshaderc_combined.a)
git_at shaderc https://github.com/google/shaderc.git v2026.5 a990be083b48bd2357fe0c2db553ca92ac125494
git_at shaderc/third_party/glslang https://github.com/KhronosGroup/glslang.git - d1af4663be4afac702c852479b233a93272165b9
git_at shaderc/third_party/spirv-headers https://github.com/KhronosGroup/SPIRV-Headers.git - fb1379425b16e58dcbdda7be0f8604a7f5cdce78
git_at shaderc/third_party/spirv-tools https://github.com/KhronosGroup/SPIRV-Tools.git - bae21b0eccf2959ae63addd37723403a30eb1070
# as Homebrew's formula (google/shaderc#1413): nothing of glslang / SPIRV-Tools is installed on its own
perl -pi -e 's/\$\{SHADERC_SKIP_INSTALL\}/ON/; s/^\s*set\(GLSLANG_ENABLE_INSTALL .*\n//' "$S/shaderc/third_party/CMakeLists.txt"
cm "$S/shaderc" -DSHADERC_SKIP_TESTS=ON -DSHADERC_SKIP_EXAMPLES=ON -DSHADERC_SKIP_COPYRIGHT_CHECK=ON
cp "$PREFIX/lib/pkgconfig/shaderc_combined.pc" "$PREFIX/lib/pkgconfig/shaderc.pc"
rm -f "$PREFIX/bin/glslc"   # with it FFmpeg would also build its *_vulkan filters, which KnA does not use
fetch lcms2 https://downloads.sourceforge.net/project/lcms/lcms/2.20/lcms2-2.20.tar.gz 18ff5504fa9cc8a2b1f3591180d90ead16c8a2ea78e530523b46eab70e1ca6b9
ac "$S/lcms2" --without-jpeg --without-tiff
git_at libplacebo https://code.videolan.org/videolan/libplacebo.git v7.387.0 275f7dea27924cdd34ab2e6c20e448b6bc4fab65
git -C "$S/libplacebo" submodule -q update --init --depth 1 3rdparty/jinja 3rdparty/markupsafe 3rdparty/fast_float 3rdparty/Vulkan-Headers
VKH="$S/libplacebo/3rdparty/Vulkan-Headers"
cp -R "$VKH/include/." "$PREFIX/include/"
VK_VERSION="1.4.$(sed -n 's/^#define VK_HEADER_VERSION \([0-9]*\).*/\1/p' "$VKH/include/vulkan/vulkan_core.h")"
vklibs=''; vkframeworks=''; procaddr=disabled
if [ "$OS" = Darwin ]; then
  fetch moltenvk https://github.com/KhronosGroup/MoltenVK/releases/download/v1.4.2/MoltenVK-macos.tar f95765a6229cb7b915990a2890ce12ebe36a730b021545d3d52ae69ce4c4024e
  lipo "$S/moltenvk/MoltenVK/static/MoltenVK.xcframework/macos-arm64_x86_64/libMoltenVK.a" -thin "$ARCH" -output "$PREFIX/lib/libvulkan.a"
  # named libvulkan: with --enable-vulkan-static FFmpeg 9.1's configure asks pkg-config in a way that never succeeds
  # ("defined VK_VERSION_1_3" taken for a function) and falls back to a plain -lvulkan, so the frameworks go in --extra-libs
  for f in Metal Foundation QuartzCore CoreGraphics IOSurface IOKit AppKit; do vkframeworks="$vkframeworks -Wl,-framework,$f"; done
  vkframeworks="$vkframeworks -lobjc"
  vklibs="-L$PREFIX/lib -lvulkan$vkframeworks -lc++"
  procaddr=enabled
fi
printf '%s\n' "Name: vulkan" "Description: Vulkan (MoltenVK on macOS; elsewhere the system's loader, opened when used)" \
  "Version: $VK_VERSION" "Cflags: -I$PREFIX/include" "Libs: $vklibs" > "$PREFIX/lib/pkgconfig/vulkan.pc"
# the same as in FFmpeg below, for a libplacebo that opens the GPU by itself (VideoToolbox filters in the same chain hold
# FFmpeg's only filter device): the feature is not asked for, so no format is used for host copies (its extension stays in
# the lists, which a static assertion keeps equal)
if [ "$OS" = Darwin ]; then
  perl -ni -e 'print unless /^\s*\.hostImageCopy = true,$/' "$S/libplacebo/src/vulkan/context.c"
  if grep -q 'hostImageCopy = true' "$S/libplacebo/src/vulkan/context.c"; then echo "hostImageCopy still in libplacebo" >&2; exit 1; fi
fi
ms "$S/libplacebo" -Dvulkan=enabled -Dvk-proc-addr=$procaddr -Dshaderc=enabled -Dglslang=disabled -Dlcms=enabled -Dopengl=disabled \
  -Dd3d11=disabled -Dlibdovi=disabled -Ddovi=enabled -Dunwind=disabled -Dxxhash=disabled -Ddemos=false -Dtests=false

# ---------------------------------------------------------------- FFmpeg
log "FFmpeg"
FF_VERSION=9.1
fetch ffmpeg https://ffmpeg.org/releases/ffmpeg-$FF_VERSION.tar.xz 1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433
# VK_EXT_host_image_copy off on a Mac: with it libplacebo asks for pictures the CPU can write to, and MoltenVK 1.4.2 copies
# their still empty memory into each new one (MVKImagePlane::updateMTLTextureContent), where Apple's virtual GPU driver
# ends FFmpeg with a segmentation fault. Without it pictures are uploaded through a buffer, as everywhere else.
if [ "$OS" = Darwin ]; then
  perl -ni -e 'print unless /^\s*\{ VK_EXT_HOST_IMAGE_COPY_EXTENSION_NAME,\s+FF_VK_EXT_HOST_IMAGE_COPY\s+\},/' "$S/ffmpeg/libavutil/hwcontext_vulkan.c"
  if grep -q '{ VK_EXT_HOST_IMAGE_COPY_EXTENSION_NAME,' "$S/ffmpeg/libavutil/hwcontext_vulkan.c"; then echo "VK_EXT_host_image_copy still in FFmpeg" >&2; exit 1; fi
fi
ff=(--prefix="$PREFIX" --pkg-config-flags=--static --enable-gpl --enable-version3 --disable-shared --enable-static
    --disable-ffplay --disable-doc --disable-debug --enable-pthreads
    # autodetected libraries the user's Mac may lack: on Intel runners Homebrew lives in /usr/local, the compiler's
    # default search path, and FFmpeg picked up its liblzma and libX11 (the otool check below stopped the build)
    --disable-lzma --disable-xlib --disable-libxcb --disable-sdl2
    --enable-libass --enable-libfreetype --enable-libfribidi --enable-libharfbuzz
    --enable-libmp3lame --enable-libopus --enable-libvorbis --enable-libsoxr
    --enable-libx264 --enable-libx265 --enable-libdav1d --enable-libsvtav1 --enable-libaom --enable-librav1e --enable-libvpx
    --enable-libvvenc --enable-libzimg --enable-libvmaf --enable-libwebp --enable-libopenjpeg --enable-libxvid --enable-libbluray
    --enable-libdvdread --enable-libdvdnav
    --enable-vulkan --enable-libplacebo
    # MoltenVK has no Vulkan Video: neither these encoders nor "-hwaccel auto" may ever pick it
    '--disable-encoder=*_vulkan' '--disable-hwaccel=*_vulkan'
    --extra-cflags="-I$PREFIX/include" --extra-ldflags="-L$PREFIX/lib" --extra-libs="$CXXLIB -lm -lpthread$vkframeworks")
if [ "$OS" = Darwin ]; then ff+=(--enable-videotoolbox --enable-audiotoolbox --enable-vulkan-static); [ "$ARCH" = arm64 ] && ff+=(--enable-neon); fi
(cd "$S/ffmpeg" && ./configure "${ff[@]}" > "$WORK/ffmpeg-configure.log" 2>&1 || { tail -40 "$S/ffmpeg/ffbuild/config.log"; tail -5 "$WORK/ffmpeg-configure.log"; exit 1; })
(cd "$S/ffmpeg" && make -j "$JOBS" >/dev/null && make install >/dev/null)

cp "$PREFIX/bin/ffmpeg" "$PREFIX/bin/ffprobe" "$OUT/"
strip "$OUT/ffmpeg" "$OUT/ffprobe" 2>/dev/null || true
cp "$S/ffmpeg/COPYING.GPLv3" "$OUT/LICENSE-ffmpeg.txt"
printf '%s\n' "FFmpeg $FF_VERSION (https://ffmpeg.org, GPL v3) built for KnA by build/build-ffmpeg-macos.sh, static, with:" \
  "x264 r3222, x265 4.4 (8/10/12-bit), dav1d 1.5.5, SVT-AV1 4.3.0, aom 3.15.3, rav1e 0.8.1, libvpx 1.17.0, vvenc 1.14.0," \
  "LAME 4.1, Opus 1.6.1, libogg 1.3.6, libvorbis 1.3.7, soxr 0.1.3, libass 0.17.5, FreeType 2.15.0, FriBidi 1.0.18," \
  "HarfBuzz 15.2.0, zimg 3.0.6, libvmaf 3.2.1, libwebp 1.6.0, OpenJPEG 2.5.4, Xvid 1.3.7, libbluray 1.5.0, libdvdread 7.1.1, libdvdnav 7.0.0 (GPL v2+)," \
  "libplacebo 7.387.0 (LGPL v2.1+), shaderc 2026.5 (Apache 2.0), Little CMS 2.20 (MIT), MoltenVK 1.4.2 (Khronos' build, Apache 2.0)." \
  "One change to the sources of FFmpeg and libplacebo: VK_EXT_host_image_copy is not used (the script says why)." \
  "KnA runs it as a separate program." > "$OUT/SOURCE.txt"
# Only the system's own libraries may be loaded
if [ "$OS" = Darwin ]; then
  if otool -L "$OUT/ffmpeg" "$OUT/ffprobe" | tail -n +2 | grep -v -E '^\S|/System/Library/|/usr/lib/'; then echo "Non-system library linked" >&2; exit 1; fi
fi
"$OUT/ffmpeg" -hide_banner -version | head -1
for need in libass libsoxr libvorbis libx265 libzimg libvmaf libplacebo libbluray libdvdnav; do
  "$OUT/ffmpeg" -hide_banner -buildconf | grep -q -- "--enable-$need" || { echo "FFmpeg built without $need" >&2; exit 1; }
done
