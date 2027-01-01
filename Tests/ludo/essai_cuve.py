# AgOpenWeb
# Copyright (C) 2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
# Essai de la cuve associée : AgOpenWeb + le vrai AOG-TaskController, un semoir et une cuve avant virtuels sur vcan0.
# usage : essai_cuve.py <dossier AgOpenWeb> <AOG-TaskController> <aog_virtual_implement> <dossier de travail>
import json, os, pathlib, socket, subprocess, sys, threading, time, urllib.request
from playwright.sync_api import sync_playwright
app, tc, tool, work = (pathlib.Path(a).resolve() for a in sys.argv[1:5])
data = work/'data'; imp = data/'AgOpenWeb'/'Import'; imp.mkdir(parents=True)
conf = work/'conf'/'AOG-TaskController'; conf.mkdir(parents=True)
(conf/'settings.json').write_text(json.dumps({'subnet': [192, 168, 5], 'tecuEnabled': False, 'vtEnabled': False}))
ring = ' '.join('%.7f,%.7f,0' % (1+e, 46+n) for e, n in ((-.003, -.002), (.003, -.002), (.003, .002), (-.003, .002), (-.003, -.002)))
(imp/'Essai.kml').write_text(f'<?xml version="1.0"?><kml xmlns="http://www.opengis.net/kml/2.2"><Document><Placemark><name>Essai</name><Polygon><outerBoundaryIs><LinearRing><coordinates>{ring}</coordinates></LinearRing></outerBoundaryIs></Polygon></Placemark></Document></kml>')
(data/'AgOpenWeb'/'task-controller.json').write_text(json.dumps({'Auto': False}))

rc = {}  # ce que reçoit RateController (UDP 17777) : le dernier message de chaque sorte
def ecoute():
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1); s.bind(('', 17777))
    while True: b = s.recv(200); rc[b[3]] = b
threading.Thread(target=ecoute, daemon=True).start()
def run(name, args, **env): return subprocess.Popen([str(a) for a in args], cwd=work, env={**os.environ, **env}, stdout=open(work/(name+'.log'), 'a'), stderr=subprocess.STDOUT)
def outil(nom, *args): p = run(nom, [tool, '--can_adapter=socketcan', '--can_channel=vcan0', *args]); ps.append(p); return p
ps = [run('app', [app/'AgOpenWeb.Desktop', '--headless'], AGOPENWEB_DATA=str(data), XDG_CONFIG_HOME=str(work/'conf')),
      run('tc', [tc, '--can_adapter=socketcan', '--can_channel=vcan0'], XDG_CONFIG_HOME=str(work/'conf'))]
def attendre(quoi, test, s=25):
    fin = time.time() + s
    while time.time() < fin:
        if test(): print('OK  ', quoi); return
        page.wait_for_timeout(200)
    print('ÉCHEC', quoi, '|', json.dumps(page.evaluate('window.__it || null'))); raise SystemExit(1)
try:
    for _ in range(60):
        try: urllib.request.urlopen('http://localhost:5174', timeout=2); break
        except OSError: time.sleep(1)
    with sync_playwright() as pw:
        page = pw.chromium.launch(channel='chrome', args=['--enable-unsafe-swiftshader']).new_page(viewport={'width': 1280, 'height': 800})
        erreurs = []; page.on('pageerror', lambda e: (erreurs.append(e), print('ERREUR PAGE', e)))
        page.goto('http://localhost:5174')
        page.wait_for_function('typeof iHoldControl !== "undefined" && iHoldControl === true && appInfo && config', timeout=60000)
        page.evaluate("() => { const t=ShareScreen.tool; ShareScreen.tool=x=>{window.__it=x; t(x)}; }")
        send = lambda c: page.evaluate('c=>transport.send(c)', c)
        it = lambda: page.evaluate('window.__it || {}'); cuve = lambda: it().get('tank') or {}
        couleur = lambda: page.evaluate("document.getElementById('rn-tank').style.background")
        isobus = lambda: page.evaluate('statusBar && statusBar.isobus')
        send('app.setLanguage|fr'); send('sim.setCoords|46,1')
        attendre('le TC est entendu', isobus, 40)
        semoir = outil('semoir', '--preset=seeder')
        attendre('le semoir est l’outil', lambda: it().get('profile') == 'Seeder 6 m' and it().get('active'), 90)
        assert not page.locator('#rn-tank').is_visible(); print('OK   pas de bouton Cuve sans cuve')
        page.evaluate("lnOpen('toolcfg', 'ln-vehicle', () => populateToolCfg(true))"); page.locator('[data-tab="tcs-timing"]').click()
        page.locator('#tc-tank').click(); page.wait_for_selector('#tank.open'); page.locator('#tank-mode-1').click()
        attendre('le TC répond, sans cuve', lambda: cuve().get('mode') == 1 and cuve()['answered'] and not cuve()['connected'])
        outil('cuve', '--preset=fronttank', '--first_identity=1800000')
        attendre('la cuve est connectée', lambda: cuve().get('connected'), 90)
        page.evaluate('lnCloseAll()'); assert it()['profile'] == 'Seeder 6 m' and page.evaluate('config.tool.numSections') == 8; print('OK   le semoir reste l’outil')
        send('import.scan'); page.wait_for_timeout(1000); send('field.fromKml|Essai.kml\tEssai'); page.wait_for_timeout(2500)
        for _ in range(6): send('sim.speedUp')
        send('section.manual'); page.wait_for_timeout(1500)
        if not isobus()['sectionControl']: send('isobus.sectionControl')
        # Ce TC ne commande que la dernière rampe d'un outil à plusieurs produits : ses tronçons à elle suffisent ici.
        attendre('semoir ouvert', lambda: len(isobus()['reported']) == 14 and any(isobus()['reported']))
        attendre('cuve ouverte, en automatique', lambda: cuve()['on'] and cuve()['auto'] and cuve()['working'])
        page.wait_for_timeout(1000); print('bouton :', couleur())
        for i in range(7): send('section.toggle|%d' % i)
        page.wait_for_timeout(3000); assert cuve()['working'], 'un rang travaille encore'; print('OK   ouverte pour un seul rang')
        send('section.toggle|7'); attendre('dernier rang fermé : cuve fermée', lambda: not cuve()['on'] and not cuve()['working'])
        send('section.manual'); page.wait_for_timeout(3000)
        if not cuve()['on']: send('section.manual')
        attendre('rouverte', lambda: cuve()['working'])
        semoir.kill(); attendre('semoir débranché : cuve fermée', lambda: cuve()['why'] == 'PlanterGone' and not cuve()['working'], 40)
        assert cuve()['connected'] and it()['profile'] == 'Seeder 6 m'; print('OK   la cuve n’est pas prise pour l’outil')
        semoir = outil('semoir', '--preset=seeder'); attendre('semoir rebranché : cuve rouverte', lambda: cuve()['working'], 90)
        send('config.set|tool.associatedCommand:2')
        attendre('RateController : un tronçon de 6 m, ouvert', lambda: rc.get(0xEB) and rc[0xEB][5] + 256*rc[0xEB][6] == 600 and rc[0xEB][37] == 1 and rc.get(0xE5) and rc[0xE5][5] == 1)
        send('config.set|tool.associatedCommand:0'); attendre('plus de cuve : bouton caché, les rangs à RateController', lambda: not page.locator('#rn-tank').is_visible() and rc[0xEB][37] == 8)
        assert not erreurs, erreurs
    print('ESSAI CUVE RÉUSSI')
finally:
    for p in ps: p.terminate()
    for f in ('tc', 'semoir', 'cuve', 'app'):
        if (work/(f+'.log')).exists(): print(f'==== {f}\n' + '\n'.join((work/(f+'.log')).read_text(errors='replace').splitlines()[-25:]))
