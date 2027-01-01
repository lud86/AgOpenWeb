// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// The tank that works through the tool's rows (lud86 fork): its button beside the map and its page, which the tool's
// Timing settings open too. The host's AssociatedToolService decides. Texts here, in English and French, as in
// js/rate-map.js.

const Tank = (() => {
  const TEXT = {
    en: {
      button: 'Tank', open: 'Associated tool (tank)…', title: 'Associated tool', rule: 'A tank that feeds the row units of the tool in use: one section over the whole width, opened with the first row and closed with the last one.',
      modes: ['None', 'ISOBUS tank', 'RateController'], on: 'Opens ahead (s)', off: 'Closes ahead (s)', send: 'Send the width again', viewonly: 'View only: another screen has control',
      asked: 'Asked: OPEN', closed: 'Asked: closed', gone: 'CLOSED: the planter is no longer connected', idle: 'CLOSED: no row open on the planter',
      old: 'Task controller absent, or its version is too old', none: 'No tank with one section connected', manual: 'Tank connected, not in automatic', working: 'Tank: open', stopped: 'Tank: closed', single: 'The tool in use has one section only: choose the planter’s tool first.',
      help: ['', 'The tank is the ISOBUS implement with a single section. The planter stays AgOpenWeb’s tool; the tank changes neither the rows nor the painted area.', 'RateController gets 1 section of {w} m in place of the rows: accept the change of width when it asks. Its switches no longer work AgOpenWeb’s rows.'],
    },
    fr: {
      button: 'Cuve', open: 'Outil associé (cuve)…', title: 'Outil associé', rule: 'Cuve qui alimente les éléments de l’outil utilisé : un tronçon sur toute la largeur, ouvert avec le premier rang, fermé avec le dernier.',
      modes: ['Aucun', 'Cuve ISOBUS', 'RateController'], on: 'Ouvre en avance (s)', off: 'Ferme en avance (s)', send: 'Renvoyer la largeur', viewonly: 'Lecture seule : un autre écran a la main',
      asked: 'Demande : OUVERT', closed: 'Demande : fermé', gone: 'FERMÉ : le semoir n’est plus connecté', idle: 'FERMÉ : aucun rang ouvert sur le semoir',
      old: 'Task Controller absent, ou version trop ancienne', none: 'Aucune cuve à un tronçon connectée', manual: 'Cuve connectée, pas en automatique', working: 'Cuve : ouverte', stopped: 'Cuve : fermée', single: 'L’outil utilisé n’a qu’un tronçon : choisis d’abord l’outil du semoir.',
      help: ['', 'La cuve est l’appareil ISOBUS qui n’a qu’un tronçon. Le semoir reste l’outil d’AgOpenWeb ; la cuve ne change ni les rangs, ni la surface peinte.', 'RateController reçoit 1 tronçon de {w} m à la place des rangs : accepte le changement de largeur quand il le demande. Ses interrupteurs ne commandent plus les rangs d’AgOpenWeb.'],
    },
  };
  const french = () => String(I18n.language).startsWith('fr');
  const T = () => TEXT[french() ? 'fr' : 'en'];
  const el = (tag, cls, text) => { const d = document.createElement(tag); if (cls) d.className = cls; if (text !== undefined) d.textContent = text; return d; };
  const GREEN = '#1f8f3f', ORANGE = '#b35c00';
  let s = null;

  // Green: open; orange: something to look at; none: closed.
  const color = () => s.mode === 1 && !s.connected ? ORANGE : s.on ? GREEN : s.why === 'PlanterGone' || s.why === 'PlanterOff' ? ORANGE : '';

  // ---- The page ----

  const panel = el('div', 'ln-panel'); panel.id = 'tank'; panel.setAttribute('translate', 'no'); panel.style.width = '430px';
  document.getElementById('appsettings').after(panel);
  panel.addEventListener('pointerdown', e => e.stopPropagation());
  LN_NAV_PANELS.push('tank'); PROFILE_PANELS.push('tank'); // closing it saves the tool
  const head = el('div', 'ln-hdr'), title = el('span', 'ln-hdr-title'), x = el('button', 'ln-x', '✕');
  x.addEventListener('pointerdown', e => { e.stopPropagation(); lnCloseAll(); });
  head.append(title, x);
  const rule = el('div', 'cfg-note'), modes = el('div'), times = el('div', 'cfg-grid'), now = el('div'), help = el('div', 'cfg-note');
  modes.style.cssText = 'display:flex;gap:6px;margin-top:8px'; times.style.marginTop = '10px';
  now.style.cssText = 'margin-top:12px;padding:10px;border-radius:8px;border:1px solid var(--border);text-align:center;white-space:pre-line;font:700 16px system-ui,sans-serif';
  function press(b, fn) { b.addEventListener('click', e => { e.stopPropagation(); if (iHoldControl) fn(); else showToast(T().viewonly); }); return b; }
  const mode = [0, 1, 2].map(i => {
    const b = press(el('button', 'lang-btn'), () => cfgSend('tool.associatedCommand', i)); b.id = 'tank-mode-' + i;
    b.style.cssText = 'min-height:52px;height:auto;flex:1;padding:4px 6px;min-width:0'; modes.append(b); return b;
  });
  const box = key => {
    const i = el('input', 'cfg-num'); i.type = 'number'; i.step = '0.1'; i.min = '0'; i.max = '10'; i.dataset.key = key; i.id = key.replace('.', '-');
    const l = el('label'); times.append(l, i); return l;
  };
  const labelOn = box('tool.associatedOn'), labelOff = box('tool.associatedOff');
  const send = press(el('button', 'lang-btn'), () => transport.send('tank.widths')); send.style.cssText = 'min-height:44px;height:auto;margin-top:10px;padding:4px 12px';
  panel.append(head, rule, modes, times, now, help, send);
  wireCfgControls(panel);

  function show(node, on) { node.style.display = on ? '' : 'none'; }
  function put(node, text) { if (node.textContent !== text) node.textContent = text; }
  function render() {
    if (!s || !config || !panel.classList.contains('open')) return;
    const t = T(), m = config.tool.associatedCommand;
    put(title, t.title); put(rule, t.rule); put(labelOn, t.on); put(labelOff, t.off); put(send, t.send);
    mode.forEach((b, i) => { put(b, t.modes[i]); b.classList.toggle('active', i === m); });
    for (const node of [times, now, help]) show(node, m);
    show(send, m === 2);
    populateCfgControls(panel);
    put(help, t.help[m].replace('{w}', s.width.toLocaleString(french() ? 'fr' : 'en', { minimumFractionDigits: 2 })));
    let text = s.on ? t.asked : s.why === 'PlanterGone' ? t.gone : s.why === 'PlanterOff' ? t.idle : t.closed;
    if (m === 1) text += '\n' + (!s.rows ? t.single : !s.answered ? t.old : !s.connected ? t.none : !s.auto ? t.manual : s.working ? t.working : t.stopped);
    put(now, text);
    const c = color(); now.style.background = c; now.style.color = c ? '#fff' : 'var(--text)';
  }
  const open = () => lnOpen('tank', null, render);

  // ---- Its buttons ----

  const btn = document.getElementById('rn-tank');
  btn.innerHTML = '<svg viewBox="0 0 24 24" width="26" height="26" aria-hidden="true"><path d="M5 8c0-2 3-3 7-3s7 1 7 3v7c0 2-3 3-7 3s-7-1-7-3z" fill="none" stroke="currentColor" stroke-width="1.8"/><path d="M6 12h12v3c0 1-2 2-6 2s-6-1-6-2z" fill="currentColor"/><path d="M8 18v3M12 18v3M16 18v3" stroke="currentColor" stroke-width="1.8"/></svg><span class="rn-sub" style="color:inherit"></span>';
  btn.addEventListener('pointerdown', e => { e.preventDefault(); e.stopPropagation(); if (panel.classList.contains('open')) lnCloseAll(); else open(); });
  const more = el('button', 'lang-btn'); more.id = 'tc-tank'; more.setAttribute('translate', 'no'); more.style.cssText = 'min-height:48px;height:auto;margin-top:10px;padding:4px 14px';
  more.addEventListener('click', e => { e.stopPropagation(); open(); });
  document.getElementById('tcs-timing').append(more);

  function state(next) {
    s = next || null;
    show(more, s); show(btn, s && s.mode);
    if (!s) return;
    put(more, T().open); more.classList.toggle('active', !!s.mode);
    btn.title = T().title; put(btn.lastChild, T().button);
    const c = color(); btn.style.background = c; btn.style.color = c ? '#fff' : '';
    render();
  }
  state(null);
  addEventListener('load', () => setInterval(() => { if (s) state(s); }, 500)); // the settings and the language, which come apart from its state
  return { state };
})();
