#!/bin/sh
# Builds dfctl.exe (32-bit, static, no runtime needed) with MSYS2's mingw32 compiler:
#   H:\msys64\usr\bin\bash.exe -lc "/h/teacher-helper/tools/dfctl/build.sh"
set -e
cd "$(dirname "$0")"
export PATH=/mingw32/bin:$PATH
gcc -O2 -s -static -municode -Wall -o dfctl.exe dfctl.c -luser32 -ladvapi32 -lshell32
# The student installer bundles it from installer/tools/ (see build.ps1 and installer/student.iss).
cp -f dfctl.exe ../../installer/tools/dfctl.exe
ls -l dfctl.exe ../../installer/tools/dfctl.exe
