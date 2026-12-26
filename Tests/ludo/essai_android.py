# AgOpenWeb
# Copyright (C) 2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
# Voir essai_android.sh : l'application tourne dans l'appareil simulé, sa page est lue par le port 5599.
import base64, re, subprocess, time, urllib.request
from playwright.sync_api import sync_playwright
def img(name, b):
    b = base64.b64encode(b).decode()
    for i in range(0, len(b), 4000): print(f'IMG {name} {b[i:i+4000]}')
def ecran(name): img(name, subprocess.run(['adb', 'exec-out', 'screencap', '-p'], capture_output=True, check=True).stdout)
for i in range(90):
    try: urllib.request.urlopen('http://localhost:5599', timeout=3); print('OK   page servie par l’appareil'); break
    except OSError: time.sleep(2)
else: ecran('android_echec'); raise SystemExit('ÉCHEC : la page ne répond pas')
time.sleep(25); ecran('android_ecran')
# La fenêtre retirée des applications récentes rend la main ; le service continue.
subprocess.run(['adb', 'shell', 'input', 'keyevent', 'KEYCODE_HOME']); time.sleep(3)
taches = subprocess.run(['adb', 'shell', 'dumpsys', 'activity', 'activities'], capture_output=True, text=True).stdout
for t in sorted(set(re.findall(r'Task\{\S+ #(\d+)[^\n]*com\.agopenweb\.android', taches))): print('fenêtre', t, subprocess.run(['adb', 'shell', 'am', 'stack', 'remove', t], capture_output=True, text=True))
time.sleep(6)
with sync_playwright() as pw:
    page = pw.chromium.launch(channel='chrome', args=['--enable-unsafe-swiftshader']).new_page(viewport={'width': 1280, 'height': 800}, locale='fr-FR')
    page.on('pageerror', lambda e: print('ERREUR PAGE', e))
    page.goto('http://localhost:5599')
    page.wait_for_function('typeof appInfo !== "undefined" && appInfo && config', timeout=90000)
    print('version', page.evaluate('JSON.stringify(appInfo)')[:300])
    assert not page.evaluate("document.body.classList.contains('fs-no-vt')"), 'VT désactivé'
    page.wait_for_function('iHoldControl === true', timeout=30000)
    page.locator('#ln-share').click(); page.evaluate("transport.send('vt.gateway|10.0.2.2')")
    try: page.wait_for_function("document.body.innerText.includes('No implement')", timeout=40000); print('OK   VT relié par AOW')
    except Exception: img('android_echec', page.screenshot(type='jpeg', quality=60)); raise
    page.wait_for_timeout(2000)
    img('android_partage', page.screenshot(type='jpeg', quality=60))
    texte = page.evaluate('document.body.innerText')
    assert 'VT 1' in texte and 'Task' in texte, texte[-600:]
    print('OK   écran partagé, VT et Task Controller')
urllib.request.urlopen('http://localhost:5599', timeout=5); print('OK   continue en arrière-plan')
print('ESSAI ANDROID RÉUSSI')
