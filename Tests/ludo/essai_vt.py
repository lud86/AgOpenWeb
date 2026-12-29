# AgOpenWeb
# Copyright (C) 2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
# Le terminal VT avec les outils d'essai d'AgIsoStack sur vcan0, par une liaison AOW : ACK, appui long, joysticks, adresse.
# usage : essai_vt.py <dossier AgOpenWeb> <dossier des exemples compilés d'AgIsoStack> <dossier de travail>
import base64, json, os, pathlib, socket, struct, subprocess, sys, threading, time, urllib.request
from playwright.sync_api import sync_playwright
app, ex, work = (pathlib.Path(a).resolve() for a in sys.argv[1:4]); data = work/'data'; (data/'AgOpenWeb').mkdir(parents=True)
bus = []
can = socket.socket(socket.AF_CAN, socket.SOCK_RAW, socket.CAN_RAW); can.bind(('vcan0',))
def ecoute():
    s = socket.socket(socket.AF_CAN, socket.SOCK_RAW, socket.CAN_RAW); s.bind(('vcan0',))
    while True: i, n, d = struct.unpack('<IB3x8s', s.recv(16)); bus.append((time.time(), i & 0x1FFFFFFF, d[:n]))
threading.Thread(target=ecoute, daemon=True).start()
def run(name, args, cwd=work, **env): return subprocess.Popen([str(a) for a in args], cwd=cwd, env={**os.environ, **env}, stdout=open(work/(name+'.log'), 'w'), stderr=subprocess.STDOUT)
def outil(name):
    p = next(q for q in ex.rglob(name) if q.is_file()); return run(name, [p, '--interface', 'vcan0'], cwd=p.parent)
lire = lambda name: (work/(name+'.log')).read_text(errors='replace')
ps = [run('app', [app/'AgOpenWeb.Desktop', '--headless'], AGOPENWEB_DATA=str(data))]
def shot(page, name):
    page.screenshot(path=str(work/(name+'.jpg')), type='jpeg', quality=55)
    b = base64.b64encode((work/(name+'.jpg')).read_bytes()).decode()
    for i in range(0, len(b), 4000): print(f'IMG {name} {b[i:i+4000]}')
def attendre(quoi, test, s=30):
    fin = time.time() + s
    while time.time() < fin:
        if test(): print('OK  ', quoi); return
        page.wait_for_timeout(200)
    print('ÉCHEC', quoi, '|', page.evaluate("JSON.stringify([window.__ecran && [window.__ecran.kind, window.__ecran.mask], window.__aux, window.__notes])")[:3000]); shot(page, 'vt-echec'); raise SystemExit(1)
try:
    for _ in range(60):
        try: urllib.request.urlopen('http://localhost:5174', timeout=2); break
        except OSError: time.sleep(1)
    with sync_playwright() as pw:
        page = pw.chromium.launch(channel='chrome', args=['--enable-unsafe-swiftshader']).new_page(viewport={'width': 1280, 'height': 800})
        page.on('pageerror', lambda e: print('ERREUR PAGE', e)); page.on('console', lambda m: m.type == 'error' and print('CONSOLE', m.text))
        page.goto('http://localhost:5174'); page.wait_for_function('typeof iHoldControl !== "undefined" && iHoldControl === true && config', timeout=60000)
        page.evaluate("""() => { window.__notes = []; const v = Vt.message; const o = transport.handlers || null;
          window.__voir = m => { if (m.type === 'screen') window.__ecran = m; else if (m.type === 'aux') window.__aux = m; else if (m.type === 'notice' || m.type === 'auxResult') window.__notes.push(m); };
          const p = JSON.parse; JSON.parse = function (t, r) { const m = p.call(this, t, r); try { if (m && m.type) window.__voir(m); } catch (_) {} return m; }; }""")
        send = lambda c: page.evaluate('c=>transport.send(c)', c); send('app.setLanguage|fr'); send('vt.gateway|127.0.0.1')
        ecran = lambda: page.evaluate('window.__ecran && window.__ecran.kind || ""'); aux = lambda: page.evaluate('window.__aux || {units:[],functions:[],assigned:[]}')
        ps.append(outil('VT3ExampleTarget')); attendre('écran de l’outil chargé', lambda: ecran() == 'data', 60)
        if not page.locator('#vt-card-0').is_visible(): page.locator('#ln-vt').click()
        page.wait_for_timeout(1000); shot(page, 'vt-ecran')
        nom = next(d for t, i, d in reversed(bus) if (i >> 16) & 255 == 0xEE and i >> 8 & 255 == 255 and struct.unpack('<Q', d)[0] >> 40 & 255 == 29); adr = next(i & 255 for t, i, d in reversed(bus) if (i >> 16) & 255 == 0xEE and d == nom)
        # Une touche : appuyée au moins deux secondes avec « Appui long », le doigt levé tout de suite
        touches = lambda: [(t, d[1]) for t, i, d in bus if (i >> 16) & 255 == 0xE6 and i & 255 == adr and d[0] == 0]
        place = page.evaluate("window.__ecran.keys.keys.findIndex(k => k && k.o === 5000)"); touche = page.locator('#vt-card-0 .vt-keys canvas').nth(place)
        page.locator('#vt-card-0 .vt-long').click(); n = len(touches()); touche.click(); page.wait_for_timeout(1200); assert ecran() == 'data', 'relâchée trop tôt'
        attendre('alarme de l’outil affichée', lambda: ecran() == 'alarm'); t = touches()[n:]; assert t[0][1] == 1 and t[-1][1] == 0 and 1.8 < t[-1][0] - t[0][0] < 2.6 and [x for _, x in t].count(2) >= 8, t; print('OK   appui long : %.1f s' % (t[-1][0] - t[0][0]))
        page.wait_for_selector('#dlg-confirm.open', timeout=5000); shot(page, 'vt-alarme'); page.locator('#dlg-confirm button').last.click()
        attendre('touche retenue', lambda: (data/'AgOpenWeb'/'isobus-long-keys.txt').exists())
        ack = 11 - page.evaluate("[...Array(12).keys()].reverse().findIndex(i => !(window.__ecran.keys && window.__ecran.keys.keys[i]))"); page.locator('#vt-card-0 .vt-keys canvas').nth(ack).click()
        attendre('ACK : l’outil revient à son écran', lambda: ecran() == 'data')
        # La console d'un tracteur arrive à la même adresse : la nôtre en change, et l'outil revient
        autre = struct.pack('<Q', (int.from_bytes(nom, 'little') & ~(0xFF << 56)) & ~(0xF << 56) & ~0x1FFFFF & ~(0x7FF << 21) | 5 | (89 << 21) | (1 << 63 if nom[7] & 128 else 0))
        depuis = time.time(); can.send(struct.pack('<IB3x8s', 0x98EEFF00 | adr, 8, autre))
        attendre('adresse laissée à la console', lambda: any(t > depuis and (i >> 16) & 255 == 0xEE and d == nom and i & 255 not in (adr, 254) for t, i, d in bus)); print('     de', adr, 'à', next(i & 255 for t, i, d in reversed(bus) if (i >> 16) & 255 == 0xEE and d == nom))
        ps[-1].terminate(); attendre('outil débranché : message', lambda: any(m.get('what') == 'lost' for m in page.evaluate('window.__notes'))); page.wait_for_timeout(500); assert page.locator('#vt-card-0 .vt-notice').is_visible(); shot(page, 'vt-parti')
        # Joystick
        ps.append(outil('VTAuxFunctionsExample')); page.wait_for_timeout(1500); ps.append(outil('VTAuxInputsExample'))
        attendre('fonctions de l’outil et joystick vus', lambda: len(aux()['functions']) >= 3 and any(u['ready'] and len(u['inputs']) == 2 for u in aux()['units']), 60)
        page.locator('#vt-card-0 .vt-joy').click(); page.wait_for_selector('#vtjoysticks.open'); attendre('joystick en apprentissage', lambda: aux().get('learn')); page.wait_for_timeout(500)
        f = next(k for k, x in enumerate(aux()['functions']) if x['o'] == 10000); page.locator('#vtjoysticks button.lang-btn').nth(f).click(); page.wait_for_timeout(300); shot(page, 'vt-joysticks')
        u = next(u for u in aux()['units'] if u['ready']); k = next(k for k, x in enumerate(u['inputs']) if x['o'] == 3020); page.locator('#vtjoysticks button.lang-btn').nth(len(aux()['functions']) + k).click()
        attendre('bouton du joystick affecté', lambda: any(a['o'] == 10000 and a['i'] == 3020 and a['state'] == 'ok' for a in aux()['assigned'])); page.wait_for_timeout(500); shot(page, 'vt-joysticks2')
        page.locator('#vtjoysticks .ln-x').click(); attendre('apprentissage fini', lambda: aux().get('learn') is False)
        attendre('le bouton commande l’outil', lambda: 'received: (10000, 3020' in lire('VTAuxFunctionsExample'), 40)
        # L'outil rallumé sans mémoire : l'affectation lui est rendue
        ps[-2].terminate(); attendre('outil parti', lambda: not aux()['functions'], 30); ps.append(outil('VTAuxFunctionsExample'))
        attendre('affectation rendue', lambda: any(a['o'] == 10000 and a['i'] == 3020 and a['state'] == 'ok' for a in aux()['assigned']), 60)
        assert not [1 for t, i, d in bus if (i >> 16) & 255 == 0xFE and i >> 8 & 255 == 0x0F], 'une langue a été envoyée'; print('OK   aucune langue envoyée')
    ps[0].send_signal(2); ps[0].wait(30); assert (data/'AgOpenWeb'/'isobus-vt-address.txt').exists(); print('ESSAI VT RÉUSSI')
finally:
    for p in ps: p.terminate()
    for f in ('app', 'VT3ExampleTarget', 'VTAuxFunctionsExample', 'VTAuxInputsExample'):
        if (work/(f+'.log')).exists(): print(f'==== {f}\n' + '\n'.join(lire(f).splitlines()[-25:]))
