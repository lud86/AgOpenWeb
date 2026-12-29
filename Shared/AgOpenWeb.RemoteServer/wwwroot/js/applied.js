// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
//
// The map of what was applied (lud86 fork): the worked area in the colours of the rate the ISOBUS implement says it
// applies, a legend at the bottom of the map, and behind it the areas, quantities and mean rates of the job. The host
// records and saves it (AppliedMapService); a prescription map that is shown keeps its own colours. The texts are here, as in js/rate-map.js.

const Applied = (() => {
  const TEXT = {
    en: { title: 'Applied map', legend: 'Rate applied: touch for the totals', which: 'Shown on the map', totals: 'On this job', area: 'Area', quantity: 'Quantity', mean: 'Mean rate', none: 'Nothing applied yet with an ISOBUS implement on this job.',
      hidden: 'The map shows the prescription map: the colours of what was applied come back when it is removed.', export: 'Export (shapefile)', new: 'New application', newSure: 'Put this map away under its date and begin another? The worked area doesn’t change.',
      said: { exported: 'Written to {f}', noexport: 'Nothing to export, or the file couldn’t be written.', save: 'The map can’t be saved in the job’s folder.' }, viewonly: 'View only: another screen has control' },
    fr: { title: 'Carte d’application', legend: 'Dose appliquée : touche pour les totaux', which: 'Affiché sur la carte', totals: 'Sur ce travail', area: 'Surface', quantity: 'Quantité', mean: 'Dose moyenne', none: 'Rien d’appliqué avec un outil ISOBUS sur ce travail.',
      hidden: 'La carte montre la carte de modulation : les couleurs de ce qui a été appliqué reviennent quand on la retire.', export: 'Exporter (shapefile)', new: 'Nouvelle application', newSure: 'Ranger cette carte sous sa date et en commencer une autre ? La surface travaillée ne change pas.',
      said: { exported: 'Écrit dans {f}', noexport: 'Rien à exporter, ou écriture impossible.', save: 'La carte ne peut pas être enregistrée dans le dossier du travail.' }, viewonly: 'Lecture seule : un autre écran a la main' },
  };
  const french = () => String(I18n.language).startsWith('fr');
  const T = () => TEXT[french() ? 'fr' : 'en'];
  const num = (v, d) => v.toLocaleString(french() ? 'fr' : 'en', { minimumFractionDigits: d, maximumFractionDigits: d });
  const el = (tag, css, text) => { const d = document.createElement(tag); if (css) d.style.cssText = css; if (text !== undefined) d.textContent = text; return d; };
  const NOTHING = [0x70, 0x70, 0x70], CHUNK = 64;
  const rgb = RateMap.colors.map(c => [1, 3, 5].map(i => parseInt(c.slice(i, i + 2), 16)));
  let s = null, scaleOf = '', built = '';
  let strips = [], version = -1, fetching = false;       // { rate, other, c: corners } of the product shown
  let chunks = [], tail = null, tailOf = 0;              // meshes: full ones, and one of the rest

  const colorAt = step => step < 0 ? NOTHING : rgb[s.scale.count <= 1 ? 3 : Math.round(step * (rgb.length - 1) / (s.scale.count - 1))];
  const stepOf = rate => rate <= 0 ? -1 : Math.max(0, Math.min(s.scale.count - 1, Math.round((rate - s.scale.low) / s.scale.step)));

  // ---- The strips, fetched as they are made ----

  function forget() { for (const m of chunks) m.mesh.delete(); if (tail) tail.mesh.delete(); chunks = []; tail = null; tailOf = 0; }

  async function fetchMore() {
    if (fetching) return;
    fetching = true;
    try {
      while (s && (version !== s.version || strips.length < s.count)) {
        if (version !== s.version) { version = s.version; strips = []; forget(); if (!s.count) break; }
        const res = await fetch('/applied/' + version + '-' + strips.length);
        const b = res.ok ? await res.arrayBuffer() : new ArrayBuffer(0);
        if (b.byteLength < 8) break; // another version since: the next state says so
        const v = new DataView(b);
        if (v.getInt32(0, true) !== version || v.getInt32(4, true) !== strips.length) break;
        for (let o = 8; o + 8 <= b.byteLength;) {
          const n = v.getUint32(o + 4, true), len = (n & 0xFFFF) * 8;
          strips.push({ rate: v.getFloat32(o, true), other: n >= 0x10000, c: new Float32Array(b, o + 8, len) });
          o += 8 + len * 4;
        }
      }
    } catch (_) { /* the link: again with the next state */ } finally { fetching = false; }
  }

  // Two triangles for each section of each strip, about a place of its own so that f32 is enough.
  function mesh(from, to) {
    let quads = 0;
    for (let i = from; i < to; i++) quads += strips[i].c.length / 8;
    if (!quads) return null;
    const e = strips[from].c[0], n = strips[from].c[1], pos = new Float32Array(quads * 12), col = new Uint32Array(quads * 6);
    let p = 0, q = 0;
    for (let i = from; i < to; i++) {
      const { c, rate, other } = strips[i], k = other ? NOTHING : colorAt(stepOf(rate)), color = CK.ColorAsInt(k[0], k[1], k[2], 255);
      for (let j = 0; j < c.length; j += 8) for (const at of [0, 2, 4, 0, 4, 6]) { pos[p++] = c[j + at] - e; pos[p++] = c[j + at + 1] - n; col[q++] = color; }
    }
    return { e, n, mesh: CK.MakeVertices(CK.VertexMode.Triangles, pos, null, col, null, false) };
  }

  const shown = () => !!s && strips.length > 0 && s.scale.count > 0 && !RateMap.pictured();
  let paint = null;
  function draw(canvas) {
    if (!shown()) return;
    const of = JSON.stringify([s.scale, version]);
    if (of !== scaleOf) { scaleOf = of; forget(); }
    while ((chunks.length + 1) * CHUNK <= strips.length) { const m = mesh(chunks.length * CHUNK, (chunks.length + 1) * CHUNK); if (!m) break; chunks.push(m); }
    if (tailOf !== strips.length) { if (tail) tail.mesh.delete(); tail = mesh(chunks.length * CHUNK, strips.length); tailOf = strips.length; }
    if (!paint) paint = new CK.Paint();
    canvas.save();
    canvas.concat(perspM); // camera-relative, as drawImageWorldSk
    for (const m of tail ? [...chunks, tail] : chunks) {
      canvas.save(); canvas.translate(m.e - camE, m.n - camN);
      canvas.drawVertices(m.mesh, CK.BlendMode.Dst, paint);
      canvas.restore();
    }
    canvas.restore();
  }

  // ---- The legend ----

  const legend = el('div', 'position:fixed;left:calc(50% + var(--map-dx, 0px));transform:translateX(-50%);bottom:calc(96px + var(--sab, 0px));z-index:20;display:none;background:rgba(40,40,40,0.92);color:#fff;border-radius:8px;padding:5px 8px;cursor:pointer;font:700 13px system-ui,sans-serif;touch-action:none');
  legend.id = 'applied-legend'; legend.setAttribute('translate', 'no');
  document.body.appendChild(legend);
  legend.addEventListener('pointerdown', e => { e.preventDefault(); e.stopPropagation(); open(); });
  function renderLegend() {
    legend.style.display = shown() ? 'block' : 'none';
    if (!shown()) return;
    legend.title = T().legend;
    legend.innerHTML = '';
    if (s.products.length > 1) legend.appendChild(el('div', 'margin-bottom:3px;white-space:nowrap', '▲ ' + s.product));
    const row = el('div', 'display:flex;align-items:center;gap:3px'); legend.appendChild(row);
    row.appendChild(el('span', 'margin-right:6px;white-space:nowrap', s.unit));
    const digits = s.scale.step >= 1 ? 0 : s.scale.step >= 0.1 ? 1 : 2;
    for (let i = 0; i < s.scale.count; i++) {
      const cell = el('div', 'min-width:42px;text-align:center'); row.appendChild(cell);
      cell.append(el('div', 'height:16px;border-radius:3px;background:rgb(' + colorAt(i).join(',') + ')'), el('div', '', num(s.scale.low + i * s.scale.step, digits)));
    }
  }

  // ---- The page ----

  const panel = document.createElement('div');
  panel.id = 'appliedmap'; panel.className = 'ln-panel'; panel.setAttribute('translate', 'no'); panel.style.width = '430px';
  document.getElementById('appsettings').after(panel);
  panel.addEventListener('pointerdown', e => e.stopPropagation());
  LN_NAV_PANELS.push('appliedmap');
  let refused = '';
  function button(text, fn, active) {
    const b = el('button', 'min-height:48px;height:auto;flex:1;padding:4px 8px;min-width:0', text); b.className = 'lang-btn' + (active ? ' active' : '');
    b.addEventListener('click', e => { e.stopPropagation(); if (iHoldControl) { refused = ''; fn(); } else { refused = T().viewonly; built = ''; } render(); });
    return b;
  }
  const row = (...items) => { const r = el('div', 'display:flex;flex-wrap:wrap;gap:6px;margin-top:8px'); r.append(...items); panel.appendChild(r); };
  function label(t) { const l = el('div', 'margin-top:10px', t); l.className = 'cfg-label'; panel.appendChild(l); }
  const amount = t => t.ddi === 12 ? num(t.quantity / 1000, 0) + (french() ? ' milliers de grains' : ' thousand grains') : num(t.quantity, t.quantity < 100 ? 1 : 0) + (t.ddi === 2 ? ' L' : ' kg');

  function render() {
    renderLegend();
    if (!s || !panel.classList.contains('open')) return;
    const key = JSON.stringify([s.tool, s.product, s.products, s.totals, s.said, s.folder, refused, I18n.language, iHoldControl, RateMap.pictured()]);
    if (key === built) return;
    built = key;
    const t = T();
    panel.innerHTML = '';
    const head = el('div'), x = el('button', '', '✕'), title = el('span', '', t.title);
    head.className = 'ln-hdr'; x.className = 'ln-x'; title.className = 'ln-hdr-title';
    x.addEventListener('pointerdown', e => { e.stopPropagation(); lnCloseAll(); });
    head.append(title, x); panel.appendChild(head);
    if (s.tool) panel.appendChild(el('div', 'margin-top:4px;font-weight:700;color:var(--text)', s.tool));
    if (s.products.length > 1) { label(t.which); row(...s.products.map(p => button(p, () => transport.send('applied.show|' + p), p === s.product))); }
    if (!s.totals.length) panel.appendChild(el('div', 'margin-top:10px;color:var(--text-2)', t.none));
    else {
      label(t.totals);
      for (const x of s.totals) {
        const box = el('div', 'border:1px solid var(--border);border-radius:8px;padding:8px;margin-top:6px;color:var(--text)');
        if (x.product) box.appendChild(el('div', 'font-weight:700', x.product));
        for (const [a, b] of [[t.area, num(x.area, 2) + ' ha'], [t.quantity, amount(x)], [t.mean, num(x.mean, x.mean < 100 ? 1 : 0) + ' ' + x.unit]]) {
          const line = el('div', 'display:flex;justify-content:space-between;margin-top:3px'); line.append(el('span', 'color:var(--text-2)', a), el('span', 'font-weight:700', b)); box.appendChild(line);
        }
        panel.appendChild(box);
      }
      if (RateMap.pictured()) panel.appendChild(el('div', 'margin-top:8px;color:var(--text-2)', t.hidden));
      row(button(t.export, () => transport.send('applied.export')), button(t.new, () => showConfirm(t.new, t.newSure, () => transport.send('applied.new'))));
    }
    const said = refused || (t.said[s.said] || '').replace('{f}', s.folder);
    if (said) panel.appendChild(el('div', 'margin-top:8px;overflow-wrap:anywhere;color:' + (s.said === 'exported' && !refused ? '#39c46a' : '#ff7a6b'), said));
  }
  function open() { built = ''; refused = ''; if (panel.classList.contains('open')) lnCloseAll(); else lnOpen('appliedmap', null, render); }
  function state(next) { s = next; fetchMore().then(render); render(); }
  return { state, draw, open, any: () => !!s && s.totals.length > 0 };
})();
