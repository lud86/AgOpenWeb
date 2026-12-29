# AgOpenWeb
# Copyright (C) 2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
# Essai complet de la modulation : AgOpenWeb + le vrai AOG-TaskController + un outil ISOBUS virtuel sur vcan0.
# usage : essai_modulation.py <dossier AgOpenWeb> <AOG-TaskController> <aog_virtual_implement> <dossier de travail> [rampes|aow]
# rampes : ce TC commande chaque rampe de l'outil ; sans ça, on vérifie seulement ce qu'AgOpenWeb lui demande.
# aow : le VT et le TC par une seule liaison AOW (aow-linkd sur vcan0). Dans ces deux cas, AgOpenWeb lance le TC.
import base64, json, os, pathlib, re, socket, struct, subprocess, sys, threading, time, urllib.request
import shapefile
from pyproj import CRS, Transformer
from playwright.sync_api import sync_playwright
MODE = sys.argv[5] if len(sys.argv) > 5 else ''
app, tc, tool, work = (pathlib.Path(a).resolve() for a in sys.argv[1:5])
data = work/'data'; imp = data/'AgOpenWeb'/'Import'; imp.mkdir(parents=True)
conf = work/'conf'/'AOG-TaskController'; conf.mkdir(parents=True)
(conf/'settings.json').write_text(json.dumps({'subnet': [192, 168, 5], 'tecuEnabled': False, 'vtEnabled': False}))
L93 = Transformer.from_crs(2154, 4326, always_xy=True); X, Y = 540000, 6570000
def at(e, n): return L93.transform(X + e, Y + n)
ring = ' '.join('%.9f,%.9f,0' % at(e, n) for e, n in ((0, 0), (400, 0), (400, 200), (0, 200), (0, 0)))
(imp/'Essai.kml').write_text(f'<?xml version="1.0"?><kml xmlns="http://www.opengis.net/kml/2.2"><Document><Placemark><name>Essai</name><Polygon><outerBoundaryIs><LinearRing><coordinates>{ring}</coordinates></LinearRing></outerBoundaryIs></Polygon></Placemark></Document></kml>')
def faire(nom, doses):
    c = work/nom
    with shapefile.Writer(str(c)) as w:
        w.field('ID', 'N', 5); w.field('DOSE', 'N', 10, 2)
        for i, v in enumerate(doses):
            w.poly([[(X+100*i, Y), (X+100*i, Y+200), (X+100*i+100, Y+200), (X+100*i+100, Y), (X+100*i, Y)]]); w.record(i, v)
    c.with_suffix('.prj').write_text(CRS.from_epsg(2154).to_wkt('WKT1_ESRI'))
    return c
carte, semence, micro = faire('engrais', (80, 120.5, None)), faire('semence', (8, 9.5, 10)), faire('micro', (12, 15, 20))

# Ce qui passe vraiment sur le bus : les consignes DDI 6 du TC (donnée de processus, commande « valeur »).
bus = []
def ecoute():
    s = socket.socket(socket.AF_CAN, socket.SOCK_RAW, socket.CAN_RAW); s.bind(('vcan0',))
    while True:
        i, n, d = struct.unpack('<IB3x8s', s.recv(16)); i &= 0x1FFFFFFF
        if (i >> 16) & 0xFF == 0xCB and d[0] & 0xF in (3, 10):
            ddi, v = struct.unpack('<Hi', d[2:8])
            if ddi in (6, 11, 158): bus.append((time.time(), ddi, v, d[0] >> 4 | d[1] << 4))
threading.Thread(target=ecoute, daemon=True).start()
def run(name, args, **env): return subprocess.Popen([str(a) for a in args], cwd=work, env={**os.environ, **env}, stdout=open(work/(name+'.log'), 'w'), stderr=subprocess.STDOUT)
(data/'AgOpenWeb'/'task-controller.json').write_text(json.dumps({'Auto': True, 'Adapter': 'socketcan' if MODE == 'rampes' else 'ISOBridge', 'Channel': 'vcan0' if MODE == 'rampes' else '127.0.0.1', 'Instance': 0 if MODE == 'aow' else 1, 'Program': str(tc) if MODE else ''}))
ps = [run('app', [app/'AgOpenWeb.Desktop', '--headless'], AGOPENWEB_DATA=str(data), XDG_CONFIG_HOME=str(work/'conf')),
      ]
# Avec un mode, c'est AgOpenWeb qui lance le TC et qui l'arrête ; sinon on le lance ici pour lire son journal.
LANCE = MODE != ''
if not LANCE: ps.append(run('tc', [tc, '--can_adapter=socketcan', '--can_channel=vcan0'], XDG_CONFIG_HOME=str(work/'conf')))
def shot(page, name):
    page.screenshot(path=str(work/(name+'.jpg')), type='jpeg', quality=55)
    b = base64.b64encode((work/(name+'.jpg')).read_bytes()).decode()
    for i in range(0, len(b), 4000): print(f'IMG {name} {b[i:i+4000]}')
eng = sem = mic = None  # éléments (numéros) des trois doseurs
def dernier(ddi, el=None): return next((v for t, d, v, e in reversed(bus) if d == ddi and e == (el or eng)), None)
def attendre(quoi, test, s=25):
    fin = time.time() + s
    while time.time() < fin:
        if test(): print('OK  ', quoi); return
        page.wait_for_timeout(200)
    print('ÉCHEC', quoi, '| outil', json.dumps(page.evaluate('window.__it || null')), '| état', page.evaluate('window.__rm'), '| bus', bus[-6:]); shot(page, 'echec')
    raise SystemExit(1)
try:
    for _ in range(60):
        try: urllib.request.urlopen('http://localhost:5174', timeout=2); break
        except OSError: time.sleep(1)
    with sync_playwright() as pw:
        page = pw.chromium.launch(channel='chrome', args=['--enable-unsafe-swiftshader']).new_page(viewport={'width': 1280, 'height': 800})
        page.on('pageerror', lambda e: print('ERREUR PAGE', e)); page.on('console', lambda m: m.type == 'error' and print('CONSOLE', m.text))
        page.goto('http://localhost:5174')
        page.wait_for_function('typeof iHoldControl !== "undefined" && iHoldControl === true && appInfo && config', timeout=60000)
        page.evaluate("() => { const d=RateMap.state; RateMap.state=x=>{window.__rm=JSON.stringify(x); d(x)}; const t=ShareScreen.tool; ShareScreen.tool=x=>{window.__it=JSON.stringify(x); t(x)}; }")
        send = lambda c: page.evaluate('c=>transport.send(c)', c)
        tout = lambda: json.loads(page.evaluate('window.__rm||"{}"'))
        st = lambda i=0: (tout().get('dosers') or [{}]*3)[i]
        def onglet(i): page.locator('[id="rm-tab-%s"]' % st(i)['key']).click(); page.wait_for_timeout(700)
        def importer(c, ext=('.shp', '.dbf', '.prj')): page.set_input_files('#rm-file', [str(c.with_suffix(x)) for x in ext])
        def demarrer(i):
            page.locator('#rm-go').click(); page.wait_for_selector('#dlg-confirm.open'); print('confirmation :', page.locator('#dlgc-msg').inner_text())
            page.locator('#dlg-confirm button').last.click(); page.wait_for_timeout(400)
            if not page.locator('#ratemap.open').count(): page.locator('#rn-ratemap').click()
            attendre('doseur %d : l’outil suit' % (i+1), lambda: st(i)['on'] and st(i)['ours'] and st(i)['state'] == 2)
        send('app.setLanguage|fr')
        def aller(e, n): lon, lat = at(e, n); send(f'sim.setCoords|{lat:.9f},{lon:.9f}')
        aller(50, 100); send('import.scan'); page.wait_for_timeout(1000); send('field.fromKml|Essai.kml\tEssai')
        attendre('champ ouvert', lambda: tout().get('field'))
        if MODE == 'aow':
            page.wait_for_timeout(3000); assert not page.evaluate('!!(statusBar && statusBar.isobus)'); print('OK   pas de TC sans liaison')
            send('vt.gateway|127.0.0.1')
        attendre('le TC est entendu', lambda: page.evaluate('!!(statusBar && statusBar.isobus)'), 40)
        assert not page.locator('#rn-ratemap').is_visible(), 'bouton visible sans outil'; print('OK   pas de bouton sans outil')
        ps.append(run('outil', [tool, '--can_adapter=socketcan', '--can_channel=vcan0', '--preset=seeder']))
        attendre('le bouton apparaît avec l’outil', lambda: page.locator('#rn-ratemap').is_visible(), 60)
        page.locator('#rn-ratemap').click(); page.wait_for_selector('#ratemap.open')
        attendre('les 3 doseurs du semoir sont listés', lambda: [d['name'] for d in tout()['dosers']] == ['Fertiliser', 'Seed', 'Micro fertiliser'])
        eng, sem, mic = (int(st(i)['key'].split('-')[1]) for i in range(3)); aller(50, 100)
        importer(carte, ('.shp',))
        attendre('refus sans .dbf', lambda: 'dbf' in page.locator('#ratemap').inner_text())
        importer(carte); attendre('carte engrais', lambda: st().get('map', {}).get('name') == 'engrais')
        onglet(1); importer(semence); attendre('carte semence', lambda: st(1).get('map', {}).get('name') == 'semence')
        onglet(2); importer(micro); attendre('carte micro', lambda: st(2).get('map', {}).get('name') == 'micro')
        onglet(0)
        assert st()['map']['columns'][st()['map']['column']] == 'DOSE' and st()['unit'] == 'kg/ha'
        page.wait_for_timeout(1500); shot(page, 'page')
        assert not [b for b in bus if b[1] == 6], 'une dose est partie avant le démarrage'; print('OK   rien n’est envoyé avant le démarrage')
        demarrer(0)
        attendre('80 kg/ha sur le bus', lambda: dernier(6) == 8000)
        attendre('dose appliquée relue', lambda: st().get('actual') == 80)
        onglet(1); demarrer(1); onglet(2); demarrer(2)
        attendre('semence 8 grains/m²', lambda: dernier(11, sem) == 8000); attendre('micro 12 kg/ha', lambda: dernier(6, mic) == 1200)
        assert dernier(6) == 8000; print('OK   trois doses différentes en même temps')
        onglet(0); aller(150, 100); attendre('semence 9,5 et micro 15', lambda: dernier(11, sem) == 9500 and dernier(6, mic) == 1500)
        attendre('120,5 kg/ha sur le bus', lambda: dernier(6) == 12050)
        page.get_by_text('+5', exact=True).click(); page.get_by_text('+5', exact=True).click()
        attendre('110 % : 132,55', lambda: dernier(6) == 13255); assert dernier(6, mic) == 1500; print('OK   le pourcentage ne touche que ce doseur'); page.wait_for_timeout(600); shot(page, 'marche')
        aller(250, 100); page.wait_for_timeout(1500); assert dernier(6) == 13255 and st()['where'] == 'last'; print('OK   zone sans valeur : dernière dose')
        page.get_by_text('Dose manuelle', exact=True).click(); page.wait_for_selector('#rm-manual')
        page.fill('#rm-manual', '60'); page.press('#rm-manual', 'Enter')
        attendre('dose manuelle 60', lambda: dernier(6) == 6000)
        page.get_by_text('Zéro (0)', exact=True).click(); attendre('zéro', lambda: dernier(6) == 0)
        aller(350, 100); page.wait_for_timeout(1500); assert st()['where'] == 'zero'; print('OK   hors de la carte : zéro')
        aller(50, 100); attendre('retour dans la carte : 88', lambda: dernier(6) == 8800)
        doses = lambda *el: len([b for b in bus if b[1] in (6, 11) and b[3] in el])
        page.locator('#rm-go').click(); attendre('engrais arrêté', lambda: not st()['on'])
        page.wait_for_timeout(2500); n, m = doses(eng), doses(sem); page.wait_for_timeout(3000)
        assert doses(eng) == n and doses(sem) > m, 'arrêt d’un seul doseur'; print('OK   engrais arrêté, les autres continuent')
        page.get_by_text('Tout arrêter', exact=True).click(); attendre('tout arrêté', lambda: not any(d['on'] for d in tout()['dosers']))
        page.wait_for_timeout(2500); n = doses(eng, sem, mic); page.wait_for_timeout(3000)
        assert doses(eng, sem, mic) == n, 'une dose continue après l’arrêt'; print('OK   plus aucune dose')
        page.keyboard.press('Escape'); page.evaluate('lnCloseAll()'); page.wait_for_timeout(500); shot(page, 'carte')
        # L'outil créé d'après sa description, et l'écran partagé carte + VT + TC.
        it = lambda: json.loads(page.evaluate('window.__it||"{}"')); outils = lambda: sorted(p.stem for p in (data/'AgOpenWeb'/'Tools').glob('*.json'))
        attendre('outil enregistré, pas changé tout seul champ ouvert', lambda: it().get('profile') == 'Seeder 6 m' and it()['waiting'] and not it()['active'])
        page.locator('#ln-share').click(); page.wait_for_selector('#cardpane.show:not(.closed) #tc-card'); page.wait_for_timeout(1200); shot(page, 'partage')
        assert page.locator('#cardpane .vt-card').first.is_visible(), 'VT absent'
        page.get_by_text('Utiliser cet outil', exact=True).click(); attendre('outil utilisé', lambda: it()['active'])
        attendre('8 tronçons pour 6 m', lambda: page.evaluate('config.tool.numSections') == 8 and abs(it()['width'] - 6) < .01)
        iso = lambda: page.evaluate('statusBar.isobus && [statusBar.isobus.sectionControl, statusBar.isobus.reported.map(Number).join("")]')
        send('section.manual'); page.wait_for_timeout(1500); print('tronçons :', iso())
        if not iso()[0]: send('isobus.sectionControl')
        def demande():
            if MODE == 'rampes': return iso()[1]
            d = re.findall(r'Section demand \(PGN 229\): (all off|all on|\d+ on: \S+)', (work/('app.log' if LANCE else 'tc.log')).read_text(errors='replace'))
            on = {n for a, b in re.findall(r'(\d+)(?:-(\d+))?', d[-1].split(': ')[1]) for n in range(int(a), int(b or a)+1)} if d and ': ' in d[-1] else set()
            return ''.join('1' if n in on else '0' for n in range(1, 15))
        attendre('les 14 tronçons de l’outil ouverts', lambda: demande() == '1' * 14)
        send('section.toggle|0'); attendre('1 rang fermé : graine 1 seule', lambda: demande() == '11' + '01111111' + '1111')
        send('section.toggle|1'); attendre('2 rangs fermés : micro 1 aussi', lambda: demande() == '11' + '00111111' + '0111')
        send('section.toggle|2'); send('section.toggle|3'); attendre('4 rangs fermés : moitié de l’engrais', lambda: demande() == '01' + '00001111' + '0011')
        page.wait_for_timeout(800); shot(page, 'troncons')
        page.set_viewport_size({'width': 1024, 'height': 640}); page.wait_for_timeout(1000); shot(page, 'petit'); page.set_viewport_size({'width': 1280, 'height': 800})
        send('section.manual'); page.wait_for_timeout(500); page.reload(); page.wait_for_function('typeof iHoldControl !== "undefined" && iHoldControl === true && config', timeout=60000)
        page.wait_for_selector('#cardpane.show:not(.closed) #tc-card', timeout=15000); print('OK   écran partagé retrouvé au redémarrage')
        page.locator('#ln-share').click(); page.wait_for_timeout(500); assert not page.locator('#cardpane.show').count(); print('OK   retour en plein écran')
        page.evaluate("() => { const t=ShareScreen.tool; ShareScreen.tool=x=>{window.__it=JSON.stringify(x); t(x)}; const d=RateMap.state; RateMap.state=x=>{window.__rm=JSON.stringify(x); d(x)}; }")
        send('field.close'); attendre('champ fermé', lambda: page.evaluate('window.__rm') and not tout().get('field'))
        print('profils :', outils()); autre = next(o for o in outils() if o != 'Seeder 6 m')
        ps[-1].terminate(); page.wait_for_timeout(9000); send('profile.configureTool|' + autre); page.wait_for_timeout(1500); avant = outils()
        ps.append(run('outil', [tool, '--can_adapter=socketcan', '--can_channel=vcan0', '--preset=seeder']))
        attendre('outil rebranché : repris tout seul', lambda: it().get('active') and it().get('said') == 'picked', 60); assert outils() == avant; print('OK   pas recréé')
        ps[-1].terminate(); attendre('outil débranché : plus de bouton', lambda: not page.locator('#rn-ratemap').is_visible(), 40)
        if MODE == 'aow':  # un épandeur à nappe courbe, comme le ZA-TS : rien dans sa description, tout pendant la connexion
            t = lambda s: bytes([len(s)]) + s.encode(); u = lambda *v: struct.pack('<%dH' % len(v), *v)
            nom = struct.pack('<Q', 0xA00A80002FE00077)
            pool = b'DVC' + u(0) + t('Epandeur essai') + t('1') + nom + t('E1') + b'NAPPE01' + bytes([102, 114, 80, 0, 85, 85, 255])
            for i, ddi, pr, tr in ((7009, 134, 0, 8), (7010, 135, 0, 8), (7011, 67, 0, 8), (7005, 160, 2, 9), (7019, 161, 0, 9), (7027, 290, 2, 8)): pool += b'DPD' + u(i, ddi) + bytes([pr, tr]) + t('x') + u(65535)
            det = lambda i, ty, n, el, pa, *c: b'DET' + u(i) + bytes([ty]) + t(n) + u(el, pa, len(c)) + u(*c)
            pool += b'DPT' + u(8003, 157) + struct.pack('<i', 3) + t('a') + u(65535) + det(1, 1, 'Ep', 0, 0) + det(1000, 2, 'Zones', 2, 1, 7005, 7019, 7027) + det(1001, 2, 'G', 21, 1000) + det(1002, 2, 'D', 22, 1000)
            for i in range(8): pool += det(3000+i, 4, 'T', 100+i, 1001, 7009, 7010, 7011)
            for i in range(8): pool += det(3500+i, 4, 'T', 500+i, 1002, 7009, 7010, 7011)
            pool += det(5000, 6, 'P', 3, 1, 8003); (work/'nappe.ddop').write_bytes(pool)
            ps.append(run('epandeur', [tool, '--can_adapter=socketcan', '--can_channel=vcan0', '--ddop=' + str(work/'nappe.ddop')]))
            attendre('épandeur vu', lambda: '(connected)' in (work/'epandeur.log').read_text(), 90)
            adr = next(int(m) for m in reversed(re.findall(r'address (\d+), state', (work/'epandeur.log').read_text())))
            can = socket.socket(socket.AF_CAN, socket.SOCK_RAW, socket.CAN_RAW); can.bind(('vcan0',))
            def nappe(bord, a, gauche=2250):
                for i in range(16):
                    y = -16875 + 2250*i; el = (100+i) if i < 8 else (492+i)
                    for ddi, v in ((134, round(-bord - a*(18000**2 - y*y))), (135, round(gauche*(i-7.5)) if i < 8 else y), (67, gauche if i < 8 else 2250)):
                        can.send(struct.pack('<IB3x8s', 0x8CCB8100 | adr, 8, bytes([el << 4 & 255 | 3, el >> 4]) + struct.pack('<Hi', ddi, v))); time.sleep(.002)
            # Redite à chaque tour : l'outil d'essai répond 0 aux questions du TC, tant qu'il en pose
            attendre('nappe en courbe, outil de 36 m utilisé', lambda: nappe(14324, 2.06e-5) or (lambda x: x.get('name') == 'Epandeur essai' and x['active'] and x['sections'] == 16 and abs(x['width'] - 36) < .01 and x.get('pattern') and len(x.get('ahead', [])) == 16)(it()), 60)
            assert abs(it()['ahead'][0] + 15.1) < .2 and abs(it()['ahead'][7] + 21) < .2, it()['ahead']
            # Le réglage Attelage, au doigt, écran partagé : une correction recule l'outil et la nappe
            page.evaluate("lnOpen('toolcfg', 'ln-vehicle', () => populateToolCfg(true))"); page.locator('[data-tab="tcs-hitch"]').click(); page.wait_for_timeout(600); shot(page, 'attelage')
            champ = page.locator('.cfg-num[data-key="tool.workingPointFromHitch"]'); assert champ.is_visible() and page.locator('#tc-isohitch').is_visible()
            champ.click(); champ.fill('1.5'); champ.press('Enter')
            attendre('correction de 1,5 m prise', lambda: it().get('pattern', {}).get('moved') == 1.5 and page.evaluate('config.tool.workingPointFromHitch') == 1.5); shot(page, 'attelage2')
            champ.fill('0'); champ.press('Enter'); attendre('correction retirée', lambda: it().get('pattern', {}).get('moved') == 0); page.evaluate('lnCloseAll()')
            send('field.openOnly|Essai'); page.wait_for_timeout(1500); send('sim.setCoords|%.9f,%.9f' % tuple(reversed(at(200, 40)))); page.locator('#ln-share').click()
            send('section.manual'); [send('sim.speedUp') for _ in range(6)]; page.wait_for_timeout(9000); shot(page, 'nappe1'); print('tronçons nappe :', page.evaluate('tick.sections'))
            nappe(7096, 2.54e-5); attendre('autre engrais : nappe plus proche', lambda: abs((it().get('ahead') or [0]*8)[7] + 15.3) < .2); page.wait_for_timeout(1500); shot(page, 'nappe2')
            nappe(7096, 2.54e-5, 2750); attendre('bordure : 4 m de plus à gauche', lambda: it().get('sides') == {'left': 22, 'right': 18} and not it()['changed'] and abs(page.evaluate('scene.toolSections[0].left') + 22) < .01); page.wait_for_timeout(2500); shot(page, 'bordure')
            nappe(7096, 2.54e-5); attendre('bordure arrêtée', lambda: 'sides' not in it() and abs(page.evaluate('scene.toolSections[0].left') + 18) < .01)
            # Les points d'ouverture (30) et de fermeture (4) de l'engrais, les temps, et la dose dite chaque seconde de chaque côté
            page.evaluate("() => { const a=Applied.state; Applied.state=x=>{window.__ap=JSON.stringify(x); a(x)}; }"); ap = lambda: json.loads(page.evaluate('window.__ap||"{}"'))
            dit = lambda el, ddi, v: can.send(struct.pack('<IB3x8s', 0x8CCB8100 | adr, 8, bytes([el << 4 & 255 | 3, el >> 4]) + struct.pack('<Hi', ddi, v)))
            point = lambda n, v: can.send(struct.pack('<IB3x8s', 0x9CE72600 | adr, 8, bytes([0xA8]) + struct.pack('<HBi', n, 255, v)))
            for d in ((2, 134, -14750), (2, 226, 2000), (2, 205, 1000), (2, 206, 1010)): dit(*d)
            point(347, 300); point(348, 1040)
            attendre('ligne d’ouverture à 12,75 m, de fermeture à 14,75 m', lambda: it().get('lines') == {'on': 12.75, 'off': 14.75} and it()['delays'].get('useOn') == 1)
            doses_ep = [20000, 15000]; parle = True
            def dire():
                while parle:
                    for el, v in ((2, sum(doses_ep)//2), (21, doses_ep[0]), (22, doses_ep[1])): dit(el, 7, v)
                    time.sleep(1)
            threading.Thread(target=dire, daemon=True).start()
            attendre('carte appliquée : ça s’enregistre', lambda: ap().get('count', 0) > 5, 40)
            page.wait_for_timeout(5000); doses_ep[:] = [30000, 25000]; page.wait_for_timeout(9000)
            assert ap()['unit'] == 'kg/ha' and ap()['scale']['count'] >= 3, ap(); print('OK   échelle', ap()['scale'], 'totaux', ap()['totals'])
            assert page.locator('#applied-legend').is_visible(); shot(page, 'applique'); page.locator('#applied-legend').click(); page.wait_for_timeout(500)
            page.get_by_text('Exporter (shapefile)', exact=True).click(); attendre('export', lambda: ap().get('said') == 'exported'); page.wait_for_timeout(500); shot(page, 'applique2')
            shp = next((data/'AgOpenWeb').rglob('applied/en-cours_*.shp')); r = shapefile.Reader(str(shp)); x, y = Transformer.from_crs(4326, 2154, always_xy=True).transform(*r.shape(0).points[0])
            assert 150 < x-X < 400 and -30 < y-Y < 230 and {round(q['DOSE']) for q in r.records()} >= {200, 150, 300, 250}, (x-X, y-Y, r.record(0)); print('OK   shapefile relu,', len(r), 'bandes')
            page.evaluate("lnCloseAll(); lnOpen('toolcfg', 'ln-vehicle', () => populateToolCfg(true))"); page.locator('[data-tab="tcs-timing"]').click(); page.wait_for_timeout(500); assert page.locator('#tc-isotimes').is_visible(); shot(page, 'temps')
            page.locator('[data-tab="tcs-sections"]').click(); page.wait_for_timeout(500); shot(page, 'tolerances')
            page.locator('[data-tab="tcs-type"]').click(); send('config.set|tool.type:trailing'); send('config.set|tool.isSteeredAxle:1'); page.wait_for_timeout(500); page.locator('[data-tab="tcs-hitch"]').click(); page.wait_for_timeout(500); shot(page, 'essieu')
            assert page.locator('[data-key="tool.steeredAxleAngle"]').is_visible(); send('config.set|tool.isSteeredAxle:0'); send('config.set|tool.type:rear'); page.evaluate('lnCloseAll()')
            page.evaluate("RateMap.state({tool:true,other:false,field:true,dosers:[['1','Zones d’épandage'],['2','Zones d’épandage gauche'],['3','Zones d’épandage droite']].map(([k,n]) => ({key:'AA-'+k+'-6',name:n,tool:'ZA-TS',state:0,ours:false,applying:false,on:false,notice:'',version:0,units:['kg/ha'],unit:'kg/ha',percent:100,manual:0,noValue:'Last'}))})"); page.evaluate("RateMap.open('')"); page.wait_for_timeout(300)
            assert page.locator('#rm-tab-AA-1-6').inner_text().startswith('Les deux côtés') and page.locator('#rm-tab-AA-3-6').inner_text().startswith('Droite'); shot(page, 'cotes'); page.evaluate('lnCloseAll()')
            avant = ap()['count']; send('field.deleteApplied'); attendre('surface effacée : carte rangée', lambda: ap()['count'] < avant and [q for q in (data/'AgOpenWeb').rglob('applied/2*.txt')])
            page.wait_for_timeout(4000); send('field.close'); page.get_by_text('Discard', exact=True).click(timeout=8000); attendre('champ fermé sans travail : carte gardée sous sa date', lambda: ap()['count'] == 0 and ap()['tool'] == '' and len([q for q in (data/'AgOpenWeb').rglob('applied/2*.shp')]) == 2); parle = False
    if LANCE:
        assert ('--can_channel=127.0.0.1' if MODE == 'aow' else '--can_channel=vcan0') in subprocess.run(['ps', 'axww'], capture_output=True, text=True).stdout
        assert not subprocess.run(['pgrep', '-x', 'AOG-TaskControl'], capture_output=True).returncode; ps[0].send_signal(2); ps[0].wait(30); time.sleep(1)
        assert subprocess.run(['pgrep', '-x', 'AOG-TaskControl'], capture_output=True).returncode; print('OK   TC lancé puis arrêté par AgOpenWeb')
    print('ESSAI MODULATION RÉUSSI')
finally:
    for p in ps: p.terminate()
    for f in ('tc', 'outil', 'app'):
        if (work/(f+'.log')).exists(): print(f'==== {f}\n' + '\n'.join((work/(f+'.log')).read_text(errors='replace').splitlines()[-40:]))
