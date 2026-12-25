// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// App Settings: choosing the folder the data is kept in (lud86 fork). The host lists its folders
// and answers in the AppInfo frame (DataFolderChoice). Its texts are here, in English and French,
// and not in i18n/en.json, which upstream regenerates.

const DATA_FOLDER_TEXT = {
  en: {
    change: 'Change folder…', cancel: 'Cancel', use: 'Use this folder', undo: 'Keep the current folder',
    places: 'Choose a drive or a folder', up: '← Up', none: 'No folder inside',
    target: 'Data will be in: {p}', isCurrent: 'This is the folder in use.',
    pending: 'From the next start: {p}. Close AgOpenWeb and start it again.',
    missing: 'Folder not found: {p}. Documents is used until it is back and AgOpenWeb is restarted.',
    locked: 'Set by AGOPENWEB_DATA on this computer; it can’t be changed here.',
    title: 'Change the data folder',
    copy: 'At the next start, fields, vehicles and settings are copied to {p}. The old folder is not deleted.',
    exists: '{p} already has AgOpenWeb data{d}. It will be used as it is. The current data stays in {c} and is NOT copied.',
    of: ' (last saved {d})',
    err: { notfound: 'This folder can’t be opened.', notwritable: 'AgOpenWeb can’t write in this folder.', inside: 'This folder is inside the current data.',
      program: 'Not in the program’s folder: an update would erase the data.', copy: 'Copying the data failed; the old folder is still used.', save: 'The choice couldn’t be saved.' },
  },
  fr: {
    change: 'Changer de dossier…', cancel: 'Annuler', use: 'Utiliser ce dossier', undo: 'Garder le dossier actuel',
    places: 'Choisis un disque ou un dossier', up: '← Dossier parent', none: 'Aucun sous-dossier',
    target: 'Les données seront dans : {p}', isCurrent: 'C’est le dossier utilisé actuellement.',
    pending: 'Au prochain démarrage : {p}. Ferme AgOpenWeb et relance-le.',
    missing: 'Dossier introuvable : {p}. Documents est utilisé jusqu’à son retour et au redémarrage d’AgOpenWeb.',
    locked: 'Fixé par AGOPENWEB_DATA sur cet ordinateur : non modifiable ici.',
    title: 'Changer le dossier des données',
    copy: 'Au prochain démarrage, les champs, véhicules et réglages seront copiés dans {p}. L’ancien dossier ne sera pas effacé.',
    exists: '{p} contient déjà des données AgOpenWeb{d}. Elles seront utilisées telles quelles. Les données actuelles restent dans {c} et ne sont PAS copiées.',
    of: ' (enregistrées le {d})',
    err: { notfound: 'Impossible d’ouvrir ce dossier.', notwritable: 'AgOpenWeb ne peut pas écrire dans ce dossier.', inside: 'Ce dossier est à l’intérieur des données actuelles.',
      program: 'Pas dans le dossier du programme : une mise à jour effacerait les données.', copy: 'La copie des données a échoué ; l’ancien dossier est toujours utilisé.', save: 'Le choix n’a pas pu être enregistré.' },
  },
};
let dataFolderOpen = false;   // the folder list is open on this screen
let dataFolderShown = '';     // what is drawn, so a new log line doesn't redraw the list under a finger

function renderDataFolder() {
  const json = appInfo ? appInfo.dataFolderJson : '';
  let box = document.getElementById('as-folder');
  if (!json) { if (box) box.remove(); dataFolderShown = ''; return; }
  if (!box) {
    box = document.createElement('div'); box.id = 'as-folder'; box.setAttribute('translate', 'no');
    box.style.cssText = 'margin-top:8px;display:flex;flex-direction:column;gap:6px';
    document.getElementById('as-dirs').after(box);
    dataFolderShown = '';
  }
  const key = json + '|' + dataFolderOpen + '|' + I18n.language;
  if (key === dataFolderShown) return;
  dataFolderShown = key;

  const s = JSON.parse(json);
  const T = DATA_FOLDER_TEXT[String(I18n.language).startsWith('fr') ? 'fr' : 'en'];
  const fill = (text, v) => text.replace(/\{(\w)\}/g, (m, k) => v[k] ?? '');
  const button = (label, fn) => {
    const b = document.createElement('button'); b.className = 'lang-btn'; b.textContent = label;
    b.style.minHeight = '44px'; b.style.flex = '1';
    b.addEventListener('click', e => { e.stopPropagation(); fn(); });
    return b;
  };
  const note = (text, color) => {
    const d = document.createElement('div'); d.className = 'as-dirpath'; d.textContent = text;
    if (color) d.style.color = color;
    box.appendChild(d);
  };
  const row = (...buttons) => {
    const d = document.createElement('div'); d.style.cssText = 'display:flex;gap:6px';
    d.append(...buttons); box.appendChild(d);
  };
  const setOpen = open => { dataFolderOpen = open; renderDataFolder(); };
  const choose = path => { transport.send('app.folder.choose|' + path); setOpen(false); };

  box.innerHTML = '';
  if (s.locked) { note(T.locked); return; }
  if (s.error) note(T.err[s.error] || s.error, '#ff7a6b');
  if (s.missing) note(fill(T.missing, { p: s.missing }), '#ff7a6b');
  if (s.pending) note(fill(T.pending, { p: s.pending }), '#ffb347');

  const b = s.browse;
  if (!dataFolderOpen || !b) {
    const row1 = [button(T.change, () => { transport.send('app.folder.browse|'); setOpen(true); })];
    if (s.pending) row1.push(button(T.undo, () => choose(s.current)));
    row(...row1);
    return;
  }

  note(b.path || T.places);
  const list = document.createElement('div');
  list.id = 'as-folder-list';
  list.style.cssText = 'max-height:240px;overflow:auto;display:flex;flex-direction:column;gap:4px';
  const add = (label, path) => {
    const x = button(label, () => transport.send('app.folder.browse|' + path));
    x.style.cssText = 'flex:none;min-height:44px;height:auto;text-align:left;padding:4px 10px;word-break:break-all';
    list.appendChild(x);
  };
  if (b.parent !== undefined) add(T.up, b.parent);
  for (const f of b.folders) add(f.name, f.path);
  if (!b.folders.length) { const d = document.createElement('div'); d.className = 'trk-empty'; d.textContent = T.none; list.appendChild(d); }
  box.appendChild(list);

  const buttons = [button(T.cancel, () => setOpen(false))];
  if (b.path) {
    note(b.isCurrent ? T.isCurrent : fill(T.target, { p: b.target }));
    if (!b.isCurrent) buttons.push(button(T.use, () => showConfirm(T.title,
      b.hasData ? fill(T.exists, { p: b.target, c: s.current, d: b.dataDate ? fill(T.of, { d: b.dataDate }) : '' }) : fill(T.copy, { p: b.target }),
      () => choose(b.path))));
  }
  row(...buttons);
}
