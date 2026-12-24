'use strict';
const $ = id => document.getElementById(id);
const host = window.chrome && window.chrome.webview;
const send = o => host && host.postMessage(JSON.stringify(o));

// Touch moves the mouse cursor (to the bottom edge of the main screen, with the mouse fence on). The app puts it
// back where the mouse left it once the last finger is lifted (TouchCursor.cs); this tells it when that is.
const touchIds = new Set();
addEventListener('pointerdown', e => {
  if (e.pointerType !== 'touch') return;
  touchIds.add(e.pointerId); send({ cmd: 'touch', down: true });
}, { capture: true, passive: true });
const touchUp = e => {
  if (e.pointerType !== 'touch' || !touchIds.delete(e.pointerId)) return;
  if (!touchIds.size) send({ cmd: 'touch', down: false });
};
addEventListener('pointerup', touchUp, { capture: true, passive: true });
addEventListener('pointercancel', touchUp, { capture: true, passive: true });

// Touch the DOM only when something changed: every write costs layout and paint time.
const el = x => typeof x === 'string' ? $(x) : x;
function setText(e, v) { e = el(e); v = String(v ?? ''); if (e.textContent !== v) e.textContent = v; }
function setScale(e, frac, axis) { e = el(e); const t = 'scale' + axis + '(' + Math.max(0, Math.min(1, frac || 0)).toFixed(3) + ')'; if (e.style.transform !== t) e.style.transform = t; }
function setClass(e, cls, on) { e = el(e); if (e.classList.contains(cls) !== !!on) e.classList.toggle(cls, !!on); }
function setHidden(e, hide) { e = el(e); if (e.hidden !== !!hide) e.hidden = !!hide; }
function setSrc(e, src) { e = el(e); if (!src) { setHidden(e, true); return; } setHidden(e, false); if (e.dataset.src !== src) { e.src = src; e.dataset.src = src; } }
const hm = sec => { sec = Math.max(0, Math.round(sec || 0)); const h = Math.floor(sec / 3600), m = Math.floor(sec % 3600 / 60); return h ? h + 'h ' + String(m).padStart(2, '0') + 'm' : m + 'm'; };

let last = null, cfg = { profiles: {}, eliteBinds: {}, launchers: [], playlists: [] };
const thumbs = {};
let recent = [];
let volTouchedAt = 0;

// ---------- clock ----------
function tickClock() {
  const d = new Date();
  setText('time', d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }));
  setText('date', d.toLocaleDateString([], { weekday: 'long', day: 'numeric', month: 'long' }));
  setText('idleTime', d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }));
  setText('idleDate', d.toLocaleDateString([], { weekday: 'long', day: 'numeric', month: 'long' }));
}
tickClock(); setInterval(tickClock, 5000);

// ---------- input ----------
document.addEventListener('click', e => {
  const k = e.target.closest('[data-keys]');
  if (k && !k.disabled) {
    if (k.dataset.elite) send({ cmd: 'elite', action: k.dataset.elite });
    else if (k.dataset.overlay) send({ cmd: 'overlay', keys: k.dataset.keys });
    else send({ cmd: 'keys', profile: k.dataset.profile, keys: k.dataset.keys });
    k.classList.add('flash'); setTimeout(() => k.classList.remove('flash'), 220);
    const label = k.querySelector('.kl').textContent, target = last && (cfg.profiles[last.profile] || {}).name;
    if (last && !last.keysLive) toast(last.keysWhy || 'Not sent', true);
    else toast(label + '  →  ' + (target || 'app') + '   (' + keyLabel(k.dataset.keys) + ')');
    return;
  }
  const open = e.target.closest('[data-open]');
  if (open) { manualView = open.dataset.open; manualFor = viewKey(last); if (last) render(last); return; }
  const b = e.target.closest('[data-cmd]');
  if (!b) return;
  const o = { cmd: b.dataset.cmd };
  if (b.dataset.action) o.action = b.dataset.action;
  if (b.dataset.index) o.index = +b.dataset.index;
  send(o);
  if (o.cmd === 'gamingMode') toast(last && last.gamingMode ? 'Gaming mode off: bringing the 4K screen and audio back…' : 'Gaming mode on: 4K screen off, 5.1 audio…');
});

// ---- toast ----
let toastTimer = null;
function toast(text, warn) {
  const t = $('toast'); t.textContent = text; setClass(t, 'warn', !!warn); t.classList.add('show');
  clearTimeout(toastTimer); toastTimer = setTimeout(() => t.classList.remove('show'), warn ? 2200 : 1300);
}

// ---- music screen: opened by tapping what's playing, closed by its button or when the app in front changes ----
let manualView = null, manualFor = null;
const viewKey = s => s && s.app ? s.app.pid + '|' + (s.profile || '') : '';
$('muBack').addEventListener('click', () => { manualView = null; if (last) render(last); });
$('muOut').addEventListener('click', () => $('outBtn').click());

// tap or drag on the progress bar to jump in the track
const seekBar = $('muSeek');
let seeking = false;
function seekFrac(e) { const r = seekBar.getBoundingClientRect(); return Math.max(0, Math.min(1, (e.clientX - r.left) / r.width)); }
seekBar.addEventListener('pointerdown', e => { seeking = true; seekBar.setPointerCapture(e.pointerId); showSeek(seekFrac(e)); });
seekBar.addEventListener('pointermove', e => { if (seeking) showSeek(seekFrac(e)); });
seekBar.addEventListener('pointerup', e => {
  if (!seeking) return; seeking = false;
  const m = last && last.media; if (!m || !m.canSeek) return;
  const sec = seekFrac(e) * m.duration; send({ cmd: 'media', action: 'seek', value: sec }); seekHold = { sec, until: Date.now() + 2500 };
});
let seekHold = null;
function showSeek(frac, glide) {
  const t = glide ? 'transform 1s linear' : 'none';
  for (const id of ['muProg', 'muKnob']) if ($(id).style.transition !== t) $(id).style.transition = t;
  setScale('muProg', frac, 'X');
  const k = 'translateX(' + (-(1 - Math.max(0, Math.min(1, frac))) * 100).toFixed(3) + '%)';
  if ($('muKnob').style.transform !== k) $('muKnob').style.transform = k;
}
let lastFrac = { mu: 0, home: 0 };
const glides = (key, frac, playing) => { const g = playing && frac >= lastFrac[key] && frac - lastFrac[key] < .05; lastFrac[key] = frac; return g; };

// tapping the idle screen wakes the panel at once
let wokeAt = 0;
$('idle').addEventListener('click', () => { wokeAt = Date.now(); $('idle').classList.remove('show'); });

// ---- ambient background: cross-fade between two blurred layers ----
let ambUrl = null, ambFront = 'ambA';
function setAmbient(url, soft) {
  if (url === ambUrl) { setClass(ambFront, 'soft', soft); return; }
  ambUrl = url;
  const back = ambFront === 'ambA' ? 'ambB' : 'ambA';
  if (url) { $(back).style.backgroundImage = 'url("' + url + '")'; setClass(back, 'soft', soft); $(back).classList.add('show'); }
  $(ambFront).classList.remove('show');
  ambFront = back;
}

// ---- the cover's main color tints the music controls ----
let tintFor = null;
function tintFrom(dataUrl) {
  if (!dataUrl || dataUrl === tintFor) return;
  tintFor = dataUrl;
  const img = new Image();
  img.onload = () => {
    try {
      const c = document.createElement('canvas'); c.width = c.height = 24;
      const g = c.getContext('2d'); g.drawImage(img, 0, 0, 24, 24);
      const d = g.getImageData(0, 0, 24, 24).data;
      let r = 0, gr = 0, b = 0, n = 0;
      for (let i = 0; i < d.length; i += 4) {
        const mx = Math.max(d[i], d[i + 1], d[i + 2]), mn = Math.min(d[i], d[i + 1], d[i + 2]);
        const w = (mx - mn) / 255 + .05;                       // favour colourful pixels over grey ones
        r += d[i] * w; gr += d[i + 1] * w; b += d[i + 2] * w; n += w;
      }
      const [h, s] = rgbToHsl(r / n, gr / n, b / n);
      // keep it readable on the dark page: fixed lightness, at least some saturation
      document.documentElement.style.setProperty('--music', 'hsl(' + Math.round(h * 360) + ' ' + Math.round(Math.max(.45, s) * 100) + '% 62%)');
    } catch (e) { }
  };
  img.src = dataUrl;
}
function rgbToHsl(r, g, b) {
  r /= 255; g /= 255; b /= 255;
  const mx = Math.max(r, g, b), mn = Math.min(r, g, b), l = (mx + mn) / 2;
  if (mx === mn) return [0, 0, l];
  const d = mx - mn, s = l > .5 ? d / (2 - mx - mn) : d / (mx + mn);
  const h = mx === r ? (g - b) / d + (g < b ? 6 : 0) : mx === g ? (b - r) / d + 2 : (r - g) / d + 4;
  return [h / 6, s, l];
}
const mmss = s => { s = Math.max(0, Math.round(s || 0)); return Math.floor(s / 60) + ':' + String(s % 60).padStart(2, '0'); };

// panes animate in when they appear
function showPane(id, show) {
  const p = $(id);
  if (p.hidden === !show) return;
  p.hidden = !show;
  if (show) { p.classList.remove('enter'); void p.offsetWidth; p.classList.add('enter'); }
}
document.addEventListener('animationend', e => { if (e.target.classList) e.target.classList.remove('enter', 'swap'); });

const vol = $('vol');
let volTimer = null;
function setVolUi(v) { vol.value = v; vol.style.setProperty('--fill', v + '%'); setText('volValue', Math.round(v)); }
function sendVol(v) { volTouchedAt = Date.now(); setVolUi(v); clearTimeout(volTimer); volTimer = setTimeout(() => send({ cmd: 'volume', value: +v }), 40); }
vol.addEventListener('input', () => sendVol(+vol.value));
$('volDown').addEventListener('click', () => sendVol(Math.max(0, +vol.value - 5)));
$('volUp').addEventListener('click', () => sendVol(Math.min(100, +vol.value + 5)));

$('outBtn').addEventListener('click', () => {
  if (!last) return;
  const list = $('deviceList'); list.innerHTML = '';
  for (const d of last.audio.devices || []) {
    const b = document.createElement('button');
    b.className = 'btn' + (d.id === last.audio.device ? ' on' : '');
    b.textContent = d.name;
    b.addEventListener('click', () => { send({ cmd: 'device', id: d.id }); $('sheet').hidden = true; });
    list.appendChild(b);
  }
  $('sheet').hidden = false;
});
$('sheetClose').addEventListener('click', () => $('sheet').hidden = true);
$('sheet').addEventListener('click', e => { if (e.target === $('sheet')) $('sheet').hidden = true; });

// ---------- messages from the app ----------
if (host) host.addEventListener('message', e => {
  const m = e.data;
  if (m.t === 'config') {
    cfg.launchers = m.launchers || [];
    cfg.profiles = Object.fromEntries((m.profiles || []).map(p => [p.id, p]));
    cfg.eliteBinds = m.eliteBinds || {};
    cfg.eliteBindsSource = m.eliteBindsSource;
    cfg.playlists = m.playlists || [];
    cfg.snippets = m.snippets || [];
    buildLaunchers(); buildElite(); buildPlaylists(); builtDeck = null;
  } else if (m.t === 'thumb') { if (m.key) thumbs[m.key] = m.data; }
  else if (m.t === 'history') { recent = m.items || []; renderRecent(); }
  else if (m.t === 'notifCleared') notifsCleared(m.left);
  else if (m.t === 'open') {
    for (const id of ['healthSheet', 'mixSheet', 'sheet', 'ctlSheet']) $(id).hidden = true;     // one pop-up at a time
    const b = { health: 'healthChip', mixer: 'mixBtn' }[m.sheet]; if (b) $(b).click(); else if (m.sheet) openControls(m.sheet); else closeControls();
  }
  else if (m.t === 'state') {
    if (m.media) m.media.thumb = thumbs[m.media.thumbKey] || null;    // the cover itself came once, by key
    const st = m.demo ? demoState(m) : m;
    last = st; render(st);
  }
});

function buildPlaylists() {
  const row = $('playlists'); row.innerHTML = '';
  cfg.playlists.forEach((p, i) => {
    const b = document.createElement('button'); b.className = 'pl'; b.dataset.cmd = 'playlist'; b.dataset.index = i; b.textContent = p.name;
    row.appendChild(b);
  });
  setHidden('plSec', !cfg.playlists.length);
}

function renderRecent() {
  const box = $('recent'), nowKey = last && last.media ? (last.media.title || '') + '|' + (last.media.artist || '') : '';
  box.innerHTML = '';
  for (const r of recent.slice(0, 8)) {
    const d = document.createElement('div'); d.className = 'rec' + (r.key === nowKey ? ' now' : '');
    d.innerHTML = '<img alt=""><div class="t"><span class="n"></span><span class="a"></span><span class="w"></span></div>';
    if (r.cover) d.querySelector('img').src = r.cover; else d.querySelector('img').style.visibility = 'hidden';
    d.querySelector('.n').textContent = r.title || '';
    d.querySelector('.a').textContent = r.artist || '';
    d.querySelector('.w').textContent = (r.key === nowKey ? 'now' : r.at) + (r.source ? ' · ' + r.source : '');
    box.appendChild(d);
  }
  if (!recent.length) { const s = document.createElement('span'); s.className = 'label'; s.textContent = 'Tracks you play show up here'; box.appendChild(s); }
}

function buildLaunchers() {
  const box = $('launchers'); box.innerHTML = '';
  cfg.launchers.forEach((l, i) => {
    const b = document.createElement('button');
    b.dataset.cmd = 'launch'; b.dataset.index = i;
    b.innerHTML = '<span class="ico"></span><span class="txt"></span>';
    b.querySelector('.ico').textContent = l.icon || '•';
    b.querySelector('.txt').textContent = l.label;
    box.appendChild(b);
  });
}

// ---------- key labels ----------
const SC_NAMES = { SC0C: '-', SC0D: '=', SC1A: '[', SC1B: ']', SC27: ';', SC28: "'", SC29: '`', SC2B: '\\', SC33: ',', SC34: '.', SC35: '/' };
'QWERTYUIOP'.split('').forEach((c, i) => SC_NAMES['SC' + (0x10 + i).toString(16).toUpperCase()] = c);
'ASDFGHJKL'.split('').forEach((c, i) => SC_NAMES['SC' + (0x1E + i).toString(16).toUpperCase()] = c);
'ZXCVBNM'.split('').forEach((c, i) => SC_NAMES['SC' + (0x2C + i).toString(16).toUpperCase()] = c);
'1234567890'.split('').forEach((c, i) => SC_NAMES['SC' + (0x02 + i).toString(16).toUpperCase().padStart(2, '0')] = c);
function keyLabel(spec) {
  if (!spec) return 'not bound';
  // compact: modifiers first in a fixed order, Shift as ⇧, no spaces ("Ctrl+⇧+Z")
  const order = { Ctrl: 0, Alt: 1, Shift: 2, Win: 3 };
  return spec.split(' then ').map(p => {
    const parts = p.length > 1 && p.endsWith('++') ? [...p.slice(0, -2).split('+'), '+'] : p.split('+');
    const key = parts.pop();
    const mods = parts.sort((a, b) => (order[a] ?? 9) - (order[b] ?? 9)).map(m => m === 'Shift' ? '⇧' : m);
    const k = SC_NAMES[key.toUpperCase()] || key.replace('NumpadAdd', 'Num +').replace('NumpadSubtract', 'Num −').replace(/^Numpad/, 'Num ')
      .replace('Delete', 'Del').replace('PageUp', 'PgUp').replace('PageDown', 'PgDn');
    return [...mods, k].join('+');
  }).join(', ');
}

function keyButton(label, keys, opts = {}) {
  const b = document.createElement('button');
  b.className = 'key';
  b.innerHTML = '<span class="kl"></span><span class="kk"></span>';
  b.querySelector('.kl').textContent = label;
  b.querySelector('.kk').textContent = keyLabel(keys);
  b.dataset.keys = keys || '';
  if (opts.profile) b.dataset.profile = opts.profile;
  if (opts.elite) b.dataset.elite = opts.elite;
  if (opts.overlay) b.dataset.overlay = '1';
  if (!keys) b.disabled = true;
  return b;
}

function buildSections(box, sections, profileId) {
  box.innerHTML = '';
  for (const s of sections || []) {
    if (s.title) { const t = document.createElement('div'); t.className = 'sec-title'; t.textContent = s.title; box.appendChild(t); }
    const g = document.createElement('div'); g.className = 'keys';
    for (const k of s.buttons || []) g.appendChild(keyButton(k.label, k.keys, { profile: profileId }));
    box.appendChild(g);
  }
}

// ---------- rendering ----------
const ICON = { game: '🎮', elite: '🚀', call: '💬', desktop: '🖥', app: '🪟', creative: '🎨', home: '🖥', video: '🎬' };
const short = name => (name || '').replace(/^Speakers \((.*)\)$/, '$1').replace(/\(R\)/g, '');
let builtDeck = null, builtGameDeck = null;

function render(s) {
  if (manualView && manualFor !== viewKey(s)) manualView = null;     // another app came to the front
  const view = manualView || s.view || 'home';
  const prof = s.profile ? cfg.profiles[s.profile] : null;
  document.documentElement.style.setProperty('--app', prof && prof.accent ? prof.accent : '#338ced');

  // top
  const app = s.app;
  if (app) {
    setText('nowIcon', ICON[view] || ICON[app.context] || '🪟');
    setText('nowName', prof && view !== 'home' ? prof.name : (app.desc || app.name));
    setText('nowTitle', app.title && app.title !== app.desc ? app.title : '');
  }
  // gaming mode (automatic or by hand); while the PC streams (Apollo) a streaming chip takes its place
  const ag = s.autoGaming || {};
  setHidden('streamChip', !ag.streaming);
  if (ag.streaming) setText('streamChip', 'Streaming · ' + (ag.streaming === 'Apollo stream' ? 'Apollo' : ag.streaming));
  setHidden('gmChip', !!ag.streaming || !s.gamingMode);      // "off" already shows on the dock button
  setText('gmChip', s.gamingMode ? 'Gaming mode on' + (ag.on ? ' · auto' : '') : 'Gaming mode off');
  setText('gmBtnText', s.gamingMode ? 'Gaming on' : 'Gaming mode');
  setClass('gmChip', 'on', s.gamingMode); setClass('gmBtn', 'on', s.gamingMode);
  setHidden('gmAuto', !ag.enabled);
  setHidden('ameChip', !s.ame);
  renderHealthChips(s);
  if (!$('mixSheet').hidden) renderMixer(s.mixer);

  // panes
  const deckView = view === 'app' || view === 'creative' || view === 'call';
  showPane('lHome', view === 'home');
  showPane('lDeck', deckView);
  showPane('lGame', view === 'game');
  showPane('lElite', view === 'elite');
  showPane('lMusic', view === 'music');
  showPane('lVideo', view === 'video');
  showPane('rSys', !(view === 'creative' || view === 'elite' || view === 'music'));
  showPane('rWork', view === 'creative');
  showPane('rElite', view === 'elite');
  setClass(document.querySelector('.main'), 'wide-left', view === 'creative');
  setClass(document.querySelector('.main'), 'full', view === 'music');
  setClass(document.body, 'calm', view === 'game' || view === 'elite');

  // background: album cover for music, the game's art for games, a glow in the app's color otherwise
  const m = s.media, art = s.game && s.game.art;
  if (view === 'music') setAmbient(m && m.thumb, false);
  else if ((view === 'game' || view === 'elite') && art && art.hero) setAmbient(art.hero, false);
  else if (view === 'home' && m && m.playing && m.thumb) setAmbient(m.thumb, true);
  else setAmbient(null);
  if (m && m.thumb) tintFrom(m.thumb);

  // idle: after 3 minutes without keyboard, mouse or touch (not while a game runs) the panel rests on a clock
  const idle = (s.idleSec || 0) > 180 && view !== 'game' && view !== 'elite' && Date.now() - wokeAt > 4000;
  setClass('idle', 'show', idle);
  if (idle) $('idleNp').innerHTML = m && m.playing ? '♪ <b></b> · <span></span>' : '';
  if (idle && m && m.playing) { $('idleNp').querySelector('b').textContent = m.title || ''; $('idleNp').querySelector('span').textContent = m.artist || ''; }

  // what's playing: on the home screen, or under a deck that wants it (browsers)
  const mediaHome = view === 'home', mediaDeck = deckView && prof && prof.media;
  const card = $('media');
  const slot = mediaDeck ? $('deckMedia') : $('lHome');
  if (card.parentElement !== slot) slot.insertBefore(card, slot.firstChild);
  renderMedia(s.media, mediaHome || mediaDeck, mediaHome);

  if (view === 'home') renderHome(s);
  if (deckView) renderDeck(s, prof, view);
  if (view === 'game') renderGame(s, prof);
  if (view === 'elite') renderElite(s);
  if (view === 'music') renderMusic(s);
  if (view === 'creative') renderWork(s, prof); else if (view !== 'music') { renderSystem(s.sys); renderNet(s.net); }
  renderAudio(s.audio);
  renderControls(s, view, prof);
}

function rows(box, items, make) {
  box = el(box);
  while (box.children.length < items.length) { const r = document.createElement('div'); r.className = 'row'; r.innerHTML = '<span class="nm"></span><div class="meter"><i></i></div><span class="num"></span>'; box.appendChild(r); }
  while (box.children.length > items.length) box.lastChild.remove();
  items.forEach((it, i) => { const r = box.children[i]; const [name, frac, num] = make(it); setText(r.children[0], name); setScale(r.querySelector('.meter i'), frac, 'X'); setText(r.children[2], num); });
}

const speed = mbs => mbs >= 1 ? mbs.toFixed(1) + ' MB/s' : Math.round(mbs * 1024) + ' KB/s';

function renderHome(s) {
  renderLastGame(s);
  const sys = s.sys || {};
  setText('netDown', speed(sys.netDownMBs || 0)); setText('netUp', speed(sys.netUpMBs || 0));
  rows('apps', sys.topApps || [], a => [a.name, a.cpu / 100, a.cpu.toFixed(1) + ' %']);
  const u = s.usage || { total: 0, apps: [] };
  setText('todayTotal', hm(u.total));
  const max = Math.max(1, ...u.apps.map(a => a.seconds));
  rows('today', u.apps.filter(a => a.seconds >= 60), a => [a.name || a.exe, a.seconds / max, hm(a.seconds)]);
}

function renderDeck(s, prof, view) {
  setHidden('callRow', view !== 'call');
  if (!prof) {                              // a call app without its own profile: just the big mic button
    if (builtDeck !== null) { $('deck').innerHTML = ''; builtDeck = null; }
    setText('deckName', s.app ? (s.app.desc || s.app.name) : ''); setText('deckNote', ''); setHidden('drivesCard', true);
    return;
  }
  if (builtDeck !== prof.id) {
    buildSections($('deck'), prof.sections, prof.id);
    setText('deckName', prof.name);
    builtDeck = prof.id;
  }
  setClass('deck', 'locked', !s.keysLive);
  const note = !s.keysLive && s.keysWhy ? s.keysWhy
    : prof.source === 'memory' ? 'Keys are Adobe\'s usual defaults; no shortcut file to check them against.' : '';
  setText('deckNote', note);
  setHidden('callRow', view !== 'call');
  setHidden('drivesCard', !prof.drives);
  if (prof.drives) drives('drivesA', s.drives);
}

function drives(box, list) {
  rows(box, list || [], d => [d.name + (d.label ? '  ' + d.label : ''), 1 - d.freeGB / Math.max(1, d.totalGB), d.freeGB + ' / ' + d.totalGB + ' GB']);
  [...el(box).querySelectorAll('.meter i')].forEach((m, i) => { const d = list[i]; setClass(m, 'warning', d && d.freeGB / d.totalGB < .1); });
}

function renderMedia(m, show, big) {
  setHidden('media', !m || !show);
  if (!m || !show) return;
  setClass('media', 'big', big);
  setText('mTitle', m.title || '');
  setText('mArtist', [m.artist, m.album].filter(Boolean).join(' · '));
  setText('mApp', /^[0-9A-F]{12,}$/i.test(m.app || '') ? '' : (m.app || '').replace(/\.exe$/i, '').replace(/^.*[!\\]/, ''));
  setText('mPlay', m.playing ? '⏸' : '▶');
  if ($('mPrev').disabled !== !m.canPrev) $('mPrev').disabled = !m.canPrev;
  if ($('mNext').disabled !== !m.canNext) $('mNext').disabled = !m.canNext;
  const art = $('art');
  if (m.thumb) { if (art.dataset.key !== m.title + m.artist) { art.src = m.thumb; art.dataset.key = m.title + m.artist; art.classList.remove('swap'); void art.offsetWidth; art.classList.add('swap'); } art.style.visibility = 'visible'; }
  else art.style.visibility = 'hidden';
  const hf = m.duration ? m.position / m.duration : 0, hg = glides('home', hf, m.playing);
  const ht = hg ? 'transform 1s linear' : 'none';
  if ($('mProg').style.transition !== ht) $('mProg').style.transition = ht;
  setScale('mProg', hf, 'X');
}

let recentKey = null;
function renderMusic(s) {
  const m = s.media;
  setHidden('muBack', !manualView);
  setClass(document.querySelector('.cover-wrap'), 'empty', !(m && m.thumb));
  if (!m) {
    setText('muTitle', 'Nothing playing'); setText('muArtist', 'Start something in TIDAL, a browser or any player'); setText('muAlbum', '');
    setText('muSource', 'Music'); showSeek(0); setText('muPos', '0:00'); setText('muDur', '0:00');
    return;
  }
  const cover = $('muArt'), key = (m.title || '') + (m.artist || '');
  if (m.thumb && cover.dataset.key !== key) { cover.src = m.thumb; cover.dataset.key = key; cover.classList.remove('swap'); void cover.offsetWidth; cover.classList.add('swap'); }
  setText('muSource', (m.source || 'Playing') + (m.playing ? ' · playing' : ' · paused'));
  setText('muTitle', m.title || '-');
  setText('muArtist', m.artist || '');
  setText('muAlbum', m.album || '');
  const pos = seekHold && Date.now() < seekHold.until ? seekHold.sec : m.position;
  const frac = m.duration ? pos / m.duration : 0;
  if (!seeking) showSeek(frac, glides('mu', frac, m.playing));
  if (recentKey !== (m.title || '') + '|' + (m.artist || '')) { recentKey = (m.title || '') + '|' + (m.artist || ''); renderRecent(); }
  setText('muPos', mmss(pos)); setText('muDur', m.duration ? '-' + mmss(m.duration - pos) : '');
  setText('muPlay', m.playing ? '⏸' : '▶');
  $('muPrev').disabled = !m.canPrev; $('muNext').disabled = !m.canNext;
  setHidden('muShuffle', !m.canShuffle); setClass('muShuffle', 'active', m.shuffle);
  setHidden('muRepeat', !m.canRepeat); setClass('muRepeat', 'active', m.repeat !== 'none');
  setText('muRepeat', m.repeat === 'track' ? '🔂' : '🔁');
  const dev = (s.audio.devices || []).find(d => d.id === s.audio.device);
  setText('muOut', '🔈 ' + (dev ? short(dev.name) : 'Output'));
  setText('muListened', s.listened > 60 ? 'Listened today ' + hm(s.listened) + (m.source ? ' on ' + m.source : '') : '');
}

// ---------- games ----------
function banner(prefix, g, prof) {
  const art = g && g.art || {};
  setSrc(prefix + 'Hero', art.hero);
  setSrc(prefix + 'Logo', art.logo);
  const total = g && g.totalMin != null ? Math.round(g.totalMin / 60 + (g.sessionSec || 0) / 3600) : null;
  setText(prefix + 'Session', hm(g && g.sessionSec));
  setText(prefix + 'Total', total != null ? total.toLocaleString() + ' h in total' : '');
  return art;
}

function renderGame(s, prof) {
  const g = s.game || {};
  const art = banner('g', g, prof);
  const gName = $('gName');
  setText(gName, prof ? prof.name : (g.desc || g.name || ''));
  setHidden(gName, !!art.logo);

  const f = s.fps;
  setText('fpsStatus', f ? '' : (s.fpsStatus === 'off' ? 'FPS counter is switched off' : (s.fpsStatus === 'on' ? 'No frames yet' : s.fpsStatus)));
  setText('fps', f ? f.fps : '-');
  setText('low1', f ? f.low1 + ' fps' : '-');
  setText('frameMs', f ? f.frameMs.toFixed(1) + ' ms' : '-');
  drawGraph(f ? f.graph : []);
  const ss = s.session;
  setText('sessAvg', ss && ss.fpsAvg != null ? ss.fpsAvg + ' fps' : '-');
  figs('sessMax', ss ? [['CPU', deg(ss.cpuMax), ss.cpuMax >= 90], ['GPU', deg(ss.gpuMax)], ['CPU', watt(ss.cpuWMax)], ['GPU', watt(ss.gpuWMax)]] : [], 'Session max');

  const key = (prof ? prof.id : 'none') + (g.antiCheat ? '-ac' : '');
  if (builtGameDeck !== key) {
    const box = $('gDeck');
    buildSections(box, g.antiCheat ? [] : (prof && prof.sections) || [], prof && prof.id);
    if (!g.antiCheat) {
      const t = document.createElement('div'); t.className = 'sec-title'; t.textContent = 'Capture'; box.appendChild(t);
      const gr = document.createElement('div'); gr.className = 'keys';
      gr.appendChild(keyButton('Radeon overlay', 'Alt+R', { overlay: true }));
      box.appendChild(gr);
    }
    builtGameDeck = key;
  }
  setClass('gDeck', 'locked', !s.keysLive && !g.antiCheat);
  setText('gNote', g.antiCheat ? 'Anti-cheat game: the panel shows information only and never presses keys in it.' : (!s.keysLive && s.keysWhy ? s.keysWhy : ''));
}

// ---------- Elite Dangerous ----------
const E_TOGGLES = [
  ['LandingGearToggle', 'Landing gear', 2], ['ToggleCargoScoop', 'Cargo scoop', 9], ['DeployHardpointToggle', 'Hardpoints', 6],
  ['ShipSpotLightToggle', 'Lights', 8], ['NightVisionToggle', 'Night vision', 28], ['ToggleButtonUpInput', 'Silent running', 10],
  ['ToggleFlightAssist', 'Flight assist off', 5], ['PlayerHUDModeToggle', 'Analysis mode', 27], ['ExplorationFSSEnter', 'FSS scanner', -1],
];
const E_ACTIONS = [
  ['UseBoostJuice', 'Boost'], ['DeployHeatSink', 'Heat sink'], ['HyperSuperCombination', 'FSD jump'], ['SelectTarget', 'Target ahead'],
  ['TargetNextRouteSystem', 'Next in route'], ['FireChaffLauncher', 'Chaff'], ['UseShieldCell', 'Shield cell'], ['ChargeECM', 'ECM'],
  ['GalaxyMapOpen', 'Galaxy map'], ['SystemMapOpen', 'System map'], ['PhotoCameraToggle', 'Camera'], ['FocusCommsPanel', 'Comms panel'],
  ['FocusLeftPanel', 'Left panel'], ['FocusRadarPanel', 'Role panel'], ['FocusRightPanel', 'Right panel'],
];
const E_PIPS = [['IncreaseSystemsPower', 'SYS'], ['IncreaseEnginesPower', 'ENG'], ['IncreaseWeaponsPower', 'WEP'], ['ResetPowerDistribution', 'Reset']];
const E_LIGHTS = [
  ['Docked', 0], ['Landed', 1], ['Supercruise', 4], ['Shields up', 3], ['Mass locked', 16, 'warn'], ['FSD charging', 17],
  ['FSD cooldown', 18], ['Scooping fuel', 11], ['Low fuel', 19, 'crit'], ['Overheating', 20, 'crit'], ['In danger', 22, 'crit'], ['Interdicted', 23, 'crit'],
];
const SCOOPABLE = /^[KGBFOAM]/;
const bit = (flags, n) => n >= 0 && Math.floor((flags || 0) / Math.pow(2, n)) % 2 === 1;

function buildElite() {
  const b = cfg.eliteBinds || {};
  // Actions without a keyboard key in Elite's bindings get no button (listed in the note instead).
  const unbound = [];
  const grid = (box, items) => {
    box = $(box); box.innerHTML = ''; const g = document.createElement('div'); g.className = 'keys';
    for (const it of items) { if (b[it[0]]) { const k = keyButton(it[1], b[it[0]], { elite: it[0] }); k.dataset.bit = it[2] ?? -1; g.appendChild(k); } else unbound.push(it[1]); }
    box.appendChild(g);
  };
  grid('eToggles', E_TOGGLES); grid('eActions', E_ACTIONS);
  const pips = $('ePips'); pips.innerHTML = '';
  for (const [a, name] of E_PIPS) {
    const col = document.createElement('div'); col.className = 'pip-col';
    if (name !== 'Reset') { const bar = document.createElement('div'); bar.className = 'pip-bar'; bar.innerHTML = '<i></i><i></i><i></i><i></i>'; col.appendChild(bar); }
    col.appendChild(keyButton(name, b[a], { elite: a }));
    pips.appendChild(col);
  }
  setText('eBindsNote', (cfg.eliteBindsSource ? 'Keys from Elite\'s bindings (' + cfg.eliteBindsSource + ').' : '') +
    (unbound.length ? ' No key there for: ' + unbound.join(', ') + '.' : ''));
}

function renderElite(s) {
  const g = s.game || {}, e = s.elite || {};
  banner('e', g);
  setText('eFps', s.fps ? s.fps.fps : '-'); setText('eLow', s.fps ? s.fps.low1 : '-');

  setText('eSystem', e.system || '-');
  setText('ePlace', e.station ? '⚓ ' + e.station : (e.body || ''));
  setText('eSysInfo', [e.allegiance, e.economy, e.security, e.population ? e.population.toLocaleString() + ' people' : null].filter(Boolean).join(' · '));

  setText('eShipLabel', 'Ship' + (e.shipName && e.shipName.trim() ? ' · ' + e.shipName.trim() : ''));
  setText('eShip', e.ship || '-');
  const fuel = e.fuel, cap = e.fuelCap || {};
  if (fuel && cap.main) { setScale('eFuelBar', fuel.main / cap.main, 'X'); setText('eFuel', fuel.main.toFixed(1) + ' / ' + cap.main + ' t'); setClass('eFuelBar', 'critical', bit(e.flags, 19)); }
  else { setScale('eFuelBar', 0, 'X'); setText('eFuel', '-'); }
  if (e.cargoCap) { setScale('eCargoBar', (e.cargo || 0) / e.cargoCap, 'X'); setText('eCargo', (e.cargo || 0) + ' / ' + e.cargoCap + ' t'); }
  else { setScale('eCargoBar', 0, 'X'); setText('eCargo', e.cargo != null ? e.cargo + ' t' : '-'); }
  setText('eJump', e.maxJump ? 'Jump range ' + e.maxJump.toFixed(1) + ' ly' : '');

  const r = e.route || { left: 0, next: [] };
  setText('eJumps', r.left ? r.left + (r.left === 1 ? ' jump left' : ' jumps left') : (e.target ? 'Target: ' + e.target.name : 'No route'));
  setText('eDest', r.destination ? '→ ' + r.destination : '');
  const rb = $('eRoute');
  while (rb.children.length < r.next.length) { const d = document.createElement('div'); d.className = 'row'; d.innerHTML = '<span class="nm"></span><span></span><span class="num"></span>'; rb.appendChild(d); }
  while (rb.children.length > r.next.length) rb.lastChild.remove();
  r.next.forEach((n, i) => { const d = rb.children[i]; setText(d.children[0], n.name); setText(d.children[2], (n.cls || '?') + (SCOOPABLE.test(n.cls || '') ? ' · scoop' : '')); setClass(d.children[2], 'scoop', SCOOPABLE.test(n.cls || '')); });

  const lights = $('eLights');
  if (!lights.children.length) for (const [name, , kind] of E_LIGHTS) { const d = document.createElement('span'); d.className = 'light' + (kind ? ' ' + kind : ''); d.textContent = name; lights.appendChild(d); }
  E_LIGHTS.forEach(([, n], i) => setClass(lights.children[i], 'on', bit(e.flags, n)));
  setText('eLegal', [e.legal, e.balance != null ? Math.round(e.balance).toLocaleString() + ' cr' : null].filter(Boolean).join(' · '));

  // toggles lit from the ship's status
  for (const k of $('eToggles').querySelectorAll('.key')) setClass(k, 'on', bit(e.flags, +k.dataset.bit));
  const pips = e.pips || [0, 0, 0];
  [...$('ePips').querySelectorAll('.pip-bar')].forEach((bar, i) => {
    const v = pips[i] || 0;
    [...bar.children].forEach((seg, j) => { setClass(seg, 'full', v >= (j + 1) * 2); setClass(seg, 'half', v === j * 2 + 1); });
  });
  setClass('rElite', 'locked', !s.keysLive);
  [...$('rElite').querySelectorAll('.deck, .pips')].forEach(d => setClass(d, 'locked', !s.keysLive));
}

// ---------- system & workstation columns ----------
function hw(list, re) {
  const x = (list || []).find(v => re.test(v.label));
  if (!x) return null;
  const n = parseFloat(String(x.raw ?? x.value).replace(',', '.'));
  return isNaN(n) ? null : n;
}
function readHw(sys) {
  const h = sys.hwinfo || [];
  return {
    any: h.length > 0,
    cpuT: hw(h, /^CPU \(Tctl\/Tdie\)|Tctl/),
    gpuT: hw(h, /^GPU Temperature/),
    cpuW: hw(h, /^CPU Package Power$|^CPU PPT$/),
    gpuW: hw(h, /^Total Board Power \(TBP\)$/) ?? hw(h, /^Total Graphics Power \(TGP\)$|^GPU ASIC Power$|^GPU Power$/),
  };
}

function setMeter(id, pct, warnAt, critAt) {
  const e = el(id);
  setScale(e, pct / 100, 'X');
  setClass(e, 'warning', warnAt != null && pct >= warnAt && pct < critAt);
  setClass(e, 'critical', critAt != null && pct >= critAt);
}

function tempStatus(id, t, warn, crit) {
  const e = el(id);
  const [txt, cls] = t == null || t < warn ? ['', 'status'] : t >= crit ? ['▲ at limit', 'status critical'] : ['▲ hot', 'status warning'];
  setText(e, txt);
  if (e.className !== cls) e.className = cls;
}

function renderSystem(sys) {
  if (!sys) return;
  setText('cpuLoad', sys.cpuLoad); setMeter('cpuLoadBar', sys.cpuLoad);
  setText('cpuClock', (sys.cpuMhz / 1000).toFixed(2));
  setText('gpuLoad', sys.gpuLoad); setMeter('gpuLoadBar', sys.gpuLoad);
  setText('vram', sys.vramUsedGB.toFixed(1));
  setText('ram', sys.ramUsedGB.toFixed(1)); setText('ramTotal', '/ ' + sys.ramTotalGB + ' GB');
  setMeter('ramBar', 100 * sys.ramUsedGB / sys.ramTotalGB, 85, 95);
  const t = readHw(sys);
  setText('cpuTemp', t.cpuT == null ? '-' : Math.round(t.cpuT));
  setText('gpuTemp', t.gpuT == null ? '-' : Math.round(t.gpuT));
  tempStatus('cpuTempStatus', t.cpuT, 85, 95);
  tempStatus('gpuTempStatus', t.gpuT, 85, 95);
  const parts = [];
  if (t.cpuW != null) parts.push('CPU ' + Math.round(t.cpuW) + ' W');
  if (t.gpuW != null) parts.push('GPU ' + Math.round(t.gpuW) + ' W');
  setText('power', parts.length ? parts.join('  ·  ') : '-');
  setHidden('hwHint', t.any);
  renderCores(sys.threads || []);
}

// ---------- network: ping, jitter, packet loss ----------
function netStatus(id, v, warn, crit, warnText, critText) {
  const e = el(id);
  const [txt, cls] = v == null || v < warn ? ['', 'status'] : v >= crit ? ['▲ ' + critText, 'status critical'] : ['▲ ' + warnText, 'status warning'];
  setText(e, txt);
  if (e.className !== cls) e.className = cls;
}
function renderNet(n) {
  document.querySelectorAll('.net-cell').forEach(c => setHidden(c, !n));
  if (!n) return;
  setText('pingMs', n.ping == null ? '-' : Math.round(n.ping));
  netStatus('pingStatus', n.ping == null ? 999 : n.ping, 60, 120, 'high', n.ping == null ? 'no reply' : 'slow');
  setText('jitterMs', n.jitter == null ? '-' : n.jitter.toFixed(1));
  netStatus('jitterStatus', n.jitter, 10, 30, 'uneven', 'unstable');
  setText('lossPct', n.loss == null ? '-' : Math.round(n.loss));
  netStatus('lossStatus', n.loss, 1, 5, 'some loss', 'losing packets');
  // sparkline of the last minute: gaps and red ticks where a ping got no reply
  const sp = n.samples || [], ok = sp.filter(v => v >= 0);
  const top = Math.max(20, ...ok) * 1.15, N = 30, dx = 100 / (N - 1), x0 = (N - sp.length) * dx;
  let d = '', lost = '', pen = false;
  sp.forEach((v, i) => {
    const x = (x0 + i * dx).toFixed(1);
    if (v < 0) { lost += 'M' + x + ' 16V24'; pen = false; return; }
    d += (pen ? 'L' : 'M') + x + ' ' + (23 - 21 * v / top).toFixed(1); pen = true;
  });
  const svg = $('pingSpark');
  if (svg.dataset.d !== d + lost) { svg.dataset.d = d + lost; svg.querySelector('.ln').setAttribute('d', d); svg.querySelector('.lost').setAttribute('d', lost); }
}

function renderWork(s, prof) {
  const sys = s.sys; if (!sys) return;
  const a = s.appStats;
  setText('wAppCpu', a ? a.cpu.toFixed(1) : '-');
  setText('wAppMem', a ? a.memGB.toFixed(1) : '-');
  setText('wToday', hm(s.appToday));
  setText('wRam', sys.ramUsedGB.toFixed(1)); setText('wRamTotal', '/ ' + sys.ramTotalGB + ' GB');
  setMeter('wRamBar', 100 * sys.ramUsedGB / sys.ramTotalGB, 85, 95);
  setText('wVram', sys.vramUsedGB.toFixed(1)); setMeter('wGpuBar', sys.gpuLoad); setText('wGpu', 'GPU load ' + sys.gpuLoad + ' %');
  setText('wCpu', sys.cpuLoad); setMeter('wCpuBar', sys.cpuLoad);
  const t = readHw(sys);
  setText('wCpuTemp', t.cpuT == null ? (sys.cpuMhz / 1000).toFixed(2) + ' GHz' : Math.round(t.cpuT) + ' °C · ' + (sys.cpuMhz / 1000).toFixed(2) + ' GHz');
  setText('wGpuTemp', t.gpuT == null ? '-' : Math.round(t.gpuT));
  setText('wPower', [t.cpuW != null ? 'CPU ' + Math.round(t.cpuW) : null, t.gpuW != null ? 'GPU ' + Math.round(t.gpuW) : null].filter(Boolean).join(' · ') + (t.cpuW != null || t.gpuW != null ? ' W' : ''));
  drives('drivesW', s.drives);
}

let coreAvg = [];
function renderCores(raw) {
  coreAvg = raw.map((v, i) => coreAvg[i] == null ? v : coreAvg[i] * .45 + v * .55);
  const t = coreAvg;
  const box = $('coreBars');
  const cores = Math.ceil(t.length / 2);
  if (box.children.length !== cores) {
    box.innerHTML = '';
    for (let c = 0; c < cores; c++) {
      const d = document.createElement('div'); d.className = 'core';
      d.innerHTML = '<div class="pair"><div class="bar"><i></i></div><div class="bar"><i></i></div></div><span class="name">' + c + '</span>';
      box.appendChild(d);
    }
  }
  [...box.children].forEach((d, c) => {
    const bars = d.querySelectorAll('.bar i');
    setScale(bars[0], (t[2 * c] || 0) / 100, 'Y');
    setScale(bars[1], (t[2 * c + 1] || 0) / 100, 'Y');
  });
}

function renderAudio(a) {
  if (!a) return;
  if (Date.now() - volTouchedAt > 1500 && +vol.value !== a.level) setVolUi(a.level);
  setText('muteBtn', a.muted ? '🔇' : '🔊');
  setClass('muteBtn', 'muted', a.muted);
  const dev = (a.devices || []).find(d => d.id === a.device);
  setText('outName', dev ? short(dev.name) : 'Output');
  const micMuted = a.mic === true;
  setText('micText', a.mic == null ? 'No mic' : (micMuted ? 'Mic muted' : 'Mic on'));
  setClass('micBtn', 'muted', micMuted);
  setText('micBigText', micMuted ? 'Muted - tap to talk' : 'Mic on - tap to mute');
  setClass('micBig', 'muted', micMuted);
}

// ---------- frame-time graph (one series, so no legend; gridlines name the fps they stand for) ----------
function drawGraph(ms) {
  const c = $('ftGraph');
  const dpr = window.devicePixelRatio || 1;
  const w = c.clientWidth, h = c.clientHeight;
  if (!w || !h) return;
  if (c.width !== Math.round(w * dpr) || c.height !== Math.round(h * dpr)) { c.width = Math.round(w * dpr); c.height = Math.round(h * dpr); }
  const g = c.getContext('2d');
  g.setTransform(dpr, 0, 0, dpr, 0, 0);
  g.clearRect(0, 0, w, h);
  const css = getComputedStyle(document.documentElement);
  const padL = 64, padB = 6, padT = 6;
  const sorted = [...ms].sort((a, b) => a - b);
  const p95 = sorted.length ? sorted[Math.floor(sorted.length * 0.95)] : 16.7;
  const top = Math.min(100, Math.max(20, p95 * 1.6));
  const y = v => padT + (h - padT - padB) * (1 - Math.min(v, top) / top);
  g.font = '13px "Cascadia Mono", Consolas, monospace';
  g.textBaseline = 'middle';
  for (const [v, label] of [[1000 / 144, '144'], [1000 / 60, '60 fps'], [1000 / 30, '30 fps']]) {
    if (v > top) continue;
    g.strokeStyle = css.getPropertyValue('--grid'); g.lineWidth = 1;
    g.beginPath(); g.moveTo(padL, Math.round(y(v)) + .5); g.lineTo(w, Math.round(y(v)) + .5); g.stroke();
    g.fillStyle = css.getPropertyValue('--ink-2'); g.fillText(label, 4, y(v));
  }
  g.strokeStyle = css.getPropertyValue('--axis');
  g.beginPath(); g.moveTo(padL, h - padB + .5); g.lineTo(w, h - padB + .5); g.stroke();
  if (ms.length < 2) return;
  const n = 240, dx = (w - padL) / (n - 1), x0 = padL + (n - ms.length) * dx;
  g.strokeStyle = css.getPropertyValue('--accent'); g.lineWidth = 2; g.lineJoin = 'round';
  g.beginPath();
  ms.forEach((v, i) => { const x = x0 + i * dx; i ? g.lineTo(x, y(v)) : g.moveTo(x, y(v)); });
  g.stroke();
}

// ---------- system status: health chip, test chip, status sheet ----------
const deg = v => v == null ? null : Math.round(v) + '°';
const watt = v => v == null ? null : Math.round(v) + ' W';
// A row of small figures; items: [label, value, warn]; missing values are left out. An optional title goes first.
function figs(box, items, title) {
  box = el(box);
  const shown = items.filter(i => i[1] != null);
  const key = (title || '') + JSON.stringify(shown);
  if (box.dataset.key === key) return;
  box.dataset.key = key; box.innerHTML = '';
  if (!shown.length) return;
  if (title) { const t = document.createElement('span'); t.className = 'fig'; t.innerHTML = '<span></span>'; t.firstChild.textContent = title; box.appendChild(t); }
  for (const [label, value, warn] of shown) {
    const f = document.createElement('span'); f.className = 'fig' + (warn ? ' warn' : '');
    f.innerHTML = '<b></b><span></span>'; f.firstChild.textContent = value; f.lastChild.textContent = label;
    box.appendChild(f);
  }
}

function healthLevel(h) {
  if (!h) return ['Status', ''];
  // only what came after "Mark as seen" colours the chip; the sheet keeps the whole history
  if (h.restartsNewCount > 0 && h.lastNewRestartHoursAgo != null && h.lastNewRestartHoursAgo < 24) return ['Unexpected restart ' + h.lastNewRestartShort, 'bad'];
  if (h.wheaNew > 0) return ['WHEA errors · ' + h.wheaNew, 'warn'];
  if (h.gpuResetsNew > 0) return ['GPU driver resets · ' + h.gpuResetsNew, 'warn'];
  return ['Stable · up ' + hm(h.upSec), 'ok'];
}

function renderHealthChips(s) {
  const h = s.health;
  const [txt, lvl] = healthLevel(h);
  setText('healthChip', txt);
  const cls = 'chip health' + (lvl ? ' ' + lvl : '');
  if ($('healthChip').className !== cls) $('healthChip').className = cls;
  setHidden('testChip', !(h && h.test));
  if (h && h.test) setText('testChip', 'Test · ' + h.test);
  if (!$('healthSheet').hidden) renderHealthSheet(s);
}

$('healthChip').addEventListener('click', () => { $('healthSheet').hidden = false; if (last) renderHealthSheet(last); });
$('hsClose').addEventListener('click', () => $('healthSheet').hidden = true);
$('healthSheet').addEventListener('click', e => { if (e.target === $('healthSheet')) $('healthSheet').hidden = true; });
$('autoBtn').addEventListener('click', () => send({ cmd: 'autoGaming' }));
$('seenBtn').addEventListener('click', () => { send({ cmd: 'healthSeen' }); toast('Warnings marked as seen: the chip turns green until something new happens'); });
$('lastGame').addEventListener('click', () => $('healthChip').click());

function cellEl(label, value, note, lvl) {
  const c = document.createElement('div'); c.className = 'hs-cell' + (lvl ? ' ' + lvl : '');
  c.innerHTML = '<span class="label"></span><b></b><span class="note"></span>';
  c.children[0].textContent = label; c.children[1].textContent = value; c.children[2].textContent = note || '';
  return c;
}

function renderHealthSheet(s) {
  const h = s.health || {}, ag = s.autoGaming || {};
  setText('hsBoot', h.boot ? 'Windows started ' + h.boot : '');
  const cells = [
    ['Uptime', hm(h.upSec), 'since ' + (h.boot || '-'), 'ok'],
    ['Hardware errors', String(h.whea ?? '-'), 'WHEA since Windows started', h.whea > 0 ? 'warn' : 'ok'],
    ['GPU driver resets', String(h.gpuResets ?? '-'), 'since Windows started', h.gpuResets > 0 ? 'warn' : 'ok'],
    ['Unexpected restarts', String(h.restartsCount ?? '-'), h.restartsCount ? 'last: ' + h.restarts[0] + (h.restartsNewCount ? '' : ' · seen') : 'none in the last 7 days',
      h.restartsNewCount ? (h.lastNewRestartHoursAgo < 24 ? 'bad' : 'warn') : 'ok'],
    ['Windows Update', h.wuPausedUntil ? 'Paused' : 'Active', h.wuPausedUntil ? 'until ' + h.wuPausedUntil : 'installs updates as usual', h.wuPausedUntil ? (h.wuDaysLeft < 2 ? 'warn' : '') : 'ok'],
    h.testConfigured ? ['Burn-in test', h.test ? 'Running' : 'Not running', h.test || 'no test right now', h.test ? 'warn' : ''] : null,
    ['Gaming mode', s.gamingMode ? 'On' : 'Off', ag.streaming ? 'streaming (' + ag.streaming + '): hands off' : ag.on ? 'on for ' + (ag.game || 'a game') : (ag.enabled ? 'switches on when a game starts' : 'automatic switching is off'), s.gamingMode ? 'ok' : ''],
    ['HWiNFO sensors', (s.sys && s.sys.hwinfo && s.sys.hwinfo.length) ? s.sys.hwinfo.length + ' values' : 'Not running', 'temperatures and power for the panel', (s.sys && s.sys.hwinfo && s.sys.hwinfo.length) ? 'ok' : 'warn'],
  ];
  const grid = $('hsGrid'); const key = JSON.stringify(cells);
  if (grid.dataset.key !== key) { grid.dataset.key = key; grid.innerHTML = ''; for (const c of cells) if (c) grid.appendChild(cellEl(...c)); }

  const list = (s.session ? [Object.assign({}, s.session, { when: 'now', result: 'running' })] : []).concat(s.sessions || []);
  const tbl = $('sessTable'); const tkey = JSON.stringify(list);
  if (tbl.dataset.key !== tkey) {
    tbl.dataset.key = tkey; tbl.innerHTML = '';
    if (!list.length) { const n = document.createElement('span'); n.className = 'note'; n.textContent = 'No game sessions yet: from now on every game is recorded here.'; tbl.appendChild(n); }
    for (const x of list.slice(0, 7)) {
      const r = document.createElement('div'); r.className = 'sess-row';
      r.innerHTML = '<span class="g"></span><span class="m"></span><span class="m"></span><span class="m"></span><span class="m"></span><span class="r"></span>';
      const temps = [['CPU', x.cpuMax], ['GPU', x.gpuMax]].filter(t => t[1] != null).map(t => t[0] + ' ' + t[1] + '°').join(' · ');
      r.children[0].textContent = x.game || '-';
      r.children[1].textContent = x.when || '';
      r.children[2].textContent = hm((x.minutes || 0) * 60);
      r.children[3].textContent = x.fpsAvg != null ? x.fpsAvg + (x.low1Avg != null ? ' / ' + x.low1Avg : '') + ' fps' : '-';
      r.children[4].textContent = temps || '-';
      r.children[5].textContent = x.result === 'ok' ? '✓ no problems' : x.result;
      r.children[5].className = 'r ' + (x.result === 'running' ? 'run' : x.ok ? 'ok' : 'bad');
      tbl.appendChild(r);
    }
  }
  setHidden('seenBtn', !(h.wheaNew > 0 || h.gpuResetsNew > 0 || (h.restartsNewCount > 0 && h.lastNewRestartHoursAgo < 24)));
  setText('autoBtn', 'Automatic gaming mode: ' + (ag.enabled ? 'on' : 'off'));
  setClass('autoBtn', 'on', ag.enabled);
  setText('autoNote', ag.streaming ? 'The PC is streaming (' + ag.streaming + '): gaming mode is left alone until it ends.'
    : 'On when a game starts, off 15 s after it closes. Left alone while streaming (Apollo, Sunshine, Playnite fullscreen).');
}

// ---------- home: the last game session ----------
function renderLastGame(s) {
  const x = (s.sessions || [])[0];
  const show = !!x && x.endedHoursAgo < 24;
  setHidden('lastGame', !show);
  if (!show) return;
  setText('lgName', x.game || '');
  setText('lgWhen', x.when + ' · ' + hm((x.minutes || 0) * 60));
  figs('lgFigs', [['fps avg', x.fpsAvg != null ? String(x.fpsAvg) : null], ['1% low', x.low1Avg != null ? String(x.low1Avg) : null],
    ['CPU max', deg(x.cpuMax), x.cpuMax >= 90], ['GPU max', deg(x.gpuMax)]]);
  setText('lgRes', x.ok ? '✓ No problems' : '▲ ' + x.result);
  const cls = 'lg-res ' + (x.ok ? 'ok' : 'bad');
  if ($('lgRes').className !== cls) $('lgRes').className = cls;
}

// ---------- volume per app ----------
const mixTouched = {};
$('mixBtn').addEventListener('click', () => { $('mixSheet').hidden = false; send({ cmd: 'mixer', open: true }); });
const closeMix = () => { $('mixSheet').hidden = true; send({ cmd: 'mixer', open: false }); };
$('mixClose').addEventListener('click', closeMix);
$('mixSheet').addEventListener('click', e => { if (e.target === $('mixSheet')) closeMix(); });

function renderMixer(list) {
  if (!list) return;
  const box = $('mixList'), keys = list.map(a => a.key).join('|');
  if (box.dataset.keys !== keys) {
    box.dataset.keys = keys; box.innerHTML = '';
    if (!list.length) { const n = document.createElement('span'); n.className = 'note'; n.textContent = 'No app has sound open right now.'; box.appendChild(n); }
    for (const a of list) {
      const r = document.createElement('div'); r.className = 'mix-row'; r.dataset.key = a.key;
      r.innerHTML = '<span class="nm"></span><input type="range" min="0" max="100" step="1"><span class="pc"></span><button class="btn"></button>';
      const inp = r.querySelector('input'); let t = null;
      inp.setAttribute('aria-label', 'Volume of ' + a.name);
      inp.addEventListener('input', () => {
        mixTouched[a.key] = Date.now(); inp.style.setProperty('--fill', inp.value + '%'); setText(r.querySelector('.pc'), inp.value);
        clearTimeout(t); t = setTimeout(() => send({ cmd: 'appVolume', key: a.key, value: +inp.value }), 40);
      });
      r.querySelector('.btn').addEventListener('click', () => send({ cmd: 'appMute', key: a.key }));
      box.appendChild(r);
    }
  }
  list.forEach((a, i) => {
    const r = box.children[i]; if (!r || r.dataset.key !== a.key) return;
    setText(r.querySelector('.nm'), a.name);
    setClass(r, 'playing', a.playing); setClass(r, 'muted', a.muted);
    setText(r.querySelector('.btn'), a.muted ? '🔇' : '🔊');
    const inp = r.querySelector('input');
    if (Date.now() - (mixTouched[a.key] || 0) > 1500 && +inp.value !== a.volume) {
      inp.value = a.volume; inp.style.setProperty('--fill', a.volume + '%'); setText(r.querySelector('.pc'), a.volume);
    }
  });
}

// ---------- demo mode (preview.txt "demo:<screen>"): sample data and generated artwork for screenshots ----------
// Nothing from this PC is shown: a fictional game, a fictional track, sample app usage.
let rnd = 7;
const rand = () => (rnd = (rnd * 16807) % 2147483647) / 2147483647;
const demoCache = {};
function demoImage(key, w, h, draw) {
  if (demoCache[key]) return demoCache[key];
  const c = document.createElement('canvas'); c.width = w; c.height = h;
  draw(c.getContext('2d'), w, h);
  return demoCache[key] = c.toDataURL('image/jpeg', .9);
}
// synthwave cover: gradient sky, striped sun, perspective grid
function demoCover(key, h1, h2) {
  return demoImage('cover' + key, 512, 512, (g, w, h) => {
    const sky = g.createLinearGradient(0, 0, 0, h * .62);
    sky.addColorStop(0, `hsl(${h2} 70% 10%)`); sky.addColorStop(1, `hsl(${h1} 75% 38%)`);
    g.fillStyle = sky; g.fillRect(0, 0, w, h);
    const sun = g.createLinearGradient(0, h * .18, 0, h * .62);
    sun.addColorStop(0, `hsl(${(h1 + 40) % 360} 100% 66%)`); sun.addColorStop(1, `hsl(${h1} 95% 55%)`);
    g.save(); g.beginPath(); g.arc(w / 2, h * .5, w * .27, 0, Math.PI * 2); g.clip();
    g.fillStyle = sun; g.fillRect(0, 0, w, h);
    g.fillStyle = `hsl(${h2} 70% 10%)`;
    for (let i = 0; i < 6; i++) g.fillRect(0, h * (.44 + i * .033), w, 3 + i * 1.8);
    g.restore();
    g.fillStyle = `hsl(${h2} 60% 7%)`; g.fillRect(0, h * .62, w, h * .38);
    g.strokeStyle = `hsla(${h1} 100% 62% / .85)`; g.lineWidth = 2;
    for (let i = 0; i <= 8; i++) { const y = h * .62 + Math.pow(i / 8, 1.8) * h * .38; g.beginPath(); g.moveTo(0, y); g.lineTo(w, y); g.stroke(); }
    for (let i = -10; i <= 10; i++) { g.beginPath(); g.moveTo(w / 2 + i * 14, h * .62); g.lineTo(w / 2 + i * 90, h); g.stroke(); }
  });
}
// space scene for the demo game: stars, a ringed planet, a nebula glow
function demoHero() {
  return demoImage('hero', 1600, 560, (g, w, h) => {
    rnd = 11;
    g.fillStyle = '#03050c'; g.fillRect(0, 0, w, h);
    const neb = g.createRadialGradient(w * .7, h * .4, 10, w * .7, h * .4, w * .55);
    neb.addColorStop(0, 'rgba(120,60,200,.55)'); neb.addColorStop(.5, 'rgba(30,90,200,.25)'); neb.addColorStop(1, 'rgba(0,0,0,0)');
    g.fillStyle = neb; g.fillRect(0, 0, w, h);
    for (let i = 0; i < 420; i++) { g.fillStyle = `rgba(255,255,255,${.3 + rand() * .7})`; const r = rand() * 1.6; g.beginPath(); g.arc(rand() * w, rand() * h, r, 0, 7); g.fill(); }
    const px = w * .64, py = h * .55, pr = h * .42;
    const pl = g.createRadialGradient(px - pr * .4, py - pr * .4, pr * .1, px, py, pr);
    pl.addColorStop(0, '#ffcf8a'); pl.addColorStop(.45, '#d2682e'); pl.addColorStop(1, '#2a0d08');
    g.fillStyle = pl; g.beginPath(); g.arc(px, py, pr, 0, 7); g.fill();
    g.save(); g.translate(px, py); g.rotate(-.32); g.scale(1, .22);
    g.strokeStyle = 'rgba(255,214,160,.55)'; g.lineWidth = 16; g.beginPath(); g.arc(0, 0, pr * 1.55, 0, 7); g.stroke();
    g.strokeStyle = 'rgba(255,190,130,.3)'; g.lineWidth = 34; g.beginPath(); g.arc(0, 0, pr * 1.85, 0, 7); g.stroke();
    g.restore();
  });
}
function demoTrack() {
  const pos = 60 + (Date.now() / 1000) % 150;
  return { title: 'Nightdrive', artist: 'Neon Coast', album: 'Afterglow', app: 'Spotify.exe', source: 'Spotify', playing: true,
    position: pos, duration: 241, canSeek: true, canPrev: true, canNext: true, canShuffle: true, canRepeat: true, shuffle: false, repeat: 'none',
    thumb: demoCover('a', 320, 260), thumbKey: 'demo' };
}
let demoFrames = null, demoThreads = null;
function demoState(s) {
  const d = s.demo, t = Object.assign({}, s);
  const sys = Object.assign({}, s.sys || {});
  t.sys = sys;
  t.app = { pid: 1, name: 'explorer', desc: 'Desktop', title: '', fullscreen: false, context: 'desktop' };
  t.health = { upSec: 5 * 3600 + 23 * 60, boot: 'Fri 07:12', whea: 0, gpuResets: 0, restarts: [], restartsCount: 0, lastRestartHoursAgo: null,
    lastRestartShort: null, wuPausedUntil: null, wuDaysLeft: null, test: null, testConfigured: false };
  t.usage = { total: 7 * 3600 + 12 * 60, apps: [
    { exe: 'Photoshop', name: 'Photoshop', seconds: 2 * 3600 + 14 * 60 }, { exe: 'Code', name: 'Visual Studio Code', seconds: 5520 },
    { exe: 'firefox', name: 'Firefox', seconds: 3480 }, { exe: 'Discord', name: 'Discord', seconds: 2460 },
    { exe: 'Spotify', name: 'Spotify', seconds: 1560 }, { exe: 'explorer', name: 'Windows Explorer', seconds: 780 }] };
  sys.topApps = [{ name: 'Photoshop', cpu: 6.2, memGB: 3.1 }, { name: 'Code', cpu: 2.4, memGB: 1.2 }, { name: 'firefox', cpu: 1.6, memGB: 2.4 },
    { name: 'Discord', cpu: 0.7, memGB: 0.6 }, { name: 'Spotify', cpu: 0.4, memGB: 0.4 }];
  sys.netDownMBs = 2.4; sys.netUpMBs = 0.31;
  sys.cpuLoad = 9; sys.cpuMhz = 5130; sys.gpuLoad = 6; sys.vramUsedGB = 2.9; sys.ramUsedGB = 14.6; sys.ramTotalGB = 32;
  sys.hwinfo = [{ label: 'CPU (Tctl/Tdie)', value: '46.2 °C', raw: '46.2' }, { label: 'CPU Package Power', value: '38.4 W', raw: '38.4' },
    { label: 'GPU Temperature', value: '41.0 °C', raw: '41' }, { label: 'Total Board Power (TBP)', value: '34.8 W', raw: '34.8' }];
  if (!demoThreads) { rnd = 5; demoThreads = Array.from({ length: 16 }, () => Math.round(4 + rand() * 22)); }
  sys.threads = demoThreads;
  rnd = 3;
  t.net = { target: '1.1.1.1', ping: 9, jitter: 0.6, loss: 0, router: 0, samples: Array.from({ length: 30 }, () => 8 + Math.round(rand() * 3)) };
  t.sessions = [
    { game: 'Starfall Odyssey', when: 'Today 20:14', minutes: 102, endedHoursAgo: 1.2, fpsAvg: 141, low1Avg: 98, cpuMax: 71, gpuMax: 74, ok: true, result: 'ok' },
    { game: 'Iron Tide', when: 'Thu 17 Dec 21:02', minutes: 64, endedHoursAgo: 24, fpsAvg: 162, low1Avg: 121, cpuMax: 66, gpuMax: 69, ok: true, result: 'ok' },
    { game: 'Starfall Odyssey', when: 'Wed 16 Dec 19:40', minutes: 133, endedHoursAgo: 48, fpsAvg: 138, low1Avg: 95, cpuMax: 72, gpuMax: 75, ok: true, result: 'ok' }];
  t.session = null;
  t.gamingMode = false; t.autoGaming = { enabled: true, on: false, game: null, streaming: null };
  t.media = demoTrack(); t.listened = 2 * 3600 + 9 * 60;
  t.mixer = [{ key: 'Spotify', name: 'Spotify', volume: 70, muted: false, playing: true }, { key: 'Discord', name: 'Discord', volume: 85, muted: false, playing: true },
    { key: 'starfall', name: 'Starfall Odyssey', volume: 100, muted: false, playing: true }, { key: 'firefox', name: 'Firefox', volume: 100, muted: true, playing: false },
    { key: 'system', name: 'System sounds', volume: 40, muted: false, playing: false }];
  t.audio = { level: 42, muted: false, mic: false, device: 'spk', devices: [{ id: 'spk', name: 'Speakers' }, { id: 'hp', name: 'Headphones' }] };
  t.ame = false; t.keysLive = true; t.keysWhy = null;
  if (d === 'game') {
    t.view = 'game'; t.profile = null;
    t.app = { pid: 2, name: 'StarfallOdyssey', desc: 'Starfall Odyssey', title: '', fullscreen: true, context: 'game' };
    t.game = { pid: 2, name: 'StarfallOdyssey', desc: 'Starfall Odyssey', profile: null, sessionSec: 3600 + 47 * 60, totalMin: 121 * 60,
      art: { hero: demoHero(), logo: null }, antiCheat: false };
    if (!demoFrames) { rnd = 9; demoFrames = Array.from({ length: 240 }, (_, i) => +(6.6 + rand() * .7 + (i % 57 === 0 ? 4 + rand() * 3 : 0)).toFixed(2)); }
    t.fps = { fps: 144, low1: 117, frameMs: 6.94, graph: demoFrames }; t.fpsStatus = 'on';
    t.session = { fpsAvg: 142, cpuMax: 69, gpuMax: 72, cpuWMax: 91, gpuWMax: 291 };
    t.gamingMode = true; t.autoGaming = { enabled: true, on: true, game: 'Starfall Odyssey', streaming: null };
    sys.cpuLoad = 34; sys.cpuMhz = 5240; sys.gpuLoad = 98; sys.vramUsedGB = 11.6; sys.ramUsedGB = 18.2;
    rnd = 13; sys.threads = Array.from({ length: 16 }, () => Math.round(18 + rand() * 55));
    sys.hwinfo = [{ label: 'CPU (Tctl/Tdie)', value: '66.4 °C', raw: '66.4' }, { label: 'CPU Package Power', value: '84.1 W', raw: '84.1' },
      { label: 'GPU Temperature', value: '70.0 °C', raw: '70' }, { label: 'Total Board Power (TBP)', value: '288.3 W', raw: '288.3' }];
  } else if (d === 'music') {
    t.view = 'music';
    t.app = { pid: 3, name: 'Spotify', desc: 'Spotify', title: '', fullscreen: false, context: 'app' };
    if (!demoCache.recentSet) {
      demoCache.recentSet = true;
      recent = [['Nightdrive', 'Neon Coast', 'a', 320, 260, 'now'], ['Glass City', 'Lumen Drift', 'b', 190, 230, '20:37'], ['Orbit Lines', 'Kova', 'c', 20, 280, '20:33'],
        ['Static Bloom', 'Neon Coast', 'd', 140, 210, '20:29'], ['Low Tide FM', 'Harbor Lights', 'e', 45, 250, '20:24']]
        .map(([title, artist, k, h1, h2, at]) => ({ key: title + '|' + artist, title, artist, cover: demoCover(k, h1, h2), at, source: 'Spotify' }));
    }
  } else if (cfg.profiles[d]) {
    const prof = cfg.profiles[d];
    t.app = { pid: 4, name: prof.name, desc: prof.name, title: '', fullscreen: false, context: 'app' };
    t.appStats = { cpu: 6.2, memGB: 3.1 }; t.appToday = 2 * 3600 + 14 * 60;
    t.drives = [{ name: 'C:', label: 'System', freeGB: 412, totalGB: 1863 }, { name: 'D:', label: 'Projects', freeGB: 1290, totalGB: 3726 }];
  } else t.view = 'home';
  demoControls(t, d);
  return t;
}

window.addEventListener('error', e => send({ cmd: 'log', msg: e.message + ' @' + e.lineno }));
