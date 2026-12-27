#!/usr/bin/env bash
# AgOpenWeb
# Copyright (C) 2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
# Compile AOG-TaskController (fork lud86, avec l'ISOBridge) pour Android et le pose dans le projet Android.
# C'est un programme, nommé lib*.so : Android n'installe et ne laisse exécuter que ce qui a ce nom-là.
# usage : tc_android.sh <sources du TC>
set -euo pipefail
SRC=$1; OUT="$(cd "$(dirname "$0")/../.." && pwd)/Platforms/AgOpenWeb.Android/tc"
NDK=${ANDROID_NDK_LATEST_HOME:-${ANDROID_NDK_HOME:-$ANDROID_NDK_ROOT}}
echo "NDK $NDK"
STRIP=$(ls "$NDK"/toolchains/llvm/prebuilt/*/bin/llvm-strip | head -1)
for abi in arm64-v8a armeabi-v7a x86_64; do
  B="$SRC/build-$abi"
  cmake -S "$SRC" -B "$B" -G Ninja -DCMAKE_TOOLCHAIN_FILE="$NDK/build/cmake/android.toolchain.cmake" -DANDROID_ABI=$abi \
    -DANDROID_PLATFORM=24 -DANDROID_STL=c++_static -DANDROID_SUPPORT_FLEXIBLE_PAGE_SIZES=ON -DCMAKE_BUILD_TYPE=Release \
    -DBUILD_EXAMPLES=OFF -DBUILD_TESTING=OFF -DAOG_TC_VALIDATE_IOP=OFF -DAOG_TC_VERSION_SUFFIX=isobridge -Wno-dev > "$B.log" 2>&1 || { tail -40 "$B.log"; exit 1; }
  cmake --build "$B" --target AOG-TaskController > "$B.log" 2>&1 || { grep -E "error|Error" -A6 "$B.log" | head -80; tail -15 "$B.log"; exit 1; }
  mkdir -p "$OUT/$abi"
  "$STRIP" -o "$OUT/$abi/libaogtaskcontroller.so" "$(find "$B" -maxdepth 3 -type f -name AOG-TaskController | head -1)"
  echo "OK   TC Android $abi : $(stat -c %s "$OUT/$abi/libaogtaskcontroller.so") octets"
done
