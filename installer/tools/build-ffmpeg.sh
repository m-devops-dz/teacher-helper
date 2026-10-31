#!/bin/bash
# Builds the minimal static ffmpeg.exe (teacher) and ffplay.exe (students) used by the installers.
# Run from an MSYS2 MINGW64 shell (msvcrt runtime, so the binaries also run on Windows 7), after:
#   pacman -S --needed make diffutils nasm tar mingw-w64-x86_64-{gcc,pkgconf,x264,SDL2,libvpl,amf-headers,ffnvcodec-headers,zlib}
# Usage: build-ffmpeg.sh <ffmpeg source dir> [object dir]
# Only what ScreenCaster / ViewerController use is enabled (~100 MB -> a few MB per exe):
#   capture  gdigrab (Windows 7) and ddagrab through lavfi (8+)
#   encode   libx264 (software, always works) + h264_qsv / h264_amf / h264_nvenc / h264_mf (hardware, probed at
#            runtime; missing GPU or driver -> the probe fails and the app stays on libx264)
#   stream   H.264 in MPEG-TS over a pipe; ffplay decodes it and shows it through SDL2
#   watch    the teacher's ffmpeg decodes a student's stream to raw BGRA frames on a pipe (StudentViewer)
set -euo pipefail

src=$(realpath "${1:?usage: build-ffmpeg.sh <ffmpeg source dir> [object dir]}")
obj=${2:-$src/../ffmpeg-obj}
out=$(dirname "$(realpath "$0")")
mkdir -p "$obj"
cd "$obj"

"$src/configure" \
    --arch=x86_64 --target-os=mingw32 \
    --enable-gpl --enable-version3 \
    --enable-static --disable-shared --pkg-config-flags=--static --extra-ldflags=-static \
    --extra-libs=-lstdc++ `# the static libvpl dispatcher is C++` \
    --disable-autodetect --disable-everything \
    --disable-doc --disable-debug --disable-network --disable-ffprobe \
    --enable-ffmpeg --enable-ffplay --enable-sdl2 --enable-w32threads --enable-zlib \
    --enable-libx264 --enable-libvpl --enable-amf --enable-ffnvcodec --enable-nvenc \
    --enable-d3d11va --enable-dxva2 --enable-mediafoundation \
    --enable-indev=gdigrab,lavfi \
    --enable-filter=ddagrab,hwdownload,format,crop,scale,color,null,buffer,buffersink \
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
