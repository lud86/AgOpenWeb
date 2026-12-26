#!/usr/bin/env bash
# AgOpenWeb
# Copyright (C) 2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
# Installe l'APK dans un appareil Android simulé, l'ouvre, et vérifie la page, le VT et la carte Task Controller.
# usage : essai_android.sh <apk>
set -euo pipefail
APK=$1; SDK=${ANDROID_HOME:-$ANDROID_SDK_ROOT}; T=${RUNNER_TEMP:-/tmp}
export PATH="$SDK/cmdline-tools/latest/bin:$SDK/platform-tools:$SDK/emulator:$PATH"
IMG='system-images;android-34;google_apis;x86_64'
sudo chmod 666 /dev/kvm
(yes || true) | sdkmanager --install emulator "$IMG" > "$T/sdk.log" 2>&1 || { tail -20 "$T/sdk.log"; exit 1; }
echo no | avdmanager create avd -n essai -k "$IMG" -d pixel_tablet --force > /dev/null
emulator -avd essai -no-window -no-audio -no-boot-anim -no-snapshot -gpu swiftshader_indirect -memory 4096 > "$T/emu.log" 2>&1 &
trap 'adb emu kill >/dev/null 2>&1 || true' EXIT
timeout 400 adb wait-for-device shell 'while [ "$(getprop sys.boot_completed)" != 1 ]; do sleep 2; done' || { tail -30 "$T/emu.log"; exit 1; }
adb install -r "$APK"
adb shell pm grant com.agopenweb.android android.permission.POST_NOTIFICATIONS || true
adb logcat -c
adb shell monkey -p com.agopenweb.android -c android.intent.category.LAUNCHER 1 > /dev/null
adb forward tcp:5599 tcp:5174
python3 -u "$(dirname "$0")/essai_android.py" || { adb logcat -d | grep -iE 'agopenweb|AndroidRuntime|DOTNET|mono' | tail -80; exit 1; }
