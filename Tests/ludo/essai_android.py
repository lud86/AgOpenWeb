# AgOpenWeb
# Copyright (C) 2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
# Voir essai_android.sh : l'application tourne dans l'appareil simulé, sa page est lue par le port 5599.
import base64, json, os, pathlib, re, socket, struct, subprocess, tempfile, time, urllib.request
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
    # Dès maintenant : l'état n'est envoyé que quand il change, et le Task Controller peut démarrer avant la fin de l'essai du VT.
    page.evaluate("() => { const t=ShareScreen.tool; ShareScreen.tool=x=>{window.__it=JSON.stringify(x); t(x)}; }")
    page.wait_for_function('iHoldControl === true', timeout=30000)
    page.locator('#ln-share').click(); page.evaluate("transport.send('vt.gateway|10.0.2.2')")
    try: page.wait_for_function("document.body.innerText.includes('No implement')", timeout=40000); print('OK   VT relié par AOW')
    except Exception: img('android_echec', page.screenshot(type='jpeg', quality=60)); raise
    page.wait_for_timeout(2000)
    img('android_partage', page.screenshot(type='jpeg', quality=60))
    texte = page.evaluate('document.body.innerText')
    assert 'VT 1' in texte and 'Task' in texte, texte[-600:]
    print('OK   écran partagé, VT et Task Controller')
    # Le Task Controller de l'APK : lancé par l'application, par la même liaison AOW que le VT. Puis un épandeur virtuel à nappe
    # courbe (celui d'essai_modulation.py), sur le bus de cette machine.
    it = lambda: json.loads(page.evaluate('window.__it||"{}"'))
    def attendre(quoi, test, s):
        fin = time.time() + s
        while time.time() < fin:
            if test(): print('OK  ', quoi); return
            page.wait_for_timeout(200)
        print('ÉCHEC', quoi, json.dumps(it())[:900]); img('android_echec', page.screenshot(type='jpeg', quality=60)); raise SystemExit(1)
    pid = lambda: subprocess.run(['adb', 'shell', 'pidof libaogtaskcontroller.so'], capture_output=True, text=True).stdout.strip()
    attendre('Task Controller lancé et entendu', lambda: it().get('run', {}).get('state') == 'running' and it()['run']['ours'], 60); print('processus', pid())
    work = pathlib.Path(tempfile.mkdtemp())
    t = lambda s: bytes([len(s)]) + s.encode(); u = lambda *v: struct.pack('<%dH' % len(v), *v)
    pool = b'DVC' + u(0) + t('Epandeur essai') + t('1') + struct.pack('<Q', 0xA00A80002FE00077) + t('E1') + b'NAPPE01' + bytes([102, 114, 80, 0, 85, 85, 255])
    for i, ddi, pr, tr in ((7009, 134, 0, 8), (7010, 135, 0, 8), (7011, 67, 0, 8), (7005, 160, 2, 9), (7019, 161, 0, 9), (7027, 290, 2, 8)): pool += b'DPD' + u(i, ddi) + bytes([pr, tr]) + t('x') + u(65535)
    det = lambda i, ty, n, el, pa, *c: b'DET' + u(i) + bytes([ty]) + t(n) + u(el, pa, len(c)) + u(*c)
    pool += b'DPT' + u(8003, 157) + struct.pack('<i', 3) + t('a') + u(65535) + det(1, 1, 'Ep', 0, 0) + det(1000, 2, 'Zones', 2, 1, 7005, 7019, 7027) + det(1001, 2, 'G', 21, 1000) + det(1002, 2, 'D', 22, 1000)
    for i in range(16): pool += det(3000+i, 4, 'T', (100+i) if i < 8 else (492+i), 1001 if i < 8 else 1002, 7009, 7010, 7011)
    pool += det(5000, 6, 'P', 3, 1, 8003); (work/'nappe.ddop').write_bytes(pool); log = work/'epandeur.log'
    outil = subprocess.Popen([os.environ['OUTIL'], '--can_adapter=socketcan', '--can_channel=vcan0', '--ddop=' + str(work/'nappe.ddop')], cwd=work, stdout=open(log, 'w'), stderr=subprocess.STDOUT)
    try:
        attendre('épandeur relié au Task Controller', lambda: '(connected)' in log.read_text(), 90)
        adr = next(int(m) for m in reversed(re.findall(r'address (\d+), state', log.read_text())))
        can = socket.socket(socket.AF_CAN, socket.SOCK_RAW, socket.CAN_RAW); can.bind(('vcan0',))
        def nappe(bord, a, gauche=2250):
            for i in range(16):
                y = -16875 + 2250*i; el = (100+i) if i < 8 else (492+i)
                for ddi, v in ((134, round(-bord - a*(18000**2 - y*y))), (135, round(gauche*(i-7.5)) if i < 8 else y), (67, gauche if i < 8 else 2250)):
                    can.send(struct.pack('<IB3x8s', 0x8CCB8100 | adr, 8, bytes([el << 4 & 255 | 3, el >> 4]) + struct.pack('<Hi', ddi, v))); time.sleep(.002)
        attendre('outil créé, nappe en courbe', lambda: nappe(14324, 2.06e-5) or (lambda x: x.get('name') == 'Epandeur essai' and x['active'] and x['sections'] == 16 and abs(x['width'] - 36) < .01 and len(x.get('ahead') or []) == 16)(it()), 60)
        assert abs(it()['ahead'][0] + 15.1) < .2 and abs(it()['ahead'][7] + 21) < .2, it()['ahead']
        nappe(14324, 2.06e-5, 2750); attendre('bordure : 4 m de plus à gauche', lambda: it().get('sides') == {'left': 22, 'right': 18}, 15)
        page.wait_for_timeout(1500); img('android_epandeur', page.screenshot(type='jpeg', quality=60))
    except SystemExit: print(log.read_text()[-1500:]); raise
    finally: outil.terminate()
    avant = pid(); subprocess.run(['adb', 'shell', 'input', 'keyevent', 'KEYCODE_SLEEP']); page.wait_for_timeout(60000)
    assert pid() == avant and it()['run']['state'] == 'running', (avant, pid(), it().get('run')); print('OK   Task Controller toujours là, écran éteint une minute')
    page.evaluate("transport.send('tcrun.auto|0')"); attendre('Task Controller arrêté', lambda: not pid(), 15)
    page.evaluate("transport.send('tcrun.auto|1')"); attendre('et relancé', lambda: pid() and it()['run']['state'] == 'running', 40)
urllib.request.urlopen('http://localhost:5599', timeout=5); print('OK   continue en arrière-plan')
print('ESSAI ANDROID RÉUSSI')
