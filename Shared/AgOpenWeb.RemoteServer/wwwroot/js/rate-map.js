// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// Variable rate from prescription maps (lud86 fork): the button (there while an ISOBUS implement that takes a rate is
// connected), its page with one tab per doser of the implement, and the map of the doser chosen there, drawn under the
// worked area. The host finds and sends the doses (RateMapService). The texts are here, in English and French, and not in i18n/en.json, which upstream regenerates.

const RateMap = (() => {
  const TEXT = {
    en: {
      title: 'Variable rate', tool: 'Dosers', both: 'Both sides', whole: 'Together', appliedMap: 'Map of what was applied…', stopAll: 'Stop all', applying: 'Stop the implement for a moment: it can’t take this doser while working.', map: 'Map', import: 'Import a map…', remove: 'Remove', nomap: 'No map for this doser in this field.', openfield: 'Open a field to import its map.',
      hint: 'Shapefile (.shp + .dbf + .prj together, or a .zip) or GeoJSON', zones: '{n} zones', column: 'Dose column', unit: 'Unit in the map',
      percent: 'Percentage applied', none: 'Where the map has no value', Last: 'Last dose of the map', Manual: 'Manual dose', Zero: 'Zero (0)',
      start: 'Start this doser', stop: 'Stop this doser', here: 'Dose here', actual: 'Applied', confirm: 'Start variable rate',
      sure: '{tool}: from {min} to {max} {unit} ({p} % of the map). Where the map has no value: {none}. Check the unit before starting.',
      removeSure: 'Remove this doser’s map from this field?', reading: 'Reading the map…', again: 'Ask again', viewonly: 'View only: another screen has control',
      where: { map: 'from the map', last: 'no value here: last dose', manual: 'no value here: manual dose', zero: 'no value here: zero', default: 'map not entered yet: the implement’s default dose', gps: 'No GPS position: no dose is sent' },
      state: { 0: 'The implement uses its own dose', 1: 'Waiting for the implement…', 2: 'The implement follows the map', 3: 'The implement refused the dose', 4: 'Link lost: the implement’s default dose', 5: 'The implement’s default dose', 6: 'The implement keeps its own dose', 7: 'The implement has not handed the dose back' },
      waiting: 'Waiting for the task controller…',
      notice: { field: 'Stopped: the field was closed.', gone: 'Stopped: the implement is no longer connected.', other: 'RateController is running: close it, only one program may send the dose.', nomap: 'Import a map first.', notool: 'This doser is not connected.', channels: 'Five dosers at most at the same time.',
        values: 'This column has no usable dose.', save: 'The map couldn’t be saved in the field’s folder.', unreadable: 'The map saved with this field couldn’t be read: import it again.' },
      refuse: { format: 'File not recognised: .shp + .dbf + .prj, .zip or GeoJSON.', dbf: 'The .dbf file is missing: pick .shp, .dbf and .prj together.', several: 'Several maps in these files: pick only one.', polygons: 'This map has no zones (polygons).',
        columns: 'No column of numbers in this map.', empty: 'This map is empty.', projection: 'Coordinate system not recognised. Export the map in WGS84.', coordinates: 'The coordinates don’t match the coordinate system.', damaged: 'Damaged or incomplete file.',
        toolarge: 'This map is too large.', far: 'This map is more than 5 km from the open field.', nofield: 'Open a field first.', on: 'Stop this doser first.', notool: 'This doser is no longer connected.', save: 'The map couldn’t be saved in the field’s folder.', link: 'The file couldn’t be sent.' },
    },
    fr: {
      title: 'Modulation', tool: 'Doseurs', both: 'Les deux côtés', whole: 'Ensemble', appliedMap: 'Carte de ce qui a été appliqué…', stopAll: 'Tout arrêter', applying: 'Arrête l’outil un instant : il ne peut pas prendre ce doseur en plein travail.', map: 'Carte', import: 'Importer une carte…', remove: 'Retirer', nomap: 'Aucune carte pour ce doseur dans ce champ.', openfield: 'Ouvre un champ pour importer sa carte.',
      hint: 'Shapefile (.shp + .dbf + .prj ensemble, ou un .zip) ou GeoJSON', zones: '{n} zones', column: 'Colonne de la dose', unit: 'Unité de la carte',
      percent: 'Pourcentage appliqué', none: 'Zones sans valeur', Last: 'Dernière dose de la carte', Manual: 'Dose manuelle', Zero: 'Zéro (0)',
      start: 'Démarrer ce doseur', stop: 'Arrêter ce doseur', here: 'Dose ici', actual: 'Appliquée', confirm: 'Démarrer la modulation',
      sure: '{tool} : de {min} à {max} {unit} ({p} % de la carte). Zones sans valeur : {none}. Vérifie bien l’unité avant de démarrer.',
      removeSure: 'Retirer la carte de ce doseur dans ce champ ?', reading: 'Lecture de la carte…', again: 'Redemander', viewonly: 'Lecture seule : un autre écran a la main',
      where: { map: 'valeur de la carte', last: 'sans valeur ici : dernière dose', manual: 'sans valeur ici : dose manuelle', zero: 'sans valeur ici : zéro', default: 'pas encore entré dans la carte : dose par défaut de l’outil', gps: 'Pas de position GPS : aucune dose envoyée' },
      state: { 0: 'L’outil utilise sa propre dose', 1: 'En attente de l’outil…', 2: 'L’outil suit la carte', 3: 'L’outil a refusé la dose', 4: 'Liaison perdue : dose par défaut de l’outil', 5: 'Dose par défaut de l’outil', 6: 'L’outil garde sa propre dose', 7: 'L’outil n’a pas rendu la main sur la dose' },
      waiting: 'En attente du Task Controller…',
      notice: { field: 'Arrêté : le champ a été fermé.', gone: 'Arrêté : l’outil n’est plus connecté.', other: 'RateController est ouvert : ferme-le, un seul programme peut envoyer la dose.', nomap: 'Importe d’abord une carte.', notool: 'Ce doseur n’est pas connecté.', channels: 'Cinq doseurs au maximum en même temps.',
        values: 'Cette colonne ne contient pas de dose utilisable.', save: 'La carte n’a pas pu être enregistrée dans le dossier du champ.', unreadable: 'La carte enregistrée avec ce champ est illisible : importe-la à nouveau.' },
      refuse: { format: 'Fichier non reconnu : .shp + .dbf + .prj, .zip ou GeoJSON.', dbf: 'Le fichier .dbf manque : choisis .shp, .dbf et .prj ensemble.', several: 'Plusieurs cartes dans ces fichiers : choisis-en une seule.', polygons: 'Cette carte ne contient pas de zones (polygones).',
        columns: 'Aucune colonne de chiffres dans cette carte.', empty: 'Cette carte est vide.', projection: 'Système de coordonnées non reconnu. Exporte la carte en WGS84.', coordinates: 'Les coordonnées ne correspondent pas au système indiqué.', damaged: 'Fichier abîmé ou incomplet.',
        toolarge: 'Cette carte est trop grande.', far: 'Cette carte est à plus de 5 km du champ ouvert.', nofield: 'Ouvre d’abord un champ.', on: 'Arrête d’abord ce doseur.', notool: 'Ce doseur n’est plus connecté.', save: 'La carte n’a pas pu être enregistrée dans le dossier du champ.', link: 'Le fichier n’a pas pu être envoyé.' },
    },
  };
  // Low to high; colours that stay apart on day and night maps and under the green of the worked area.
  const COLORS = ['#d73027', '#fc8d59', '#fee08b', '#d9ef8b', '#67a9cf', '#2166ac', '#5e3c99'];
  const T = () => TEXT[String(I18n.language).startsWith('fr') ? 'fr' : 'en'];
  const fill = (t, v) => t.replace(/\{(\w+)\}/g, (m, k) => v[k] ?? '');
  const num = v => v == null ? '–' : (Math.abs(v) >= 100 ? Math.round(v * 10) / 10 : Math.round(v * 100) / 100).toLocaleString(String(I18n.language).startsWith('fr') ? 'fr' : 'en');
  // s: the host's state; chosen: the doser this screen shows (its key); d: that doser's part of s.
  let s = null, d = null, chosen = '', zones = null, zonesOf = '', classes = [];
  let image = null, imageBox = null, imageFor = null;
  let message = '', built = '';

  // ---- The map under the worked area ----

  // Up to seven values: a colour each. More: seven equal steps.
  function classify() {
    const values = [...new Set(zones.map(z => z.v).filter(v => v !== null))].sort((a, b) => a - b);
    if (!values.length) { classes = []; return; }
    const pick = (i, n) => COLORS[n === 1 ? 3 : Math.round(i * (COLORS.length - 1) / (n - 1))];
    if (values.length <= COLORS.length) { classes = values.map((v, i) => ({ min: v, max: v, color: pick(i, values.length) })); return; }
    const lo = values[0], step = (values[values.length - 1] - lo) / COLORS.length;
    classes = COLORS.map((color, i) => ({ min: lo + i * step, max: lo + (i + 1) * step, color }));
  }
  const colorOf = v => v === null ? null : (classes.find(c => v <= c.max + 1e-9) || classes[classes.length - 1]).color;

  async function load(of) {
    zonesOf = of;
    let got = [];
    if (d && d.map) try { got = await (await fetch('/ratemap/zones/' + encodeURIComponent(d.key))).json(); } catch (_) { /* drawn without */ }
    if (of !== zonesOf) return; // another doser or map since
    zones = got.length ? got : null;
    if (zones) classify(); else classes = [];
    paint();
    built = ''; render();
  }

  // Painted once into a picture placed on the ground, so the number of zones costs nothing per frame.
  function paint() {
    image = null; imageBox = null;
    if (!zones) return;
    let e0 = Infinity, n0 = Infinity, e1 = -Infinity, n1 = -Infinity;
    for (const z of zones) for (const r of z.r) for (let i = 0; i < r.length; i += 2) {
      e0 = Math.min(e0, r[i]); e1 = Math.max(e1, r[i]); n0 = Math.min(n0, r[i + 1]); n1 = Math.max(n1, r[i + 1]);
    }
    const w = e1 - e0, h = n1 - n0;
    if (!(w > 0 && h > 0)) return;
    const k = Math.min(8, 2048 / Math.max(w, h));
    const cv = document.createElement('canvas');
    cv.width = Math.max(1, Math.round(w * k)); cv.height = Math.max(1, Math.round(h * k));
    const ctx = cv.getContext('2d'), kx = cv.width / w, ky = cv.height / h;
    ctx.globalAlpha = 0.6; ctx.lineWidth = 1; ctx.strokeStyle = 'rgba(0,0,0,0.6)';
    for (const z of zones) {
      ctx.beginPath();
      for (const r of z.r) {
        for (let i = 0; i < r.length; i += 2) ctx[i ? 'lineTo' : 'moveTo']((r[i] - e0) * kx, (n1 - r[i + 1]) * ky);
        ctx.closePath();
      }
      const c = colorOf(z.v);
      if (c) { ctx.fillStyle = c; ctx.fill('evenodd'); }
      if (zones.length <= 3000) ctx.stroke();
    }
    image = cv; imageBox = { e0, n0, e1, n1 };
  }
  let sk = null;
  function draw(canvas) {
    if (imageFor !== image) { if (sk) sk.delete(); sk = image ? CK.MakeImageFromCanvasImageSource(image) : null; imageFor = image; }
    if (sk) drawImageWorldSk(canvas, sk, imageBox.e0, imageBox.n0, imageBox.e1, imageBox.n1, CK.FilterMode.Linear);
  }

  // ---- The button ----

  const btn = document.getElementById('rn-ratemap');
  btn.addEventListener('pointerdown', e => {
    e.preventDefault(); e.stopPropagation();
    if (panel.classList.contains('open')) lnCloseAll(); else { message = ''; built = ''; lnOpen('ratemap', null, render); }
  });
  const follows = x => x.ours && x.state === 2 && x.where !== 'gps';
  function renderButton() {
    btn.style.display = s && s.tool ? '' : 'none';
    if (!s || !s.tool) return;
    btn.title = T().title;
    const on = s.dosers.filter(x => x.on);
    btn.style.background = !on.length ? '' : on.every(follows) ? '#1f8f3f' : '#b35c00';
    btn.style.color = on.length ? '#fff' : '';
    btn.innerHTML = '<svg viewBox="0 0 24 24" width="26" height="26" aria-hidden="true"><path d="M3 5l6-2 6 2 6-2v16l-6 2-6-2-6 2z" fill="none" stroke="currentColor" stroke-width="1.6"/><path d="M4 12l5-2v8l-5 2z" fill="#d73027"/><path d="M10 4l5 2v7l-5-2z" fill="#fee08b"/><path d="M16 12l4-2v8l-4 2z" fill="#2166ac"/></svg><span class="rn-sub" style="color:inherit"></span>';
    // One doser on: its dose. Several: how many of the implement's.
    btn.lastChild.textContent = on.length === 1 ? (on[0].dose === undefined ? '–' : num(on[0].dose)) : on.length ? on.length + '/' + s.dosers.length : 'TC';
  }

  // ---- The page ----

  const panel = document.createElement('div');
  panel.id = 'ratemap'; panel.className = 'ln-panel'; panel.setAttribute('translate', 'no'); panel.style.width = '430px';
  document.getElementById('appsettings').after(panel);
  panel.addEventListener('pointerdown', e => e.stopPropagation());
  LN_NAV_PANELS.push('ratemap');
  const picker = document.createElement('input');
  picker.type = 'file'; picker.multiple = true; picker.id = 'rm-file'; picker.style.display = 'none';
  picker.accept = '.shp,.dbf,.prj,.zip,.geojson,.json';
  document.body.appendChild(picker);
  picker.addEventListener('change', () => { const files = [...picker.files]; picker.value = ''; if (files.length) importFiles(files); });

  let importFor = ''; // the doser the files being picked are for
  async function importFiles(files) {
    message = T().reading; built = ''; render();
    let reply = 'link';
    try {
      const parts = [], u32 = n => { const b = new Uint8Array(4); new DataView(b.buffer).setUint32(0, n, true); return b; };
      for (const f of files) { const name = new TextEncoder().encode(f.name); parts.push(u32(name.length), name, u32(f.size), f); }
      const res = await fetch('/ratemap/import?' + new URLSearchParams({ client: myClientId || '', key: importFor || chosen }), { method: 'POST', body: new Blob(parts) });
      reply = res.ok ? await res.text() : res.status === 403 ? 'viewonly' : res.status === 413 ? 'toolarge' : 'link';
    } catch (_) { /* the link: said below */ }
    message = reply === '' ? '' : reply === 'viewonly' ? T().viewonly : T().refuse[reply] || reply;
    built = ''; render();
  }

  const el = (tag, cls, text) => { const d = document.createElement(tag); if (cls) d.className = cls; if (text !== undefined) d.textContent = text; return d; };
  function button(text, fn, active, off) {
    const b = el('button', 'lang-btn' + (active ? ' active' : ''), text);
    b.style.cssText = 'min-height:44px;height:auto;flex:1;padding:4px 8px'; b.disabled = !!off; if (off) b.style.opacity = 0.45;
    b.addEventListener('click', e => { e.stopPropagation(); if (iHoldControl) fn(); else { message = T().viewonly; built = ''; render(); } });
    return b;
  }
  function row(...items) { const r = el('div'); r.style.cssText = 'display:flex;gap:6px;align-items:center;margin-top:4px'; r.append(...items); panel.appendChild(r); return r; }
  const label = t => { const l = el('div', 'cfg-label', t); l.style.marginTop = '10px'; panel.appendChild(l); };
  function select(options, value, fn, off) {
    const x = el('select', 'cfg-sel'); x.style.cssText = 'flex:1;height:44px;min-width:0'; x.disabled = !!off || !iHoldControl;
    for (const [v, t] of options) { const o = el('option', '', t); o.value = v; x.appendChild(o); }
    x.value = value; x.addEventListener('change', () => fn(x.value)); return x;
  }
  function numberBox(id, value, fn) {
    const i = el('input', 'cfg-num'); i.id = id; i.type = 'text'; i.inputMode = 'decimal'; i.dataset.numField = '1'; i.style.cssText = 'height:44px;width:90px;text-align:center';
    i.value = value; i.readOnly = !iHoldControl;
    i.addEventListener('change', () => { if (i.value.trim() !== '') fn(i.value.trim()); built = ''; });
    i.addEventListener('keydown', e => { if (e.key === 'Enter') i.blur(); });
    return i;
  }

  const nameOf = x => x.name || x.tool || x.key;
  // Short names for the dosers of one implement: a spreader calls its three "Zones d'épandage", "Zones d'épandage gauche"
  // and "Zones d'épandage droite", and what they share says nothing. As DoserNames in the AgOpenGPS version of this fork.
  const SIDES = ['gauche', 'droite', 'droit', 'left', 'right', 'links', 'rechts'];
  function shortNames(names) {
    if (names.length < 2 || names.some(n => !n.trim())) return names;
    const words = names.map(n => n.trim().split(/ +/)), least = Math.min(...words.map(w => w.length));
    let shared = 0;
    while (shared < least && words.every(w => w[shared].toLowerCase() === words[0][shared].toLowerCase())) shared++;
    const rest = words.map(w => w.slice(shared).join(' '));
    if (!shared || new Set(rest.map(r => r.toLowerCase())).size < rest.length) return names;
    if (rest.some(r => r && !/\p{L}/u.test(r))) return names; // "Trémie 1", "Trémie 2": the bare number wouldn't say of what
    const sides = rest.every(r => !r || SIDES.includes(r.toLowerCase()));
    return rest.map(r => !r ? (sides ? T().both : T().whole) : r[0].toUpperCase() + r.slice(1));
  }
  const short = {}; // by the doser's key
  function nameTabs() {
    const tools = {};
    for (const x of s.dosers) (tools[x.key.split('-')[0]] = tools[x.key.split('-')[0]] || []).push(x);
    for (const own of Object.values(tools)) shortNames(own.map(nameOf)).forEach((n, i) => { short[own[i].key] = n; });
  }
  const isWhole = x => short[x.key] === T().both || short[x.key] === T().whole;
  // The parts that change while driving are updated in place; the rest is rebuilt only when it differs,
  // and never under a box being typed in.
  function render() {
    if (!s || !panel.classList.contains('open')) return;
    const t = T(), typing = panel.contains(document.activeElement) && ['INPUT', 'SELECT'].includes(document.activeElement.tagName);
    const { dose, actual, where, state, ours, applying, ...rest } = d || {};
    const key = JSON.stringify([rest, s.other, s.field, s.dosers.map(x => [x.key, x.name, x.tool, x.on]), message, I18n.language, iHoldControl, zonesOf, classes.length]);
    if (key !== built && !typing) { built = key; build(t); }
    live(t);
  }
  function live(t) {
    for (const x of s.dosers) {
      const tab = document.getElementById('rm-tab-' + x.key); if (!tab) continue;
      tab.lastChild.textContent = x.map ? (x.dose === undefined ? '–' : num(x.dose) + ' ' + x.unit) : '';
      tab.style.borderColor = x.on ? (follows(x) ? '#39c46a' : '#ffb347') : '';
      tab.style.borderWidth = x.on ? '3px' : '';
    }
    const box = document.getElementById('rm-dose'); if (!box || !d) return;
    box.textContent = d.dose === undefined ? '–' : num(d.dose) + ' ' + d.unit;
    document.getElementById('rm-where').textContent = t.where[d.where] || '';
    document.getElementById('rm-actual').textContent = d.actual === undefined ? '' : t.actual + ' : ' + num(d.actual) + ' ' + d.unit;
    const st = document.getElementById('rm-state');
    st.textContent = !d.on ? '' : !d.ours ? (d.applying ? t.applying : t.waiting) : t.state[d.state] || '';
    st.style.color = follows(d) ? '#39c46a' : '#ffb347';
    document.getElementById('rm-again').style.display = d.on && [3, 7].includes(d.state) ? '' : 'none';
  }
  function build(t) {
    const scroll = panel.scrollTop;
    panel.innerHTML = '';
    const head = el('div', 'ln-hdr'); const x = el('button', 'ln-x', '✕');
    x.addEventListener('pointerdown', e => { e.stopPropagation(); lnCloseAll(); });
    head.append(el('span', 'ln-hdr-title', t.title), x); panel.appendChild(head);
    const say = (text, color) => { const m = el('div', 'as-dirpath', text); m.style.cssText = 'margin-top:6px;font-size:13px;word-break:normal;color:' + color; panel.appendChild(m); };
    if (s.other) say(t.notice.other, '#ff7a6b');
    if (!d) return;

    // One tab per doser, as the task controller lists them; any screen may look at any of them.
    label(t.tool + (d.tool ? ' – ' + d.tool : ''));
    const tabs = el('div'); tabs.style.cssText = 'display:grid;grid-template-columns:repeat(' + Math.min(3, s.dosers.length) + ',1fr);gap:6px;margin-top:4px'; panel.appendChild(tabs);
    for (const q of s.dosers) {
      const b = el('button', 'lang-btn' + (q === d ? ' active' : '')); b.id = 'rm-tab-' + q.key;
      b.style.cssText = 'min-height:52px;height:auto;padding:4px 6px;min-width:0;overflow:hidden';
      const small = el('div'); small.style.cssText = 'font-weight:500;opacity:0.85;margin-top:2px';
      b.append(el('div', '', short[q.key]), small);
      b.addEventListener('click', e => { e.stopPropagation(); message = ''; choose(q.key); });
      tabs.appendChild(b);
    }
    if (s.dosers.filter(q => q.on).length > 1) row(button(t.stopAll, () => transport.send('ratemap.allOff')));
    if (d.notice && d.notice !== 'other') say(t.notice[d.notice] || d.notice, '#ff7a6b');
    if (message) say(message, message === t.reading ? 'var(--text-2)' : '#ff7a6b');

    if (Applied.any()) row(button(t.appliedMap, () => {})).firstChild.onclick = e => { e.stopPropagation(); Applied.open(); };

    // The doser these controls are for, whatever is shown by the time one is used.
    const key = d.key;
    const send = (cmd, arg) => transport.send('ratemap.' + cmd + '|' + key + (arg === undefined ? '' : '\t' + arg));
    label(t.map);
    if (!s.field) { say(t.openfield, 'var(--text-2)'); return; }
    if (d.map) say(d.map.name + ' (' + fill(t.zones, { n: d.map.zones }) + ')', 'var(--text)');
    else say(t.nomap, 'var(--text-2)');
    const io = [button(t.import, () => { importFor = key; picker.click(); }, false, d.on)];
    if (d.map) { const b = button(t.remove, () => showConfirm(t.title, t.removeSure, () => send('remove')), false, d.on); b.style.flex = '0 0 100px'; io.push(b); }
    row(...io);
    if (!d.map) { say(t.hint, 'var(--text-dim)'); panel.scrollTop = scroll; return; }

    const a = el('div'), b = el('div'); a.style.flex = b.style.flex = '1'; a.style.minWidth = b.style.minWidth = '0';
    a.append(el('div', 'cfg-label', t.column), select(d.map.columns.map((c, i) => [String(i), c]), String(d.map.column), v => send('column', v), d.on));
    b.append(el('div', 'cfg-label', t.unit), select(d.units.map(u => [u, u]), d.unit, v => send('unit', v), d.on));
    for (const q of [a, b]) q.lastChild.style.width = '100%';
    row(a, b).style.marginTop = '10px';

    const legend = el('div'); legend.id = 'rm-legend'; legend.style.cssText = 'display:flex;flex-wrap:wrap;gap:4px 12px;margin-top:8px;font:600 12px system-ui,sans-serif;color:var(--text-2)';
    for (const c of classes) {
      const i = el('span'), dot = el('i'); dot.style.cssText = 'display:inline-block;width:14px;height:14px;border-radius:3px;vertical-align:-2px;margin-right:4px;background:' + c.color;
      i.append(dot, c.min === c.max ? num(c.min) : num(c.min) + ' – ' + num(c.max)); legend.appendChild(i);
    }
    panel.appendChild(legend);

    label(t.percent);
    // Counted here too: the host's answer takes a moment, and quick taps must all count.
    const step = by => () => { d.percent = Math.max(0, Math.min(200, d.percent + by)); send('percent', d.percent); document.getElementById('rm-percent').value = d.percent; };
    const pc = el('span', '', '%'); pc.style.color = 'var(--text)';
    row(button('−5', step(-5)), button('−1', step(-1)), numberBox('rm-percent', d.percent, v => send('percent', v)), pc, button('+1', step(1)), button('+5', step(5)));

    label(t.none);
    row(...['Last', 'Manual', 'Zero'].map(m => button(t[m], () => send('noValue', m), d.noValue === m)));
    if (d.noValue === 'Manual') { const u = el('span', '', d.unit); u.style.color = 'var(--text)'; row(numberBox('rm-manual', d.manual, v => send('manual', v)), u); }

    const box = el('div'); box.style.cssText = 'margin-top:12px;padding:10px;border:1px solid var(--border);border-radius:8px;color:var(--text)';
    box.innerHTML = '<div class="cfg-label"></div><div id="rm-dose" style="font:700 26px system-ui,sans-serif"></div><div id="rm-where" style="font:500 13px system-ui,sans-serif"></div><div id="rm-actual" style="font:600 14px system-ui,sans-serif;margin-top:4px"></div><div id="rm-state" style="font:600 13px system-ui,sans-serif;margin-top:4px"></div>';
    box.firstChild.textContent = t.here;
    const again = button(t.again, () => send('ask')); again.id = 'rm-again'; again.style.marginTop = '6px'; box.appendChild(again);
    panel.appendChild(box);

    const go = d.on ? button(t.stop, () => send('off'))
      : button(t.start, () => {
        const p = d.percent / 100;
        showConfirm(t.confirm, fill(t.sure, { tool: nameOf(d), min: num(d.map.min * p), max: num(d.map.max * p), unit: d.unit, p: d.percent,
          none: d.noValue === 'Manual' ? num(d.manual) + ' ' + d.unit : t[d.noValue].toLowerCase() }), () => send('on'));
      }, false, s.other || d.map.min === undefined);
    go.id = 'rm-go'; go.style.cssText += ';min-height:52px;font-size:15px;color:#fff;background:' + (d.on ? '#b3261e' : '#1f8f3f');
    row(go).style.marginTop = '10px';
    panel.scrollTop = scroll;
  }

  function choose(key) { chosen = key; built = ''; show(); }
  function show() {
    nameTabs();
    d = s.dosers.find(x => x.key === chosen) || s.dosers.find(isWhole) || s.dosers[0] || null;
    chosen = d ? d.key : '';
    const of = d ? d.key + '/' + d.version : '';
    if (of !== zonesOf) load(of);
    renderButton(); render();
  }
  function state(next) { s = next; show(); }
  // For the shared screen's TC card (js/share-screen.js): each doser in a line, and its tab of the page.
  const lines = () => !s ? [] : s.dosers.map(x => ({ key: x.key, name: nameOf(x), map: !!x.map, on: x.on, ok: follows(x), dose: x.map && x.dose !== undefined ? num(x.dose) + ' ' + x.unit : '',
    actual: x.actual === undefined ? '' : num(x.actual) + ' ' + x.unit, state: !x.on ? '' : !x.ours ? T().waiting : T().state[x.state] || '' }));
  const open = key => { message = ''; choose(key); lnOpen('ratemap', null, render); };
  return { state, draw, lines, open, pictured: () => !!image, colors: COLORS };
})();
