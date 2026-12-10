#!/bin/bash
# Builds the minimal static ffmpeg.exe (teacher) and ffplay.exe (students) used by the installers.
# Run from an MSYS2 MINGW64 shell for the 64-bit build (-> installer/tools) or a MINGW32 shell for the 32-bit one
# (-> installer/tools/x86); msvcrt runtime, so the binaries also run on Windows 7. Packages:
#   pacman -S --needed make diffutils nasm tar mingw-w64-x86_64-{gcc,pkgconf,x264,SDL2,libvpl,amf-headers,ffnvcodec-headers,zlib}
#   pacman -S --needed mingw-w64-i686-{gcc,pkgconf,SDL2,zlib}   (32-bit; also needs the 64-bit amf/ffnvcodec headers)
# MSYS2 has no 32-bit x264/libvpl/AMF/NVENC packages: for MINGW32 give the x264 source (stable branch) as the third
# argument; it is built static next to the objects, the header-only AMF/NVENC SDKs are copied from /mingw64, and
# QSV (libvpl) is left out, so 32-bit PCs encode with libx264 / h264_mf / h264_amf / h264_nvenc.
# Usage: build-ffmpeg.sh <ffmpeg source dir> [object dir] [x264 source dir, MINGW32 only]
# Only what ScreenCaster / ViewerController use is enabled (~100 MB -> a few MB per exe):
#   capture  gdigrab (Windows 7) and ddagrab through lavfi (8+)
#   encode   libx264 (software, always works) + h264_qsv / h264_amf / h264_nvenc / h264_mf (hardware, probed at
#            runtime; missing GPU or driver -> the probe fails and the app stays on libx264)
#   stream   H.264 in MPEG-TS over a pipe; ffplay decodes it and shows it through SDL2
#   watch    the teacher's ffmpeg decodes a student's stream to raw BGRA frames on a pipe (StudentViewer)
set -euo pipefail

src=$(realpath "${1:?usage: build-ffmpeg.sh <ffmpeg source dir> [object dir] [x264 source dir]}")
out=$(dirname "$(realpath "$0")")
case "${MSYSTEM:-}" in
    MINGW64) arch=x86_64; obj=${2:-$src/../ffmpeg-obj}; qsv=--enable-libvpl ;;
    MINGW32) arch=i686; obj=${2:-$src/../ffmpeg-obj-x86}; qsv=--disable-libvpl; out=$out/x86 ;;
    *) echo "Run from an MSYS2 MINGW64 or MINGW32 shell" >&2; exit 1 ;;
esac
mkdir -p "$obj" "$out"
obj=$(realpath "$obj")

if [ "$arch" = i686 ]; then
    x264=$(realpath "${3:?MINGW32: give the x264 source dir as the third argument}")
    deps=$obj/deps
    if [ ! -f "$deps/lib/libx264.a" ]; then
        mkdir -p "$obj/x264" && (cd "$obj/x264" &&
            "$x264/configure" --prefix="$deps" --enable-static --disable-cli --disable-opencl --host=i686-w64-mingw32 &&
            make -j"$(nproc)" && make install)
    fi
    mkdir -p "$deps/include" "$deps/lib/pkgconfig"
    cp -r /mingw64/include/AMF /mingw64/include/ffnvcodec "$deps/include/"
    sed "s#^prefix=.*#prefix=$deps#" /mingw64/lib/pkgconfig/ffnvcodec.pc > "$deps/lib/pkgconfig/ffnvcodec.pc"
    export PKG_CONFIG_PATH=$deps/lib/pkgconfig${PKG_CONFIG_PATH:+:$PKG_CONFIG_PATH}
    extra_cflags=-I$deps/include
else
    extra_cflags=
fi

cd "$obj"
"$src/configure" \
    --arch=$arch --target-os=mingw32 \
    --enable-gpl --enable-version3 \
    --enable-static --disable-shared --pkg-config-flags=--static --extra-ldflags=-static \
    --extra-cflags="$extra_cflags" \
    --extra-libs=-lstdc++ `# the static libvpl dispatcher is C++` \
    --disable-autodetect --disable-everything \
    --disable-doc --disable-debug --disable-network --disable-ffprobe \
    --enable-ffmpeg --enable-ffplay --enable-sdl2 --enable-w32threads --enable-zlib \
    --enable-libx264 $qsv --enable-amf --enable-ffnvcodec --enable-nvenc \
    --enable-d3d11va --enable-dxva2 --enable-mediafoundation \
    --enable-indev=gdigrab,lavfi \
    --enable-filter=ddagrab,hwdownload,format,crop,scale,color,null,buffer,buffersink,setpts `# setpts: ffplay -vf setpts=0 (no pacing delay)` \
    --enable-encoder=libx264,h264_qsv,h264_amf,h264_nvenc,h264_mf,wrapped_avframe,rawvideo \
    --enable-decoder=h264,rawvideo,wrapped_avframe \
    --enable-parser=h264 \
    --enable-demuxer=mpegts \
    --enable-muxer=mpegts,null,rawvideo \
    --enable-bsf=h264_mp4toannexb,extract_extradata `# ffplay gets SPS/PPS from it while probing` \
    --enable-protocol=pipe,file

make -j"$(nproc)" ffmpeg.exe ffplay.exe
strip -o "$out/ffmpeg.exe" ffmpeg.exe
strip -o "$out/ffplay.exe" ffplay.exe

# Must list Windows system DLLs only: anything else would be missing on the classroom PCs.
for exe in ffmpeg.exe ffplay.exe; do
    echo "$exe: $(du -h "$out/$exe" | cut -f1), imports: $(objdump -p "$out/$exe" | sed -n 's/.*DLL Name: //p' | tr '\n' ' ')"
done
