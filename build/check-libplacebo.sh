#!/usr/bin/env bash
# Runs KnA's libplacebo filters with an FFmpeg build and compares the pictures with the CPU's: a filter that is compiled
# in can still have no GPU to run on, or draw a wrong picture.
#
# Usage: build/check-libplacebo.sh <ffmpeg>     ($KNA_VULKAN_DEVICE as in KnA, e.g. llvmpipe)
# Fails when the filter is missing or a picture is wrong; without a Vulkan device (a machine without a GPU) it only warns,
# unless KNA_REQUIRE_VULKAN=1.
set -euo pipefail
FF="${1:?ffmpeg}"
TMP="$(mktemp -d)"; trap 'rm -rf "$TMP"' EXIT
VK=(-init_hw_device "vulkan=vk${KNA_VULKAN_DEVICE:+:$KNA_VULKAN_DEVICE}" -filter_hw_device vk)
"$FF" -hide_banner -filters 2>/dev/null > "$TMP/filters"
grep -q ' libplacebo ' "$TMP/filters" || { echo "::error::$FF has no libplacebo filter"; exit 1; }
export MVK_CONFIG_LOG_LEVEL="${MVK_CONFIG_LOG_LEVEL:-1}"   # as KnA does: errors only
device() { "$FF" -hide_banner -v verbose "${VK[@]}" -f lavfi -i testsrc2=size=64x64 -frames:v 1 -f null - > "$TMP/device" 2>&1; }
if ! device; then
  # GitHub's Intel Macs: the virtual GPU's driver has no Metal argument buffers and aborts when MoltenVK asks for them
  # (real Mac GPUs have them); without them the filters run there too
  export MVK_CONFIG_USE_METAL_ARGUMENT_BUFFERS=0
  if [ "$(uname -s)" = Darwin ] && device; then echo "Virtual GPU without Metal argument buffers: checked without them"
  else
    tail -5 "$TMP/device"
    if [ "${KNA_REQUIRE_VULKAN:-}" = 1 ]; then echo "::error::No working Vulkan device"; exit 1; fi
    echo "::warning::libplacebo is compiled in but was NOT run: this machine has no working Vulkan device"; exit 0
  fi
fi
grep -iE 'device [0-9]+ selected' "$TMP/device" | head -5 || true

# compare <name> <lowest PSNR> <source> <GPU filters> <CPU filters>
compare() {
  local psnr
  "$FF" -hide_banner -v info "${VK[@]}" -f lavfi -i "$3" -lavfi "split[a][b];[a]$4,format=yuv420p[g];[b]$5,format=yuv420p[c];[g][c]psnr" \
    -frames:v 3 -f null - > "$TMP/log" 2>&1 || { tail -20 "$TMP/log"; echo "::error::libplacebo, $1: failed"; exit 1; }
  psnr=$(sed -n 's/.*PSNR.*average:\([0-9.inf]*\).*/\1/p' "$TMP/log" | tail -1)
  awk -v p="$psnr" -v m="$2" 'BEGIN { exit !(p == "inf" || p + 0 >= m) }' || { echo "::error::libplacebo, $1: the picture is wrong (PSNR $psnr dB, at least $2 expected)"; exit 1; }
  echo "libplacebo, $1: OK (PSNR $psnr dB against the CPU)"
}
SDR="testsrc2=size=640x360:rate=24,format=yuv420p,setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709:range=tv"
HDR="testsrc2=size=640x360:rate=24,format=yuv420p10le,setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc:range=tv"
compare "EWA Lanczos ×2" 28 "$SDR" "libplacebo=w=1280:h=720:format=yuv420p:upscaler=ewa_lanczossharp:downscaler=mitchell" "scale=1280:720:flags=lanczos"
# a shader file as Anime4K's and FSRCNNX's: compiled at run time (GLSL → SPIR-V → Metal on a Mac)
printf '%s\n' '//!HOOK LUMA' '//!BIND HOOKED' '//!DESC KnA check' 'vec4 hook() { return vec4(1.0 - HOOKED_tex(HOOKED_pos).x, 0.0, 0.0, 1.0); }' > "$TMP/negative.glsl"
compare "shader file" 28 "$SDR" "libplacebo=format=yuv420p:custom_shader_path=$TMP/negative.glsl" "lutyuv=y=negval"
# HDR → SDR: tone mappers differ by design, so the averages of a 6×3 grid are compared with those of Mesa's lavapipe
hdr=$("$FF" -hide_banner -v error "${VK[@]}" -f lavfi -i "$HDR" -frames:v 1 -vf "libplacebo=tonemapping=spline:peak_detect=0:contrast_recovery=0:colorspace=bt709:color_primaries=bt709:color_trc=bt709:range=tv:format=yuv420p10le,scale=6:3:flags=area,format=rgb24" \
  -f rawvideo - | od -An -v -tu1 | tr -s ' \n' ' ')
want="67 111 12 144 188 89 158 208 210 63 113 116 98 141 224 141 185 255 102 137 34 150 185 82 179 205 214 80 107 115 102 134 215 140 173 253 103 134 37 151 182 84 179 205 211 79 105 111 70 138 210 123 190 255"
worst=$(printf '%s\n%s\n' "$hdr" "$want" | awk 'NR == 1 { n = split($0, a, " ") } NR == 2 { m = split($0, b, " "); w = n == m ? 0 : 999; for (i = 1; i <= m; i++) { d = a[i] - b[i]; if (d < 0) d = -d; if (d > w) w = d }; print w }')
[ "$worst" -le 6 ] || { echo "::error::libplacebo, HDR to SDR: wrong colours (off by $worst of 255): $hdr"; exit 1; }
echo "libplacebo, HDR to SDR: OK (at most $worst of 255 from the reference)"
# VideoToolbox's filters in the same chain hold FFmpeg's only filter device: libplacebo then opens the GPU by itself
if [ "$(uname -s)" = Darwin ]; then
  "$FF" -hide_banner -v error -f lavfi -i "$SDR" -vf "libplacebo=w=1280:h=720:format=yuv420p" -frames:v 3 -f null - > "$TMP/log" 2>&1 \
    || { tail -20 "$TMP/log"; echo "::error::libplacebo, without a device from FFmpeg: failed"; exit 1; }
  echo "libplacebo, without a device from FFmpeg: OK"
fi
