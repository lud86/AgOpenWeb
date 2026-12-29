// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// What this fork (lud86) adds to the VT cards of js/vt.js: the terminal's own acknowledge key (ACK) on an alarm, a long
// press for a touch screen that gives none, notices about an implement's screens, and the page of the joysticks (AUX-N).
// The terminal's part is in Native/isoshim and VirtualTerminalExtras. The texts are here, as in js/rate-map.js.

const VtMore = (() => {
  const TEXT = {
    en: { long: 'Long press', longTip: 'The next key touched is held for two seconds', keep: 'Remember this key for the long press?', keepSure: 'Then a finger left on it is enough, in every menu where it has the same picture. Answer no for a key that moves the machine (boom, folding).',
      at: 'The implement at address {a}', refused: '{w}: screens refused, {why}{o}. Switch the implement off and on; if it happens again, send the bug report.', object: ' (object {n})',
      why: { memory: 'not enough memory', missing: 'something is missing in them', unknown: 'they hold something this terminal doesn’t know', error: 'they hold an error' },
      stopped: '{w}: its screens stopped loading. If they don’t go on, switch the implement off and on.', lost: '{w} no longer answers: switched off, unplugged, or gone to another terminal.',
      joysticks: 'Joysticks (AUX-N)', functions: 'The implement’s functions', inputs: 'The joystick’s buttons', nounit: 'No AUX-N joystick on the bus.', nofunction: 'No implement has a function for a joystick.',
      pick: 'Touch a function of the implement.', move: 'Press the joystick’s button, or touch it in the list. Nothing moves on the implement while this page is open.', remove: 'Remove the assignment', sent: 'sent…', refusedBy: 'refused by the implement', longKeys: 'Keys remembered for the long press: {n}', forget: 'Forget them all',
      result: { '-1': 'This button isn’t of the kind this function needs.', '-2': 'Critical function: this joystick isn’t made for it.', '-3': 'This button or this function takes one assignment only, and has one already.', '-4': 'The implement takes only its own assignment for this function.', 0: 'The implement or the joystick is no longer there.' }, viewonly: 'View only: another screen has control' },
    fr: { long: 'Appui long', longTip: 'La prochaine touche reste appuyée deux secondes', keep: 'Retenir cette touche pour l’appui long ?', keepSure: 'Ensuite, un doigt laissé dessus suffira, dans tous les menus où elle a le même dessin. Réponds non pour une touche qui fait bouger la machine (rampe, repliage).',
      at: 'L’outil à l’adresse {a}', refused: '{w} : écran refusé, {why}{o}. Coupe et rallume l’outil ; si cela recommence, envoie le rapport de bug.', object: ' (objet {n})',
      why: { memory: 'pas assez de mémoire', missing: 'il lui manque un élément', unknown: 'il contient un élément que ce terminal ne connaît pas', error: 'il contient une erreur' },
      stopped: '{w} : le chargement de l’écran s’est arrêté. S’il ne reprend pas, coupe et rallume l’outil.', lost: '{w} ne répond plus : éteint, débranché, ou passé sur un autre terminal.',
      joysticks: 'Joysticks (AUX-N)', functions: 'Fonctions de l’outil', inputs: 'Commandes du joystick', nounit: 'Aucun joystick AUX-N sur le bus.', nofunction: 'Aucun outil n’annonce de fonction pour joystick.',
      pick: 'Touche une fonction de l’outil.', move: 'Appuie sur le bouton du joystick, ou touche-le dans la liste. Rien ne bouge sur l’outil tant que cette page est ouverte.', remove: 'Retirer l’affectation', sent: 'envoyé…', refusedBy: 'refusé par l’outil', longKeys: 'Touches retenues pour l’appui long : {n}', forget: 'Toutes les oublier',
      result: { '-1': 'Cette commande n’est pas du bon type pour cette fonction.', '-2': 'Fonction critique : ce joystick n’est pas prévu pour.', '-3': 'Cette commande ou cette fonction n’accepte qu’une affectation, et elle en a déjà une.', '-4': 'L’outil n’accepte que sa propre affectation pour cette fonction.', 0: 'L’outil ou le joystick n’est plus là.' }, viewonly: 'Lecture seule : un autre écran a la main' },
  };
  const T = () => TEXT[String(I18n.language).startsWith('fr') ? 'fr' : 'en'];
  const fill = (t, v) => t.replace(/\{(\w+)\}/g, (m, k) => v[k] ?? '');
  const el = (tag, css, text) => { const d = document.createElement(tag); if (css) d.style.cssText = css; if (text !== undefined) d.textContent = text; return d; };
  const ACK = 65535, HOLD = 2000;
  let longKeys = new Set();
  let imagesOf = () => null;

  // ---- One card ----

  function attach(card, index, images) {
    imagesOf = images;
    let screen = null, ackSlot = -1, longNext = false, refusal = '', noticeTimer = null;
    const place = card.querySelector('.vt-size').parentNode;
    const long = el('button', 'font-size:12px;font-weight:700;border-radius:4px;padding:2px 6px'); long.className = 'vt-long vt-hbtn'; long.setAttribute('translate', 'no');
    const showLong = () => { long.textContent = T().long; long.title = T().longTip; long.style.background = longNext ? '#d97a00' : 'rgba(var(--ov),0.10)'; long.style.color = longNext ? '#fff' : ''; };
    long.addEventListener('pointerdown', e => { e.preventDefault(); e.stopPropagation(); longNext = !longNext; showLong(); });
    place.prepend(long); showLong();
    if (!index) {
      const joy = el('button', '', '🕹'); joy.className = 'vt-joy vt-hbtn'; joy.title = 'Joysticks (AUX-N)';
      joy.addEventListener('pointerdown', e => { e.preventDefault(); e.stopPropagation(); openJoysticks(); });
      long.after(joy);
    }
    const note = el('div', 'display:none;background:#ffb347;color:#000;padding:8px 10px;font:600 13px system-ui,sans-serif;cursor:pointer;width:0;min-width:100%;box-sizing:border-box'); note.className = 'vt-notice'; note.setAttribute('translate', 'no');
    card.querySelector('.vt-body').before(note);
    const tell = (text, stays) => { clearTimeout(noticeTimer); note.textContent = text; note.style.display = text ? '' : 'none'; if (text && !stays) noticeTimer = setTimeout(() => tell(''), 20000); };
    note.addEventListener('pointerdown', e => { e.preventDefault(); tell(''); });

    // By implement and what is drawn on it: an implement has another key in each of its menus for the same thing, with the
    // same picture. Not the numbers of the pictures, which are only of today.
    function keyName(o) {
      const key = screen && screen.keys && screen.keys.keys.find(k => k && k.o === o);
      const drawn = key ? key.items.filter(i => i.t !== 'clip' && i.t !== 'unclip').map(i => i.t + ':' + (i.o ?? '') + ':' + i.x + ':' + i.y).join(',') : '';
      return (screen ? screen.ws : '') + ' ' + (drawn || o);
    }

    return {
      reset() { screen = null; refusal = ''; tell(''); },
      screen(m) { screen = m.ws && m.kind ? m : null; if (screen) refusal = ''; showLong(); },
      refusal: () => refusal,
      notice(m) {
        const t = T(), tool = ShareScreen.nameOf(m.ws), w = tool || fill(t.at, { a: m.address });
        const why = m.errors & 2 ? t.why.memory : m.pool & 2 ? t.why.missing : m.pool & 1 ? t.why.unknown : t.why.error;
        const text = m.what === 'rejected' ? fill(t.refused, { w, why, o: m.object === 65535 ? '' : fill(t.object, { n: m.object }) }) : m.what === 'stopped' || m.what === 'lost' ? fill(t[m.what], { w }) : '';
        if (m.what === 'rejected') refusal = text;
        if (m.what !== 'rejected' || screen) tell(text, m.what === 'rejected'); // else in the middle, for want of a screen
      },
      // The press's end: at once, or after the two seconds of a long press. state: r, a (slid off) or lost (the screen took
      // the finger away, as Windows does with one that stays).
      pressed(kind, o) {
        const asked = longNext && o !== ACK, name = kind === 's' && o !== ACK ? keyName(o) : '', from = performance.now();
        if (asked) {
          longNext = false; showLong();
          if (name && !longKeys.has(name)) setTimeout(() => showConfirm(T().keep, T().keepSure, () => transport.send('vt.longkey|+' + name)), HOLD + 600);
        }
        return (state, send) => {
          const now = performance.now() - from;
          const left = asked || (state === 'lost' && now > 300 && longKeys.has(name)) ? HOLD - now : 0;
          if (left > 0) setTimeout(() => send('r'), left); else send(asked ? 'r' : state === 'r' ? 'r' : 'a');
        };
      },
      ack: slot => slot === ackSlot ? { o: ACK } : null,
      // ACK on the last free place beside an alarm: an alarm need not have a key to acknowledge it.
      painted(shown, keys, first) {
        ackSlot = -1;
        if (shown.kind !== 'alarm') return;
        const own = shown.keys ? shown.keys.keys : [];
        for (let i = 11; i >= 0 && ackSlot < 0; i--) if (!own[first + i]) ackSlot = i;
        if (ackSlot < 0) return;
        const c = keys.children[ackSlot], g = c.getContext('2d');
        g.fillStyle = '#1f8f3f'; g.fillRect(0, 0, c.width, c.height);
        g.fillStyle = '#fff'; g.font = '700 ' + Math.round(c.width * 0.36) + 'px system-ui,sans-serif'; g.textAlign = 'center'; g.textBaseline = 'middle';
        g.fillText('ACK', c.width / 2, c.height / 2);
      },
    };
  }

  // ---- The joysticks ----

  let aux = null, chosen = null, said = '', moved = null, movedTimer = null, asking = null, built = '';
  const panel = document.createElement('div');
  panel.id = 'vtjoysticks'; panel.className = 'ln-panel'; panel.setAttribute('translate', 'no'); panel.style.width = '560px';
  document.getElementById('appsettings').after(panel);
  panel.addEventListener('pointerdown', e => e.stopPropagation());
  LN_NAV_PANELS.push('vtjoysticks');
  const isOpen = () => panel.classList.contains('open');
  const same = (a, b) => a && b && a.ws === b.ws && a.o === b.o;

  function openJoysticks() {
    chosen = null; said = ''; built = '';
    lnOpen('vtjoysticks', null, render);
    ask();
  }
  // The joysticks work nothing while the page is open; the host hears of it every 2 s and lets them go when it doesn't.
  function ask() {
    clearTimeout(asking);
    if (!isOpen()) { transport.send('vt.learn|0'); return; }
    if (iHoldControl) transport.send('vt.learn|1');
    asking = setTimeout(ask, 2000);
  }
  function assign(unit, input) {
    if (!chosen) return;
    if (!iHoldControl) { said = T().viewonly; render(); return; }
    transport.send('vt.assign|' + chosen.ws + ',' + chosen.o + ',' + unit + ',' + input);
    chosen = null; said = ''; render(); // one move, one assignment
  }

  function picture(what) {
    const c = document.createElement('canvas'); c.width = what.w || 80; c.height = what.h || 80;
    c.style.cssText = 'width:64px;height:auto;display:block';
    const g = c.getContext('2d'), img = imagesOf();
    g.fillStyle = what.bg || '#ffffff'; g.fillRect(0, 0, c.width, c.height);
    if (what.items && img) vtPaintItems(g, what.items, img);
    return c;
  }
  function cell(what, active, note, by) {
    const b = el('button', 'display:flex;align-items:center;gap:6px;padding:6px;min-height:78px;height:auto;width:auto'); b.className = 'lang-btn' + (active ? ' active' : '');
    b.appendChild(picture(what));
    if (by) b.append(el('span', 'font-size:20px', '←'), picture(by));
    if (note) b.appendChild(el('span', 'font-size:12px', note));
    return b;
  }

  function render() {
    if (!isOpen()) return;
    const t = T(), units = aux ? aux.units.filter(u => u.ready) : [], functions = aux ? aux.functions : [], done = aux ? aux.assigned : [];
    chosen = functions.find(f => same(f, chosen)) || null;
    const key = JSON.stringify([units, functions, done, chosen && [chosen.ws, chosen.o], said, moved, longKeys.size, I18n.language, iHoldControl]);
    if (key === built) return;
    built = key;
    panel.innerHTML = '';
    const head = el('div'), x = el('button', '', '✕'), title = el('span', '', t.joysticks);
    head.className = 'ln-hdr'; x.className = 'ln-x'; title.className = 'ln-hdr-title';
    x.addEventListener('pointerdown', e => { e.stopPropagation(); lnCloseAll(); ask(); });
    head.append(title, x); panel.appendChild(head);
    panel.appendChild(el('div', 'margin-top:6px;min-height:36px;font-weight:600;color:' + (said ? '#ff7a6b' : 'var(--text)'), said || (!units.length ? t.nounit : !functions.length ? t.nofunction : chosen ? t.move : t.pick)));
    const grid = el('div', 'display:grid;grid-template-columns:1fr 1fr;gap:10px;margin-top:8px'); panel.appendChild(grid);
    const list = text => { const d = el('div', 'min-width:0'), l = el('div', '', text), box = el('div', 'display:flex;flex-wrap:wrap;gap:6px;margin-top:4px;align-content:flex-start'); l.className = 'cfg-label'; d.append(l, box); grid.appendChild(d); return box; };
    const left = list(t.functions), right = list(t.inputs);
    for (const f of functions) {
      const a = done.find(d => same(d, f)), unit = a && units.find(u => u.name === a.unit), by = unit && unit.inputs.find(i => i.o === a.i);
      const b = cell(f, same(f, chosen), !a ? '' : a.state === 'refused' ? t.refusedBy : a.state === 'sent' ? t.sent : '', by);
      b.addEventListener('click', e => { e.stopPropagation(); chosen = same(f, chosen) ? null : f; said = ''; render(); });
      left.appendChild(b);
    }
    for (const u of units) for (const i of u.inputs) {
      const b = cell(i, moved === u.name + '/' + i.o, '');
      // Only what can work the chosen function: a button for a switch, a stick for a setting.
      b.disabled = !chosen || chosen.kind !== i.kind; b.style.opacity = chosen && b.disabled ? 0.4 : 1;
      b.addEventListener('click', e => { e.stopPropagation(); assign(u.name, i.o); });
      right.appendChild(b);
    }
    if (chosen && done.some(d => same(d, chosen))) {
      const b = el('button', 'margin-top:10px;min-height:48px;width:100%', t.remove); b.className = 'lang-btn';
      b.addEventListener('click', e => { e.stopPropagation(); assign('0', 0); }); panel.appendChild(b);
    }
    if (longKeys.size) {
      const r = el('div', 'display:flex;align-items:center;gap:10px;margin-top:14px;color:var(--text-2)'), b = el('button', 'min-height:44px;height:auto;padding:4px 10px', t.forget); b.className = 'lang-btn';
      b.addEventListener('click', e => { e.stopPropagation(); if (iHoldControl) transport.send('vt.longkey|-*'); });
      r.append(el('span', 'flex:1', fill(t.longKeys, { n: longKeys.size })), b); panel.appendChild(r);
    }
  }

  function message(m, terminal) {
    if (m.type === 'longKeys') { longKeys = new Set(m.list); render(); return; }
    if (terminal !== 0) return;
    if (m.type === 'aux') { aux = m; render(); }
    else if (m.type === 'auxResult') { said = m.result === 1 ? '' : T().result[m.result] || T().result[0]; render(); }
    else if (m.type === 'auxInput' && isOpen()) {
      moved = m.unit + '/' + m.i;
      clearTimeout(movedTimer); movedTimer = setTimeout(() => { moved = null; render(); }, 600);
      const unit = aux && aux.units.find(u => u.name === m.unit), input = unit && unit.inputs.find(i => i.o === m.i);
      if (chosen && input && input.kind === chosen.kind) assign(m.unit, m.i); else render();
    }
  }

  return { attach, message };
})();
