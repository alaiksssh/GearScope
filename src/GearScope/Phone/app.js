// GearScope on the phone, through HubStation (Core\Remote.cs serves this page on 127.0.0.1 only and
// answers HubStation alone). It only shows: the state is asked every two seconds while the page is in
// sight, and GearScope reads its sensors as for the dashboard while a phone asks (Engine.PhoneWatching).
// Every address is relative: HubStation serves the page under /t/gearscope/.

const EVERY = 2000;
let texts = {};
const t = (key, ...args) => (texts[key] || key).replace(/\{(\d)\}/g, (_, at) => args[Number(at)] ?? '');

function h(tag, props = {}, ...children) {
  const el = document.createElement(tag);
  for (const [key, value] of Object.entries(props)) {
    if (value === undefined || value === null || value === false) continue;
    if (key === 'class') el.className = value;
    else if (key === 'style') for (const [name, v] of Object.entries(value)) el.style.setProperty(name, v);
    else el.setAttribute(key, value === true ? '' : value);
  }
  // Strings become text: names of devices and songs never become HTML.
  el.append(...children.flat().filter((child) => child !== null && child !== undefined && child !== false && child !== ''));
  return el;
}

const svg = (tag, attrs) => {
  const el = document.createElementNS('http://www.w3.org/2000/svg', tag);
  for (const [key, value] of Object.entries(attrs)) el.setAttribute(key, value);
  return el;
};

/** The last minute as a line with its area, scaled to 100 (a share) or to its own top (a speed). */
function graph(values, colour, top = 100) {
  const list = values?.length ? values : [0];
  const max = Math.max(top, ...list) || 1;
  const step = 100 / Math.max(1, list.length - 1);
  const points = list.map((v, at) => `${(at * step).toFixed(2)},${(30 - (v / max) * 28).toFixed(2)}`);
  const box = svg('svg', { viewBox: '0 0 100 30', preserveAspectRatio: 'none', class: 'graph', 'aria-hidden': 'true' });
  box.append(
    svg('path', { d: `M0,30 L${points.join(' L')} L100,30 Z`, fill: colour, 'fill-opacity': '0.16' }),
    svg('polyline', { points: points.join(' '), fill: 'none', stroke: colour, 'stroke-width': '1.4', 'vector-effect': 'non-scaling-stroke' }),
  );
  return box;
}

const bar = (pct, colour) => h('div', { class: 'bar' }, h('i', { style: { width: `${Math.max(0, Math.min(100, pct))}%`, background: colour } }));
const chip = (label, value) => value && value !== '-' && h('span', { class: 'chip' }, h('small', {}, label), value);

function card(kind, title, ...body) {
  return h('section', { class: `card ${kind}` }, h('h2', {}, title), ...body);
}

function usage({ name, loadText, history }, colour, chips) {
  return [
    h('div', { class: 'big' }, h('b', { style: { color: colour } }, loadText || '—'), h('span', { class: 'name' }, name)),
    graph(history, colour),
    h('div', { class: 'chips' }, chips),
  ];
}

function render(state) {
  const cards = [];
  const { cpu, gpu, ram, net, media } = state;
  if (cpu.ready) {
    cards.push(card('cpu', t('Name.cpu'), ...usage(cpu, 'var(--cpu)', [
      chip(t('Ph.Temp'), cpu.temp), chip(t('Lbl.Clock'), cpu.clock), chip(t('Lbl.Power'), cpu.power)])));
  }
  if (gpu.ready && gpu.name) {
    cards.push(card('gpu', t('Name.gpu'), ...usage(gpu, 'var(--gpu)', [
      chip(t('Ph.Temp'), gpu.temp), chip(t('Lbl.HotSpot'), gpu.hotSpot), chip(t('Ph.Vram'), gpu.vram),
      chip(t('Lbl.Clock'), gpu.clock), chip(t('Lbl.Power'), gpu.power), chip(t('Lbl.Fan'), gpu.fan)])));
  }
  if (ram.ready) {
    cards.push(card('ram', t('Name.ram'),
      h('div', { class: 'big' }, h('b', { style: { color: 'var(--ram)' } }, ram.pctText), h('span', { class: 'name' }, `${ram.used} / ${ram.total}`)),
      bar(ram.pct, 'var(--ram)'),
      h('div', { class: 'chips' }, chip(t('Lbl.Available'), ram.available), ram.modules && h('span', { class: 'chip plain' }, ram.modules))));
  }
  if (net.ready) {
    cards.push(card('net', t('Name.net'),
      h('div', { class: 'speeds' },
        h('div', {}, h('small', {}, t('Lbl.Download')), h('b', { style: { color: 'var(--net)' } }, net.down || '—')),
        h('div', {}, h('small', {}, t('Lbl.Upload')), h('b', {}, net.up || '—'))),
      graph(net.historyDown, 'var(--net)', 1),
      h('div', { class: 'chips' }, chip(t('Ph.Ping'), net.ping), net.adapter && h('span', { class: 'chip plain' }, net.adapter))));
  }
  if (state.devices.length || state.devicesReady) {
    cards.push(card('devices', t('Name.devices'), state.devices.length
      ? h('div', { class: 'rows' }, state.devices.map((device) => h('div', { class: `row ${device.online ? '' : 'off'}` },
        h('div', { class: 'row-text' },
          h('b', {}, device.name),
          h('small', {}, [device.charging ? t('Ph.Charging') : device.status, device.time].filter(Boolean).join(' · ') || (device.online ? '' : t('Ph.Offline')))),
        h('div', { class: 'row-end' },
          h('b', {}, device.pctText || '—'),
          bar(device.pct, device.charging ? 'var(--charge)' : device.pct <= 15 ? 'var(--low)' : device.pct <= 30 ? 'var(--warn)' : 'var(--ok)')))))
      : h('p', { class: 'dim' }, t('Txt.NoDevices'))));
  }
  if (state.drives.length) {
    cards.push(card('drives', t('Ph.Drives'), h('div', { class: 'rows' }, state.drives.map((drive) => h('div', { class: 'row' },
      h('div', { class: 'row-text' }, h('b', {}, drive.title), h('small', {}, drive.free)),
      h('div', { class: 'row-end wide' }, bar(drive.pct, `var(--${drive.level === 'ok' ? 'disk' : drive.level})`)))))));
  }
  cards.push(card('media', t('Name.media'), media.has
    ? [
      h('div', { class: 'song' }, h('b', {}, media.title || '—'), h('small', {}, [media.artist, media.source].filter(Boolean).join(' · '))),
      bar(media.pct, 'var(--accent)'),
      h('div', { class: 'song-time' }, h('small', {}, media.playing ? t('Ph.Playing') : t('Ph.Paused')), h('small', {}, media.len ? `${media.pos} / ${media.len}` : '')),
    ]
    : h('p', { class: 'dim' }, t('Ph.Nothing'))));
  document.querySelector('#cards').replaceChildren(...cards);
  document.querySelector('#machine').textContent = [state.system.machine, state.system.uptime && t('Ph.Uptime', state.system.uptime)].filter(Boolean).join(' · ');
  const note = state.gaming ? t('Ph.Gaming') : !cpu.ready ? t('Ph.Reading') : !state.admin ? t('Ph.Admin') : '';
  showNote(note);
}

function showNote(text, bad = false) {
  const note = document.querySelector('#note');
  note.textContent = text;
  note.hidden = !text;
  note.classList.toggle('bad', bad);
}

let misses = 0;
let timer = null;
async function tick() {
  clearTimeout(timer);
  timer = null;
  try {
    const answer = await fetch('api/state', { cache: 'no-store' });
    if (!answer.ok) throw new Error(String(answer.status));
    render(await answer.json());
    misses = 0;
    document.querySelector('#live').hidden = false;
  } catch {
    misses += 1;
    if (misses >= 3) {
      showNote(t('Ph.Lost'), true);
      document.querySelector('#live').hidden = true;
    }
  }
  // Only while the page is in sight: a phone in a pocket asks nothing, and GearScope slows down again.
  if (!document.hidden) timer = setTimeout(tick, EVERY);
}

document.addEventListener('visibilitychange', () => {
  if (!document.hidden && !timer) tick();
});

async function start() {
  try {
    const hello = await (await fetch('api/hello', { cache: 'no-store' })).json();
    texts = hello.texts || {};
    document.documentElement.lang = hello.language || 'en';
    // The colours of the PC's theme, as CSS variables: SurfaceAlt gives --surface-alt.
    for (const [name, value] of Object.entries(hello.colors || {})) {
      document.documentElement.style.setProperty(`--${name.replace(/([a-z])([A-Z])/g, '$1-$2').toLowerCase()}`, value);
    }
    document.documentElement.style.colorScheme = hello.light ? 'light' : 'dark';
    document.querySelector('meta[name="theme-color"]').setAttribute('content', hello.colors?.Bg || '#161618');
  } catch {
    // The texts stay their keys and the colours the defaults of app.css; the state may still come.
  }
  tick();
}

start();
