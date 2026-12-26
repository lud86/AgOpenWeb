# AgOpenWeb
# Copyright (C) 2026 AgOpenWeb Contributors
# SPDX-License-Identifier: Apache-2.0
# Essai du choix de dossier dans l'application réelle (Linux, sans fenêtre), en français.
# usage : essai_dossier.py <dossier de l'application> <dossier de travail>
import os, pathlib, re, subprocess, sys, time, urllib.request
from playwright.sync_api import sync_playwright
app, work = pathlib.Path(sys.argv[1]).resolve(), pathlib.Path(sys.argv[2]).resolve()
home, dest = work/'home', work/'Mes données'
(home/'Documents').mkdir(parents=True); dest.mkdir()
env = {k: v for k, v in os.environ.items() if k != 'AGOPENWEB_DATA' and not k.startswith('XDG')} | {'HOME': str(home)}
def start():
    p = subprocess.Popen([str(app/'AgOpenWeb.Desktop'), '--headless'], env=env, cwd=work, stdout=open(work/'app.log', 'a'), stderr=subprocess.STDOUT)
    for _ in range(60):
        try: urllib.request.urlopen('http://localhost:5174', timeout=2); return p
        except OSError: time.sleep(1)
    print((work/'app.log').read_text()[-3000:]); sys.exit('ne démarre pas')
def stop(p): p.terminate(); p.wait(40)
def state(page): return page.evaluate('JSON.parse(appInfo.dataFolderJson)')
with sync_playwright() as pw:
    br = pw.chromium.launch(channel='chrome', args=['--enable-unsafe-swiftshader'])
    def openpage():
        page = br.new_page(viewport={'width': 1280, 'height': 800})
        page.on('pageerror', lambda e: print('ERREUR PAGE', e))
        page.goto('http://localhost:5174')
        page.wait_for_function('typeof iHoldControl !== "undefined" && iHoldControl === true && appInfo', timeout=60000)
        return page
    p = start(); page = openpage()
    print('VT actif :', page.evaluate('!document.body.classList.contains("fs-no-vt")'))
    before = state(page); print('avant :', before)
    old = pathlib.Path(before['current']); (old/'Fields'/'Essai').mkdir(parents=True); (old/'Fields'/'Essai'/'note.txt').write_text('ok')
    page.evaluate("transport.send('app.setLanguage|fr')"); page.wait_for_function("I18n.language==='fr'")
    page.evaluate("lnOpen('appsettings','ln-filemenu',renderAppSettings)")
    page.get_by_text('Changer de dossier…').click()
    page.wait_for_selector('#as-folder-list')
    # Descendre jusqu'au dossier voulu, un appui à la fois.
    page.locator('#as-folder-list button', has_text=re.compile('^/$')).first.click()
    page.wait_for_function("JSON.parse(appInfo.dataFolderJson).browse.path==='/'")
    here = pathlib.Path('/')
    for part in dest.parts[1:]:
        here = here/part
        page.locator('#as-folder-list button').get_by_text(part, exact=True).or_(page.locator('#as-folder-list button', has_text=re.compile('^'+re.escape(part)+'$'))).first.click()
        page.wait_for_function('p => JSON.parse(appInfo.dataFolderJson).browse.path===p', arg=str(here))
    page.screenshot(path=str(work/'liste.png'))
    page.get_by_text('Utiliser ce dossier').click()
    page.wait_for_selector('#dlg-confirm.open'); print('confirmation :', page.locator('#dlgc-msg').inner_text())
    page.screenshot(path=str(work/'confirmation.png'))
    page.locator('#dlg-confirm button').last.click()
    page.wait_for_function("JSON.parse(appInfo.dataFolderJson).pending!==''")
    print('en attente :', state(page)['pending'])
    page.close(); stop(p)
    p = start(); page = openpage(); after = state(page); print('après :', after)
    dirs = page.evaluate('appInfo.directories'); print(dirs)
    assert after['current'] == str(dest/'AgOpenWeb'), after
    assert all(d['path'].startswith(str(dest)) for d in dirs)
    assert (dest/'AgOpenWeb'/'Fields'/'Essai'/'note.txt').read_text() == 'ok' and (old/'Fields'/'Essai'/'note.txt').exists()
    page.evaluate("lnOpen('appsettings','ln-filemenu',renderAppSettings)"); page.wait_for_timeout(500)
    page.screenshot(path=str(work/'apres.png'))
    page.close(); stop(p); br.close()
print('ESSAI RÉUSSI')
