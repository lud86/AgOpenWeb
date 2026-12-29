#!/bin/bash
# AgOpenWeb
# Copyright (C) 2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
# Le moteur du terminal de ce fork (Native/isoshim) à la place de celui du paquet SharpIsoTerm :
#   moteur_vt.sh linux windows    ou    moteur_vt.sh android
# Compile ce qui manque dans Native/isoshim/out (gardé par GitHub tant que le code ne change pas), puis range le paquet
# modifié dans nuget-local/, où la compilation d'AgOpenWeb le prend au lieu de télécharger l'officiel.
set -euo pipefail
cd "$(dirname "$0")/../.."
OUT=$PWD/Native/isoshim/out; mkdir -p "$OUT"
for T in "$@"; do
  [ -e "$OUT/$T.ok" ] && continue
  echo "== moteur VT pour $T"
  ANDROID_NDK=${ANDROID_NDK_LATEST_HOME:-} Native/isoshim/build.sh "$T" > "$OUT/$T.log" 2>&1 || { tail -40 "$OUT/$T.log"; exit 1; }
  case $T in
    linux) cp Native/isoshim/build-linux-x64/libisoshim.so "$OUT/" ;;
    windows) cp Native/isoshim/build-windows/isoshim.dll "$OUT/" ;;
    android) for A in arm64-v8a armeabi-v7a x86_64; do mkdir -p "$OUT/jni/$A"; cp "Native/isoshim/build-android-$A/libisoshim.so" "$OUT/jni/$A/"; done ;;
  esac
  touch "$OUT/$T.ok"
done
python3 - "$OUT" <<'P'
import hashlib, io, os, pathlib, re, sys, urllib.request, zipfile
out = pathlib.Path(sys.argv[1]); proj = open('Shared/AgOpenWeb.VirtualTerminal/AgOpenWeb.VirtualTerminal.csproj').read()
ver, sha = (re.search('<SharpIsoTerm%s>([^<]+)<' % n, proj).group(1) for n in ('Version', 'Sha256'))
pkg = pathlib.Path('nuget-local/SharpIsoTerm.%s.nupkg' % ver); keep = out/('officiel-%s.nupkg' % ver)
if not keep.exists() or hashlib.sha256(keep.read_bytes()).hexdigest() != sha:
    for i in range(4):
        try: b = urllib.request.urlopen('https://github.com/chriskinal/SharpIsoTerm/releases/download/v%s/%s' % (ver, pkg.name), timeout=120).read(); break
        except OSError as e: print('nouvel essai :', e)
    assert hashlib.sha256(b).hexdigest() == sha, 'paquet SharpIsoTerm inattendu'; keep.write_bytes(b)
def swap(data, files):
    src = zipfile.ZipFile(io.BytesIO(data)); to = io.BytesIO(); done = set()
    with zipfile.ZipFile(to, 'w', zipfile.ZIP_DEFLATED) as z:
        for i in src.infolist():
            b = src.read(i)
            if i.filename.endswith('.aar') and (out/'jni').exists(): b = swap(b, {'jni/' + p.parent.name + '/libisoshim.so': p for p in out.glob('jni/*/*.so')})
            elif i.filename in files: b = files[i.filename].read_bytes(); done.add(i.filename)
            z.writestr(i, b)
    assert done == set(files), (done, files); return to.getvalue()
files = {k: v for k, v in {'runtimes/win-x64/native/isoshim.dll': out/'isoshim.dll', 'runtimes/linux-x64/native/libisoshim.so': out/'libisoshim.so'}.items() if v.exists()}
pkg.parent.mkdir(exist_ok=True); pkg.write_bytes(swap(keep.read_bytes(), files))
for f in [*files.values(), *out.glob('jni/*/*.so')]: assert b'isoshim_aux_assign' in f.read_bytes(), f
print('paquet', pkg, 'avec', sorted(files) or 'Android')
P
rm -rf ~/.nuget/packages/sharpisoterm
