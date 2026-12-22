'use strict';
const $ = id => document.getElementById(id);
const num = n => Math.round(n).toLocaleString();
const pct = n => (n * 100).toFixed(1) + '%';
const short = n => (n >= 1e6 ? (n / 1e6).toFixed(1) + 'M' : n >= 1e4 ? Math.round(n / 1e3) + 'K' : num(n));

// Build elements with textContent only, so values sent by clients can never run as HTML.
function el(tag, attrs = {}, ...children) {
  const svg = ['svg', 'path', 'line', 'text', 'circle', 'rect'].includes(tag);
  const e = svg ? document.createElementNS('http://www.w3.org/2000/svg', tag) : document.createElement(tag);
  for (const [k, v] of Object.entries(attrs)) e.setAttribute(k, v);
  e.append(...children);
  return e;
}
const when = (d, hours) => new Date(d).toLocaleString([], hours > 24
  ? { weekday: 'short', hour: '2-digit', minute: '2-digit' } : { hour: '2-digit', minute: '2-digit' });
const dateTime = d => new Date(d).toLocaleString([], { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });

function incidents(list) {
  $('incidents').replaceChildren(...(list.length ? list.map(i => {
    const done = i.status === 'resolved';
    const card = el('article', { class: 'inc' },
      el('span', { class: 'sev ' + (done ? 'done' : i.severity) }, done ? 'Resolved' : i.severity === 'high' ? 'High' : 'Medium'),
      el('div', {}, el('p', {}, i.summary),
        el('p', { class: 'meta' }, `${i.id}, ${i.app}, opened ${dateTime(i.openedAt)}` +
          (done ? `, resolved ${dateTime(i.resolvedAt)}` : i.status === 'acknowledged' ? ', acknowledged' : ', not yet acknowledged'))));
    if (done) card.append(el('p', { class: 'more' }, el('strong', {}, 'Root cause: '), i.rootCause),
      el('p', { class: 'more' }, el('strong', {}, 'Fix: '), i.fix));
    return card;
  }) : [el('p', { class: 'meta' }, 'No incidents. The rules run every minute.')]));
}

function kpis(s) {
  const c = s.current, p = s.previous;
  const was = f => p.requests ? `Previous period: ${f(p)}` : 'No earlier data';
  const drift = s.drift === null ? 'Needs data' : s.drift < 0.1 ? 'Stable' : s.drift <= 0.25 ? 'Watch' : 'Shifted';
  const items = [
    ['Requests', num(c.requests), was(k => num(k.requests))],
    ['Answers with valid citations', pct(c.groundedRate), was(k => pct(k.groundedRate))],
    ['Not covered by a source', pct(c.noAnswerRate), was(k => pct(k.noAnswerRate))],
    ['Model errors', pct(c.errorRate), was(k => pct(k.errorRate))],
    ['95th percentile latency', num(c.p95Ms) + ' ms', was(k => num(k.p95Ms) + ' ms')],
    ['Tokens', short(c.tokensIn + c.tokensOut), was(k => short(k.tokensIn + k.tokensOut))],
    ['Cost', '$' + c.costUsd.toFixed(2), was(k => '$' + k.costUsd.toFixed(2))],
    ['Retrieval drift', drift, s.drift === null ? 'Needs a baseline' : `PSI ${s.drift.toFixed(2)}, last 24 hours`],
  ];
  $('kpis').replaceChildren(...items.map(([label, value, note]) =>
    el('div', {}, el('dt', {}, label), el('dd', { class: 'big' }, value), el('dd', { class: 'note' }, note))));
}

function chart(title, series, get, format, hours, limit, zeroToOne) {
  const W = innerWidth < 600 ? 330 : 480, H = 190, L = 52, R = 10, T = 12, B = 26;
  const pts = series.map((s, i) => ({ i, at: s.at, v: s.kpis.requests ? get(s.kpis) : null }));
  const top = Math.max(...pts.map(p => p.v ?? 0), 1), unit = 10 ** Math.floor(Math.log10(top));
  const max = zeroToOne ? 1 : [1, 2, 4, 6, 8, 10].map(m => m * unit).find(m => m >= top);
  const x = i => L + i * (W - L - R) / (pts.length - 1), y = v => T + (1 - v / max) * (H - T - B);
  const svg = el('svg', { viewBox: `0 0 ${W} ${H}`, role: 'img', 'aria-label': `${title} over time. The table below has the values.` });
  for (const f of [0, 0.5, 1]) {
    const yy = y(max * f);
    svg.append(el('line', { class: 'g', x1: L, x2: W - R, y1: yy, y2: yy }), el('text', { x: L - 8, y: yy + 4, 'text-anchor': 'end' }, format(max * f)));
  }
  for (const i of [0, 12, 23]) svg.append(el('text', { x: x(i), y: H - 6, 'text-anchor': i === 0 ? 'start' : i === 23 ? 'end' : 'middle' }, when(pts[i].at, hours)));
  if (limit !== undefined && limit <= max) svg.append(el('line', { class: 'lim', x1: L, x2: W - R, y1: y(limit), y2: y(limit) }),
    el('text', { x: L + 4, y: y(limit) + (zeroToOne ? 16 : -6) }, 'Alert limit'));
  let d = '', pen = false;
  for (const p of pts) { if (p.v === null) { pen = false; continue; } d += `${pen ? 'L' : 'M'}${x(p.i)},${y(p.v)}`; pen = true; }
  svg.append(el('path', { class: 'l', d }));
  const cross = el('line', { class: 'x', y1: T, y2: H - B, visibility: 'hidden' }), dot = el('circle', { class: 'dot', r: 5, visibility: 'hidden' });
  svg.append(cross, dot);
  svg.addEventListener('pointermove', e => {
    const box = svg.getBoundingClientRect(), sx = (e.clientX - box.left) * W / box.width;
    const p = pts[Math.min(pts.length - 1, Math.max(0, Math.round((sx - L) / ((W - L - R) / (pts.length - 1)))))];
    cross.setAttribute('x1', x(p.i)); cross.setAttribute('x2', x(p.i)); cross.setAttribute('visibility', 'visible');
    dot.setAttribute('visibility', p.v === null ? 'hidden' : 'visible');
    if (p.v !== null) { dot.setAttribute('cx', x(p.i)); dot.setAttribute('cy', y(p.v)); }
    $('tip').textContent = `${when(p.at, hours)}: ${p.v === null ? 'no requests' : format(p.v)}`;
    $('tip').hidden = false;
    const w = $('tip').offsetWidth;
    $('tip').style.left = Math.min(e.clientX + 14, innerWidth - w - 8) + 'px'; $('tip').style.top = e.clientY - 38 + 'px';
  });
  svg.addEventListener('pointerleave', () => { $('tip').hidden = true; cross.setAttribute('visibility', 'hidden'); dot.setAttribute('visibility', 'hidden'); });
  return el('div', { class: 'chart' }, el('h3', {}, title), svg);
}

function trends(s) {
  $('charts').replaceChildren(
    chart('Answers with valid citations', s.series, k => k.groundedRate, v => Math.round(v * 100) + '%', s.hours, s.limits.minGroundedRate, true),
    chart('Questions not covered by a source', s.series, k => k.noAnswerRate, v => Math.round(v * 100) + '%', s.hours, undefined, true),
    chart('95th percentile latency (ms)', s.series, k => k.p95Ms, num, s.hours, s.limits.maxP95Ms),
    chart('Tokens', s.series, k => k.tokensIn + k.tokensOut, short, s.hours));
  const head = ['Time', 'Requests', 'Valid citations', 'Not covered', 'Errors', 'p95 latency (ms)', 'Tokens', 'Cost'];
  $('table').replaceChildren(el('table', {}, el('thead', {}, el('tr', {}, ...head.map(h => el('th', { scope: 'col' }, h)))),
    el('tbody', {}, ...s.series.map(({ at, kpis: k }) => el('tr', {}, ...[when(at, s.hours), num(k.requests), pct(k.groundedRate), pct(k.noAnswerRate),
      pct(k.errorRate), num(k.p95Ms), num(k.tokensIn + k.tokensOut), '$' + k.costUsd.toFixed(3)].map(v => el('td', {}, k.requests || v === when(at, s.hours) || v === '0' ? v : 'none')))))));
}

async function get(path) {
  const r = await fetch(path);
  if (!r.ok) throw new Error(`${path} returned ${r.status}`);
  return r.json();
}
async function refresh() {
  try {
    const apps = await get('api/apps'), chosen = $('app').value;
    $('app').replaceChildren(el('option', { value: '' }, 'All applications'), ...apps.map(a => el('option', { value: a }, a)));
    $('app').value = apps.includes(chosen) ? chosen : '';
    const app = $('app').value;
    const [s, list] = await Promise.all([get(`api/summary?hours=${$('hours').value}` + (app ? `&app=${encodeURIComponent(app)}` : '')), get('api/incidents')]);
    $('demo').hidden = !s.demo;
    incidents(app ? list.filter(i => i.app === app) : list); kpis(s); trends(s);
    $('error').hidden = true;
  } catch (e) {
    $('error').textContent = `Could not load the latest data (${e.message}). Trying again in 30 seconds.`; $('error').hidden = false;
  }
}
$('app').addEventListener('change', refresh); $('hours').addEventListener('change', refresh);
refresh(); setInterval(refresh, 30000);
