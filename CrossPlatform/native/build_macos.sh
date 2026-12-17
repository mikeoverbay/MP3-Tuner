#!/bin/sh
# Builds libtunernative.dylib for macOS as one universal binary (Apple Silicon + Intel).
#   miniaudio + LAME 3.100 + Rubber Band 4.0.0 (using Apple's Accelerate for its FFT).
# Output: native/bin/osx/libtunernative.dylib
set -e
cd "$(dirname "$0")"
RB=../../native/rubberband
LAMESRC=lame/libmp3lame
ARCHS="-arch arm64 -arch x86_64"
MIN=-mmacosx-version-min=12.0
mkdir -p obj/osx bin/osx

for f in bitstream encoder fft gain_analysis id3tag lame mpglib_interface newmdct presets psymodel quantize \
         quantize_pvt reservoir set_get tables takehiro util vbrquantize VbrTag version; do
  clang $ARCHS $MIN -O2 -w -fPIC -DHAVE_CONFIG_H -Ilame_config -Ilame/include -I$LAMESRC -c $LAMESRC/$f.c -o obj/osx/lame_$f.o
done
clang $ARCHS $MIN -O2 -w -fPIC -Ilame/include -c tunernative.c -o obj/osx/tunernative.o
clang++ $ARCHS $MIN -O2 -w -fPIC -std=c++17 -c $RB/single/RubberBandSingle.cpp -o obj/osx/rubberband.o

clang++ $ARCHS $MIN -dynamiclib -install_name @rpath/libtunernative.dylib -o bin/osx/libtunernative.dylib obj/osx/*.o \
  -framework Accelerate -framework CoreFoundation -framework CoreAudio -framework AudioToolbox
lipo -info bin/osx/libtunernative.dylib
echo Built bin/osx/libtunernative.dylib
