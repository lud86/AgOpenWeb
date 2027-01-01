// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// The shared screen (lud86 fork): one button puts the map on one side and, beside it, the implement's terminal (VT) over
// the task controller's card (TC). The card pane (js/card-pane.js) does the layout; its handle still moves the edge.
// The TC card shows the implement, the tool made of it (the host's IsobusToolService), its sections and its dosers.
// Texts here, in English and French, as in js/rate-map.js.

const ShareScreen = (() => {
  const TEXT = {
    en: {
      button: 'Split screen: map, VT and TC', card: 'Task controller', off: 'AOG-TaskController is not heard. Start it on this tablet.', none: 'No ISOBUS implement connected.', reading: 'Reading the implement…',
      several: 'Several implements with sections are connected: pick the tool yourself.', missing: '{n} sections, but the implement’s description isn’t on this device. AOG-TaskController must run on the same tablet as AgOpenWeb.',
      tool: 'Tool', size: '{w} m, {n} sections', one: '{w} m, 1 section', mount: { rear: 'mounted', front: 'front', trailing: 'towed' }, active: 'In use', use: 'Use this tool', update: 'Update the tool',
      waiting: 'Close the field to switch to it, or press the button.', changed: 'The implement now describes itself differently from the saved tool.', sections: 'Its number of sections was changed by hand: the implement expects {n}.',
      updateSure: 'Replace the widths, the offset and the hitch of “{p}” with what the implement says? Its other settings stay.',
      lines: 'Opens {a} m behind the hitch, closes {b} m behind it', linesTimed: 'worked out from the spreader’s times', linesSaid: 'from its switching points', times: 'The implement says {a} s to open and {b} s to close. Used: {c} s and {d} s, in place of look ahead.', timesCurve: 'The implement says {a} s to open and {b} s to close. Used: {c} s for both: the longer one holds the distance between its opening and closing lines, which counts already.',
      pattern: 'Curved pattern: {a} m behind the hitch at the edges, {b} m in the middle', sides: 'Border: {l} m on the left, {r} m on the right. The distance between passes doesn’t change.', delays: 'The implement takes {a} s to open, {b} s to close (tool’s Timing setting: look ahead on {c}, off {d})', line: 'Works {a} m behind the hitch', moved: 'Moved {m} m further back by the tool’s Hitch setting', hitchHint: 'The implement gives its own distance: {a} to {b} m behind the hitch now. Leave 0 here; type only a correction (+ = further back).', check: 'Check in the tool’s settings:', notes: { width: 'the width (the implement doesn’t say it)', hitch: 'the hitch: mounted or towed', length: 'the distance behind the tractor', many: 'the sections (more than 64)' },
      run: { off: 'AOG-TaskController is not running.', starting: 'Starting AOG-TaskController…', silent: 'AOG-TaskController runs but isn’t heard. Check its network (192.168.5) and the Windows firewall.', noprogram: 'AOG-TaskController isn’t installed on this tablet.',
        nobridge: 'Connect the VT to the box first (⚙ above, AOW link): the task controller uses the same link.', nolink: 'Waiting for the VT’s link: the task controller uses the same one.', port: 'Port 9200 is taken by another program on this tablet.', full: 'All the box’s ISOBridge places are taken: close another program that uses it.', failed: 'AOG-TaskController stopped. It will be started again.', running: '' },
      link: 'Link to the bus', same: 'same as the VT', foreign: 'AOG-TaskController was started by another program, so it doesn’t use the VT’s link. Close it: AgOpenWeb will start its own.', autorun: 'Start with AgOpenWeb', yes: 'YES', no: 'NO', address: 'Box address', badaddress: 'Four numbers, such as 192.168.5.126',
      control: 'Section control', auto: 'AUTO', manual: 'MANUAL', dosers: 'Rates', nomap: 'no map', applied: 'applied', viewonly: 'View only: another screen has control',
      said: { created: 'New tool saved: {p}', made: 'New tool saved and in use: {p}', picked: 'Tool in use: {p}', updated: 'Tool updated: {p}', save: 'The tool couldn’t be saved or read.', working: 'Turn AutoSteer and the sections off first.' },
    },
    fr: {
      button: 'Écran partagé : carte, VT et TC', card: 'Task Controller', off: 'AOG-TaskController n’est pas entendu. Lance-le sur cette tablette.', none: 'Aucun outil ISOBUS connecté.', reading: 'Lecture de l’outil…',
      several: 'Plusieurs outils à tronçons sont connectés : choisis l’outil toi-même.', missing: '{n} tronçons, mais la description de l’outil n’est pas sur cet appareil. AOG-TaskController doit tourner sur la même tablette qu’AgOpenWeb.',
      tool: 'Outil', size: '{w} m, {n} tronçons', one: '{w} m, 1 tronçon', mount: { rear: 'porté', front: 'frontal', trailing: 'traîné' }, active: 'Utilisé', use: 'Utiliser cet outil', update: 'Mettre l’outil à jour',
      waiting: 'Ferme le champ pour passer sur cet outil, ou appuie sur le bouton.', changed: 'L’outil se décrit autrement que l’outil enregistré.', sections: 'Le nombre de tronçons a été changé à la main : l’outil en attend {n}.',
      updateSure: 'Remplacer les largeurs, le décalage et l’attelage de « {p} » par ce que dit l’outil ? Ses autres réglages restent.',
      lines: 'Ouvre à {a} m derrière l’attelage, ferme à {b} m', linesTimed: 'calculé d’après les délais de l’épandeur', linesSaid: 'd’après ses points d’activation et d’arrêt', times: 'L’outil annonce {a} s pour ouvrir et {b} s pour fermer. Utilisés : {c} s et {d} s, à la place du look ahead.', timesCurve: 'L’outil annonce {a} s pour ouvrir et {b} s pour fermer. Utilisé : {c} s pour les deux : le plus long contient la distance entre ses lignes d’ouverture et de fermeture, déjà comptée.',
      pattern: 'Nappe en courbe : {a} m derrière l’attelage aux bords, {b} m au centre', sides: 'Bordure : {l} m à gauche, {r} m à droite. L’écart entre passages ne change pas.', delays: 'L’outil met {a} s à ouvrir et {b} s à fermer (réglage Timing de l’outil : look ahead on {c}, off {d})', line: 'Travaille à {a} m derrière l’attelage', moved: 'Reculée de {m} m par le réglage Attelage de l’outil', hitchHint: 'L’outil donne lui-même sa distance : {a} à {b} m derrière l’attelage en ce moment. Laisse 0 ici ; ne mets qu’une correction (+ = plus loin).', check: 'À vérifier dans les réglages de l’outil :', notes: { width: 'la largeur (l’outil ne la donne pas)', hitch: 'l’attelage : porté ou traîné', length: 'la distance derrière le tracteur', many: 'les tronçons (plus de 64)' },
      run: { off: 'AOG-TaskController n’est pas lancé.', starting: 'Démarrage d’AOG-TaskController…', silent: 'AOG-TaskController tourne mais n’est pas entendu. Vérifie son réseau (192.168.5) et le pare-feu Windows.', noprogram: 'AOG-TaskController n’est pas installé sur cette tablette.',
        nobridge: 'Connecte d’abord le VT au boîtier (⚙ au-dessus, AOW link) : le Task Controller passe par la même liaison.', nolink: 'En attente de la liaison du VT : le Task Controller passe par la même.', port: 'Le port 9200 est pris par un autre programme sur cette tablette.', full: 'Toutes les places ISOBridge du boîtier sont prises : ferme un autre programme qui l’utilise.', failed: 'AOG-TaskController s’est arrêté. Il va être relancé.', running: '' },
      link: 'Liaison au bus', same: 'la même que le VT', foreign: 'AOG-TaskController a été lancé par un autre programme, donc il n’utilise pas la liaison du VT. Ferme-le : AgOpenWeb lancera le sien.', autorun: 'Démarrer avec AgOpenWeb', yes: 'OUI', no: 'NON', address: 'Adresse du boîtier', badaddress: 'Quatre nombres, par exemple 192.168.5.126',
      control: 'Coupure de tronçons', auto: 'AUTO', manual: 'MANUEL', dosers: 'Doses', nomap: 'pas de carte', applied: 'appliquée', viewonly: 'Lecture seule : un autre écran a la main',
      said: { created: 'Nouvel outil enregistré : {p}', made: 'Nouvel outil enregistré et utilisé : {p}', picked: 'Outil utilisé : {p}', updated: 'Outil mis à jour : {p}', save: 'L’outil n’a pas pu être enregistré ou lu.', working: 'Coupe d’abord l’autoguidage et les tronçons.' },
    },
  };
  const french = () => String(I18n.language).startsWith('fr');
  const T = () => TEXT[french() ? 'fr' : 'en'];
  const fill = (t, v) => t.replace(/\{(\w+)\}/g, (m, k) => v[k] ?? '');
  const el = (tag, css, text) => { const d = document.createElement(tag); if (css) d.style.cssText = css; if (text !== undefined) d.textContent = text; return d; };
  let s = null, seen = null, built = '';

  // ---- The TC card ----

  const card = el('div'); card.id = 'tc-card'; card.className = 'chart-card'; card.setAttribute('translate', 'no');
  card.style.cssText = 'display:none;top:calc(90px + var(--sat));left:calc(120px + var(--sal))';
  card.innerHTML = '<div class="chart-hdr"><span class="tc-title" style="display:flex;align-items:center;gap:8px"><span class="vt-dot"></span><span></span></span><span><button class="chart-x">✕</button></span></div><div class="tc-body" style="padding:8px;overflow-y:auto;max-height:420px;box-sizing:border-box;color:var(--text);font:500 13px system-ui,sans-serif"></div>';
  const tpl = document.getElementById('vt-card-tpl'); tpl.parentNode.insertBefore(card, tpl);
  wireCardDrag(card);
  const dot = card.querySelector('.vt-dot'), title = card.querySelector('.tc-title').lastChild, body = card.querySelector('.tc-body');
  const shown = () => card.style.display !== 'none';
  const pc = CardPane.track(card, {
    name: () => 'TC', isOpen: shown,
    fit(w, h) {
      card.style.width = w == null ? '' : Math.floor(w) + 'px';
      body.style.height = w == null ? '' : Math.max(60, Math.floor(h) - (card.querySelector('.chart-hdr').offsetHeight || 30) - 4) + 'px';
      body.style.maxHeight = w == null ? '420px' : 'none';
    },
  });
  function show(on) { card.style.display = on ? '' : 'none'; CardPane.shown(pc, on); if (on) { built = ''; render(); } renderButton(); }
  card.querySelector('.chart-x').addEventListener('click', e => { e.stopPropagation(); show(false); if (!terminal()) leave(); });

  function button(text, fn, color) {
    const b = el('button', 'min-height:44px;height:auto;flex:1;padding:4px 10px' + (color ? ';color:#fff;background:' + color : ''), text); b.className = 'lang-btn';
    b.addEventListener('click', e => { e.stopPropagation(); if (iHoldControl) fn(); else showToast(T().viewonly); });
    return b;
  }
  const box = () => { const d = el('div', 'border:1px solid var(--border);border-radius:8px;padding:8px;margin-bottom:8px'); body.appendChild(d); return d; };

  // Rebuilt only when something in it differs, so a press is never lost.
  // In the tool's Hitch settings: the distance there is only a correction when the implement says its own.
  const hint = el('div', 'grid-column:1/-1;font-weight:700;width:0;min-width:100%;white-space:normal'); hint.className = 'sa-hint'; hint.id = 'tc-isohitch'; hint.hidden = true;
  document.getElementById('tc-hitchsum').after(hint);
  // In the tool's Timing settings: the implement's own times take the place of the look ahead.
  function timesText() {
    const d = s && s.link === 'found' && s.active && s.delays, num = v => v.toLocaleString(french() ? 'fr' : 'en');
    return d && d.useOn !== undefined ? fill(s.lines ? T().timesCurve : T().times, { a: num(d.on), b: num(d.off), c: num(d.useOn), d: num(d.useOff) }) : '';
  }
  function timingHint() {
    const note = document.getElementById('tc-isotimes'), text = timesText();
    if (note.textContent !== text) note.textContent = text;
    note.hidden = !text;
    document.getElementById('tc-isocorr').style.display = !text || s.lines ? 'none' : ''; // a grid: hidden alone doesn't hide it
  }
  function hitchHint() {
    timingHint();
    const p = s && s.link === 'found' && s.active && s.pattern, num = v => v.toLocaleString(french() ? 'fr' : 'en');
    const text = p ? fill(T().hitchHint, { a: num(p.near), b: num(p.far) }) : '';
    if (hint.textContent !== text) hint.textContent = text;
    hint.hidden = !text;
  }

  // The implement's name by its ISOBUS NAME (js/vt-more.js); '' for another.
  const nameOf = ws => s && s.ws === ws ? s.name || s.profile : '';

  function render() {
    hitchHint();
    if (!shown() || (document.activeElement && document.activeElement.id === 'tc-address')) return; // being typed in
    const t = T(), iso = statusBar && statusBar.isobus, dosers = RateMap.lines(), cells = iso ? iso.reported : [];
    const { event, said, tank, ...rest } = s || {};
    const key = JSON.stringify([rest, iso && iso.sectionControl, cells, dosers, I18n.language, iHoldControl]);
    if (key === built) return;
    built = key;
    const link = s ? s.link : 'off', scroll = body.scrollTop;
    title.textContent = t.card;
    dot.className = 'vt-dot ' + (link === 'off' ? 'bad' : link === 'found' && s.active ? 'ok' : 'wait');
    body.innerHTML = '';
    const a = box();
    const run = s && s.run;
    if (link === 'off' && run) a.append(el('div', '', fill(t.run[run.state] || t.off, { a: run.address })));
    else if (link !== 'found') {
      a.append(el('div', '', fill(t[link], { n: cells.length })));
      if (link === 'none' && run && run.shared && !run.ours) a.append(el('div', 'color:#ffb347;margin-top:4px', t.foreign));
    }
    else {
      const num = v => v.toLocaleString(french() ? 'fr' : 'en');
      a.append(el('div', 'font-weight:700;font-size:16px', s.name || s.profile), el('div', 'color:var(--text-2);margin-top:2px', fill(s.sections === 1 ? t.one : t.size, { w: num(s.width), n: s.sections }) + ', ' + t.mount[s.mount]));
      if (s.booms.length > 1) a.append(el('div', 'color:var(--text-2);margin-top:2px', s.booms.map(b => b.name + ' : ' + b.sections).join(' · ')));
      if (s.pattern) a.append(el('div', 'color:var(--text-2);margin-top:2px', fill(s.pattern.far - s.pattern.near > 0.05 ? t.pattern : t.line, { a: num(s.pattern.near), b: num(s.pattern.far) })));
      if (s.sides) a.append(el('div', 'color:#39c46a;font-weight:700;margin-top:2px', fill(t.sides, { l: num(s.sides.left), r: num(s.sides.right) })));
      if (s.lines) a.append(el('div', 'color:var(--text-2);margin-top:2px', fill(t.lines, { a: num(s.lines.on), b: num(s.lines.off) }) + ' (' + (s.linesTimed ? t.linesTimed : t.linesSaid) + ')'));
      if (s.delays && s.delays.useOn !== undefined) a.append(el('div', 'margin-top:2px;color:var(--text-2)', timesText()));
      else if (s.delays) a.append(el('div', 'margin-top:2px;color:' + (s.active && (s.delays.on !== s.delays.setOn || s.delays.off !== s.delays.setOff) ? '#ffb347' : 'var(--text-2)'), fill(t.delays, { a: num(s.delays.on), b: num(s.delays.off), c: num(s.delays.setOn), d: num(s.delays.setOff) })));
      const p = el('div', 'margin-top:6px', t.tool + ' : ' + (s.profile || '–')); a.append(p);
      if (s.active) p.append(el('span', 'color:#39c46a;font-weight:700;margin-left:8px', '✓ ' + t.active));
      const warn = x => a.append(el('div', 'color:#ffb347;margin-top:4px', x));
      if (s.active && s.pattern && s.pattern.moved) warn(fill(t.moved, { m: num(s.pattern.moved) }));
      if (s.waiting && !s.active) warn(t.waiting);
      if (s.changed) warn(t.changed); else if (s.active && !s.sameSections) warn(fill(t.sections, { n: s.sections }));
      if (s.notes.length) warn(t.check + ' ' + s.notes.map(n => t.notes[n] || n).join(', ') + '.');
      const row = el('div', 'display:flex;gap:6px;margin-top:8px');
      if (!s.active) row.append(button(t.use, () => transport.send('isotool.use'), '#1f8f3f'));
      if (s.changed || (s.active && !s.sameSections)) row.append(button(t.update, () => showConfirm(t.update, fill(t.updateSure, { p: s.profile }), () => transport.send('isotool.update'))));
      if (row.children.length) a.append(row);
    }
    if (cells.length) {
      const c = box(), head = el('div', 'display:flex;align-items:center;gap:8px');
      const on = iso.sectionControl, b = button(on ? t.auto : t.manual, () => transport.send('isobus.sectionControl'), on ? '#1f8f3f' : ''); b.style.flex = '0 0 110px';
      head.append(el('div', 'flex:1;font-weight:600', t.control), b);
      const line = el('div', 'display:flex;gap:2px;margin-top:8px');
      for (const x of cells) line.append(el('i', 'flex:1;height:14px;border-radius:3px;background:' + (x ? '#2ecc71' : '#6b7280')));
      c.append(head, line);
    }
    if (dosers.length) {
      const c = box(); c.append(el('div', 'font-weight:600', t.dosers));
      for (const d of dosers) {
        const b = el('button', 'display:flex;width:100%;min-height:48px;height:auto;margin-top:6px;padding:4px 10px;align-items:center;gap:8px;text-align:left' + (d.on ? ';border:2px solid ' + (d.ok ? '#39c46a' : '#ffb347') : '')); b.className = 'lang-btn';
        const right = el('div', 'text-align:right'); right.append(el('div', 'font-weight:700;font-size:15px', d.map ? d.dose || '–' : t.nomap));
        if (d.on) right.append(el('div', 'font-weight:500;font-size:12px', d.ok ? (d.actual ? t.applied + ' : ' + d.actual : '') : d.state));
        b.append(el('div', 'flex:1', d.name), right);
        b.addEventListener('click', e => { e.stopPropagation(); RateMap.open(d.key); });
        c.append(b);
      }
    }
    // Starting the task controller: at the bottom, as it is set once.
    if (run) {
      const c = box(), line = el('div', 'display:flex;align-items:center;gap:8px'), b = button(run.auto ? t.yes : t.no, () => transport.send('tcrun.auto|' + (run.auto ? 0 : 1)), run.auto ? '#1f8f3f' : '');
      b.style.flex = '0 0 90px'; line.append(el('div', 'flex:1', t.autorun), b); c.append(line);
      if (run.shared) { const l = el('div', 'display:flex;gap:8px;margin-top:8px'); l.append(el('div', 'flex:1', t.link), el('div', 'font-weight:600', t.same)); c.append(l); }
      else if (run.bridge) {
        const i = el('input', 'width:150px;height:44px;text-align:center'); i.className = 'cfg-num'; i.id = 'tc-address'; i.type = 'text'; i.inputMode = 'decimal'; i.value = run.address; i.readOnly = !iHoldControl;
        i.addEventListener('change', () => {
          const v = i.value.trim().replace(/,/g, '.');
          if (/^(\d{1,3})(\.\d{1,3}){3}$/.test(v) && v.split('.').every(x => +x < 256)) transport.send('tcrun.address|' + v.split('.').map(Number).join('.')); else { showToast(t.badaddress); i.value = run.address; }
        });
        i.addEventListener('keydown', e => { if (e.key === 'Enter') i.blur(); });
        const l2 = el('div', 'display:flex;align-items:center;gap:8px;margin-top:6px'); l2.append(el('div', 'flex:1', t.address), i); c.append(l2);
      }
    }
    body.scrollTop = scroll;
  }

  // ---- The button ----

  const KEY = 'share.screen', nav = document.getElementById('ln-share');
  nav.innerHTML = '<svg class="ln-ic" viewBox="0 0 48 48" style="fill:none;stroke:currentColor"><rect x="4" y="8" width="40" height="32" rx="3" stroke-width="2.5"/><path d="M26 8v32M26 24h18" stroke-width="2.5"/><path d="M15 15l6 16-6-4-6 4z" fill="currentColor" stroke="none"/><g fill="currentColor" stroke="none" font-size="10" font-weight="700" font-family="system-ui,sans-serif" text-anchor="middle"><text x="35" y="20">VT</text><text x="35" y="36">TC</text></g></svg>';
  let kept = {}; // on: open at the next start too; float: the cards floated before, so they do again after
  try { kept = JSON.parse(localStorage.getItem(KEY) || '{}'); } catch (_) {}
  const keep = v => { kept = v; try { localStorage.setItem(KEY, JSON.stringify(v)); } catch (_) {} };
  const terminal = () => { const f = Vt.first(); return f && f.open() ? f : null; };
  const isOn = () => shown() && CardPane.layout !== 'float' && CardPane.position !== 'closed';
  function renderButton() { nav.title = T().button; nav.classList.toggle('active', isOn()); }
  function enter() {
    lnCloseAll();
    if (CardPane.layout === 'float') { keep({ on: true, float: true }); CardPane.setLayout('right'); } else keep({ on: true, float: kept.float });
    show(false);
    if (Vt.first()) { Vt.first().setOpen(false); Vt.first().setOpen(true); } // the terminal on top
    show(true);
    CardPane.open();
    renderButton();
  }
  function leave() {
    const float = kept.float; keep({});
    if (shown()) show(false);
    if (terminal()) terminal().setOpen(false);
    if (float) CardPane.setLayout('float');
    renderButton();
  }
  nav.addEventListener('pointerdown', e => { e.preventDefault(); e.stopPropagation(); if (isOn()) leave(); else enter(); });

  // The host's state. What it did for the implement is said once, not again to a page that connects later.
  function tool(next) {
    s = next;
    if (seen !== null && s.event !== seen && s.said) showToast(fill(T().said[s.said] || s.said, { p: s.profile || '' }));
    seen = s.event;
    render();
  }
  // Left open at the last start: open again, once the terminal is known (or won't be).
  addEventListener('load', () => {
    let tries = 0;
    const again = kept.on && setInterval(() => { if (Vt.count || ++tries > 10) { clearInterval(again); if (!isOn()) enter(); } }, 500);
    setInterval(() => { render(); renderButton(); }, 500);
  });
  // For the map: how far ahead of the tool each section works, for a pattern that isn't a straight line.
  return { nameOf, tool, ahead: () => (s && s.link === 'found' && s.active && s.ahead) || null };
})();
