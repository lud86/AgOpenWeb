#!/usr/bin/env bash
# AgOpenWeb
# Copyright (C) 2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
# Installe l'APK dans un appareil Android simulé, l'ouvre, et vérifie la page, le VT et la carte Task Controller.
# usage : essai_android.sh <apk>
set -euo pipefail
APK=$1; SDK=${ANDROID_HOME:-$ANDROID_SDK_ROOT}; T=${RUNNER_TEMP:-/tmp}
export PATH="$SDK/cmdline-tools/latest/bin:$SDK/platform-tools:$SDK/emulator:$PATH"
# La bibliothèque du VT doit être celle d'Android, pas celle de Linux (libc.so.6).
rm -rf "$T/so" && unzip -qo "$APK" 'lib/*/libisoshim.so' -d "$T/so"
for a in arm64-v8a armeabi-v7a x86_64; do
  if readelf -d "$T/so/lib/$a/libisoshim.so" | grep -q 'libc\.so\.6'; then echo "ÉCHEC : bibliothèque VT de Linux dans l'APK ($a)"; exit 1; fi
  echo "OK   bibliothèque VT Android : $a"
done
for a in arm64-v8a armeabi-v7a x86_64; do unzip -l "$APK" "lib/$a/libaogtaskcontroller.so" > /dev/null || { echo "ÉCHEC : pas de Task Controller dans l'APK ($a)"; exit 1; }; done; echo "OK   Task Controller dans l'APK"
# Une passerelle AOW sur cette machine : l'appareil simulé la voit à 10.0.2.2.
sudo modprobe vcan && sudo ip link add vcan0 type vcan && sudo ip link set vcan0 up
git clone -q --depth 1 https://github.com/chriskinal/SharpIsoTerm.git "$T/sit"
cmake -S "$T/sit/gateway/linux" -B "$T/sit/b" > /dev/null && cmake --build "$T/sit/b" --target aow-linkd > /dev/null
"$T/sit/b/aow-linkd" --can vcan0 --name "ECU AOG" > "$T/aow.log" 2>&1 &
export ANDROID_AVD_HOME="$T/avd"; mkdir -p "$ANDROID_AVD_HOME"
IMG='system-images;android-34;google_apis;x86_64'
sudo chmod 666 /dev/kvm
(yes 2>/dev/null || true) | sdkmanager --install emulator "$IMG" > "$T/sdk.log" 2>&1 || { tail -20 "$T/sdk.log"; exit 1; }
echo no | avdmanager create avd -n essai -k "$IMG" -d pixel_tablet --force > /dev/null
emulator -avd essai -no-window -no-audio -no-boot-anim -no-snapshot -gpu swiftshader_indirect -memory 4096 > "$T/emu.log" 2>&1 &
trap 'adb emu kill >/dev/null 2>&1 || true' EXIT
timeout 400 adb wait-for-device shell 'while [ "$(getprop sys.boot_completed)" != 1 ]; do sleep 2; done' || { tail -30 "$T/emu.log"; exit 1; }
adb install -r "$APK"
adb shell pm grant com.agopenweb.android android.permission.POST_NOTIFICATIONS || true
adb shell settings put secure immersive_mode_confirmations confirmed
adb logcat -c
adb shell monkey -p com.agopenweb.android -c android.intent.category.LAUNCHER 1 > /dev/null
adb forward tcp:5599 tcp:5174
python3 -u "$(dirname "$0")/essai_android.py" || { adb logcat -d | grep -iE 'agopenweb|AndroidRuntime|DOTNET|mono|aogtask|avc:' | tail -80; tail -20 "$T/aow.log"; adb root; sleep 3; adb shell 'cat /data/data/com.agopenweb.android/files/.config/AOG-TaskController/settings.json; ps -A | grep -i aogtask; for f in $(ls -t /data/data/com.agopenweb.android/files/.config/AOG-TaskController/logs/* | head -1); do tail -60 $f; done'; exit 1; }
