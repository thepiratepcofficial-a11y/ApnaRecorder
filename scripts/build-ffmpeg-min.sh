#!/usr/bin/env bash
# Builds a small, static, LGPL ffmpeg.exe (Windows x64) that contains only what
# ApnaRecorder uses. Runs on Ubuntu 24.04 (GitHub Actions "ubuntu-24.04").
#   sudo apt-get install -y mingw-w64 nasm cmake make git pkg-config
#   scripts/build-ffmpeg-min.sh <output-folder>
# No GPL or non-free part is enabled. Every source is pinned to a release tag.
set -euo pipefail

OUT="$(mkdir -p "${1:-publish/ffmpeg}" && cd "${1:-publish/ffmpeg}" && pwd)"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
WORK="${FFMPEG_WORK:-$ROOT/.ffmpeg-build}"
PREFIX="$WORK/prefix"
HOST=x86_64-w64-mingw32
JOBS="$(nproc)"

FFMPEG_TAG=n9.1
VPL_TAG=v2023.4.0            # Intel Quick Sync loader (also finds old 4th-gen drivers)
NVENC_TAG=n13.0.19.1
AMF_TAG=v1.5.3
OPENH264_TAG=v2.6.0
MINGW_HEADERS_TAG=v14.0.0    # Ubuntu's headers are too old for Windows.Graphics.Capture

mkdir -p "$WORK" "$PREFIX"
cd "$WORK"

get() { # url tag folder [sparse-path]
  [ -d "$3" ] && return 0
  if [ -n "${4:-}" ]; then
    git -c advice.detachedHead=false clone -q --depth 1 -b "$2" --filter=blob:none --sparse "$1" "$3"
    git -C "$3" sparse-checkout set "$4"
  else
    git -c advice.detachedHead=false clone -q --depth 1 -b "$2" "$1" "$3"
  fi
}
get https://github.com/mingw-w64/mingw-w64 "$MINGW_HEADERS_TAG" mingw mingw-w64-headers
get https://github.com/intel/libvpl "$VPL_TAG" vpl
get https://github.com/FFmpeg/nv-codec-headers "$NVENC_TAG" nvenc
get https://github.com/GPUOpen-LibrariesAndSDKs/AMF "$AMF_TAG" amf amf/public/include
get https://github.com/cisco/openh264 "$OPENH264_TAG" openh264
get https://github.com/FFmpeg/FFmpeg "$FFMPEG_TAG" ffmpeg

echo "== Windows headers"
mkdir -p hdr && (cd hdr && ../mingw/mingw-w64-headers/configure --host=$HOST --prefix="$WORK/mingw-inc" >/dev/null && make -s install >/dev/null)
rm -f "$WORK"/mingw-inc/include/pthread_*.h   # empty stubs that would hide the real winpthreads headers

echo "== encoder headers"
make -s -C nvenc PREFIX="$PREFIX" install >/dev/null
mkdir -p "$PREFIX/include/AMF" && cp -r amf/amf/public/include/* "$PREFIX/include/AMF/"

echo "== libvpl"
cat > cross.cmake <<EOF
set(CMAKE_SYSTEM_NAME Windows)
set(CMAKE_SYSTEM_PROCESSOR x86_64)
set(CMAKE_C_COMPILER $HOST-gcc-posix)
set(CMAKE_CXX_COMPILER $HOST-g++-posix)
set(CMAKE_RC_COMPILER $HOST-windres)
EOF
cmake -S vpl -B vpl-build -DCMAKE_TOOLCHAIN_FILE="$WORK/cross.cmake" \
  -DCMAKE_INSTALL_PREFIX="$PREFIX" -DCMAKE_INSTALL_LIBDIR=lib -DCMAKE_BUILD_TYPE=Release \
  -DBUILD_SHARED_LIBS=OFF -DBUILD_TESTS=OFF -DBUILD_EXAMPLES=OFF -DBUILD_TOOLS=OFF >/dev/null
cmake --build vpl-build -j"$JOBS" >/dev/null
cmake --install vpl-build >/dev/null

echo "== OpenH264"
make -s -C openh264 -j"$JOBS" OS=mingw_nt ARCH=x86_64 \
  CC=$HOST-gcc-posix CXX=$HOST-g++-posix AR=$HOST-ar PREFIX="$PREFIX" install-static >/dev/null 2>&1

echo "== FFmpeg $FFMPEG_TAG"
cd ffmpeg
git checkout -q . && git clean -fdq libavfilter && git apply "$ROOT"/scripts/ffmpeg-patches/*.patch
export PKG_CONFIG_LIBDIR="$PREFIX/lib/pkgconfig"
./configure \
  --arch=x86_64 --target-os=mingw32 --cross-prefix=$HOST- \
  --cc=$HOST-gcc-posix --cxx=$HOST-g++-posix --pkg-config=pkg-config --pkg-config-flags=--static \
  --extra-cflags="-isystem $WORK/mingw-inc/include -I$PREFIX/include" \
  --extra-cxxflags="-isystem $WORK/mingw-inc/include -I$PREFIX/include" \
  --extra-ldflags="-static -L$PREFIX/lib" \
  --enable-static --disable-shared --disable-debug --enable-stripping --disable-doc \
  --disable-ffplay --disable-ffprobe --disable-network --disable-autodetect \
  --enable-w32threads --enable-d3d11va --enable-dxva2 --enable-mediafoundation \
  --enable-libvpl --enable-ffnvcodec --enable-nvenc --enable-amf --enable-libopenh264 \
  --disable-encoders --disable-muxers --disable-filters --disable-indevs --disable-outdevs \
  --disable-protocols --disable-hwaccels \
  --enable-encoder=h264_qsv,h264_nvenc,h264_amf,h264_mf,libopenh264,aac,mp3_mf,pcm_s16le,bmp,mjpeg,gif,rawvideo,wrapped_avframe \
  --enable-muxer=mp4,ipod,mov,mp3,wav,gif,null,rawvideo,pcm_s16le,segment,image2pipe,framemd5 \
  --enable-indev=lavfi,dshow,gdigrab \
  --enable-protocol=file,pipe \
  --enable-filter=ddagrab,gfxcapture,scale_d3d11,hwdownload,hwupload,hwmap,scale,format,fps,crop,pad,setsar,setparams,setpts,settb,overlay,concat,trim,atrim,asetpts,zoompan,color,anullsrc,testsrc2,sine,aresample,aformat,anull,null,volume,adelay,amix,apad,split,asplit,xfade,fade,afade,lut3d,transpose,hflip,vflip,gblur,tpad,loop,atempo,afftdn,sidechaincompress,alimiter,palettegen,paletteuse,arnndn,asetnsamples,highpass,equalizer,agate,dynaudnorm,acompressor,pan,colorchannelmixer,alphamerge,apnapointer \
  > configure.log 2>&1 || { tail -n 30 ffbuild/config.log; exit 1; }
for need in DDAGRAB_FILTER GFXCAPTURE_FILTER SCALE_D3D11_FILTER ZOOMPAN_FILTER OVERLAY_FILTER H264_QSV_ENCODER H264_MF_ENCODER GIF_ENCODER DSHOW_INDEV XFADE_FILTER LUT3D_FILTER SIDECHAINCOMPRESS_FILTER AFFTDN_FILTER ARNNDN_FILTER DYNAUDNORM_FILTER APNAPOINTER_FILTER ALPHAMERGE_FILTER; do
  grep -q "^CONFIG_$need=yes" ffbuild/config.mak || { echo "FFmpeg was configured without $need"; exit 1; }
done
make -j"$JOBS" ffmpeg.exe > make.log 2>&1 || { tail -n 30 make.log; exit 1; }

cp ffmpeg.exe "$OUT/ffmpeg.exe"
cp COPYING.LGPLv2.1 "$OUT/FFMPEG-LICENSE.txt"
cp ../vpl/LICENSE "$OUT/LIBVPL-LICENSE.txt"
cp ../openh264/LICENSE "$OUT/OPENH264-LICENSE.txt"
{
  echo "This ffmpeg.exe is a separate program under the LGPL v2.1 or later."
  echo "Source: https://github.com/FFmpeg/FFmpeg tag $FFMPEG_TAG"
  echo "Build script and patches: scripts/build-ffmpeg-min.sh and scripts/ffmpeg-patches in the ApnaRecorder repository."
  echo "Quick Sync loader: https://github.com/intel/libvpl $VPL_TAG (MIT). OpenH264: https://github.com/cisco/openh264 $OPENH264_TAG (BSD-2-Clause)."
} > "$OUT/FFMPEG-SOURCE.txt"
ls -l "$OUT"
