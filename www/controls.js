'use strict';
// The Controls sheet (PC, timer, paste, home, weather, notifications), the video screen and the jog strip.
// Loaded after panel.js and shares its helpers. Data comes in state.ctl; only the open tab's part is filled in.
const ctl = (what, more) => send(Object.assign({ cmd: 'ctl', do: what }, more));
const make = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };

// ---------- sheet and tabs ----------
let openTab = null;
function openControls(tab) {
  openTab = tab;
  $('ctlSheet').hidden = false;
  for (const b of document.querySelectorAll('#ctlTabs button')) setClass(b, 'on', b.dataset.tab === tab);
  for (const p of document.querySelectorAll('.ctl-pane')) p.hidden = p.dataset.pane !== tab;
  ctl('tab', { tab });
  if (last) renderControls(last);
}
function closeControls() { openTab = null; $('ctlSheet').hidden = true; ctl('tab'); }
$('ctlBtn').addEventListener('click', () => openControls('pc'));
$('ctlClose').addEventListener('click', closeControls);
$('ctlSheet').addEventListener('click', e => { if (e.target === $('ctlSheet')) closeControls(); });
$('ctlTabs').addEventListener('click', e => { const b = e.target.closest('[data-tab]'); if (b) openControls(b.dataset.tab); });
for (const [id, tab] of [['timerChip', 'timer'], ['notifChip', 'notif'], ['wx', 'weather'], ['awakeChip', 'pc']]) $(id).addEventListener('click', () => openControls(tab));

// A button that does one thing on a tap and another when held (or only when held: then a tap says so).
function holdable(b, onHold, onTap) {
  let t = null;
  const stop = () => { if (!t) return false; clearTimeout(t); t = null; b.classList.remove('holding'); return true; };
  b.addEventListener('pointerdown', () => { if (b.disabled) return; b.classList.add('holding'); t = setTimeout(() => { stop(); onHold(); }, 750); });
  b.addEventListener('pointerup', () => { if (stop()) onTap(); });
  for (const ev of ['pointercancel', 'pointerleave']) b.addEventListener(ev, stop);
}

// ---------- PC: brightness and actions ----------
const brTouched = {};
function renderPc(p) {
  const list = p.brightness.monitors, box = $('brList'), keys = list.map(m => m.id + m.name).join('|') + p.brightness.read;
  if (box.dataset.keys !== keys) {
    box.dataset.keys = keys; box.innerHTML = '';
    if (!list.length) box.appendChild(make('span', 'note', p.brightness.read ? 'No monitor here lets Windows set its brightness (DDC/CI may be off in the monitor\'s menu).' : 'Asking the monitors…'));
    for (const m of list) {
      const r = make('div', 'br-row'); r.dataset.id = m.id;
      const inp = make('input'); inp.type = 'range'; inp.min = 0; inp.max = 100; inp.setAttribute('aria-label', 'Brightness of ' + m.name);
      let t = null;
      inp.addEventListener('input', () => {
        brTouched[m.id] = Date.now(); inp.style.setProperty('--fill', inp.value + '%'); setText(r.lastChild, inp.value);
        clearTimeout(t); t = setTimeout(() => ctl('brightness', { id: m.id, value: +inp.value }), 60);
      });
      r.append(make('span', 'nm', m.name), inp, make('span', 'pc'));
      box.appendChild(r);
    }
  }
  list.forEach((m, i) => {
    const r = box.children[i], inp = r && r.querySelector('input'); if (!inp) return;
    if (Date.now() - (brTouched[m.id] || 0) > 2500 && (+inp.value !== m.value || !r.lastChild.textContent)) { inp.value = m.value; inp.style.setProperty('--fill', m.value + '%'); setText(r.lastChild, m.value); }
  });
  for (const n of ['day', 'night']) {
    const b = $(n === 'day' ? 'brDay' : 'brNight'); b.dataset.saved = p.brightness[n] ? '1' : '';
    setText(b.querySelector('small'), p.brightness[n] ? 'hold to change' : 'hold to save'); b.disabled = !list.length;
  }
  setHidden('doPicker', !p.picker);
  $('doPicker').disabled = $('doOnTop').disabled = !p.front;
  setClass('doOnTop', 'on', p.onTop && !!p.front);
  setText($('doOnTop').querySelector('small'), p.front || 'no app in front');
}
for (const [id, name] of [['brDay', 'day'], ['brNight', 'night']])
  holdable($(id), () => { ctl('savePreset', { name }); toast('Saved these levels as ' + name); },
    () => { if ($(id).dataset.saved) { ctl('preset', { name }); toast(name === 'day' ? 'Day brightness' : 'Night brightness'); } else toast('Set the sliders, then hold this button to save them', true); });
$('doAwake').addEventListener('click', () => ctl('awake'));
$('doLock').addEventListener('click', () => { closeControls(); ctl('lock'); });
$('doScreens').addEventListener('click', () => { toast('Screens off in a moment; touch or move the mouse to wake them'); ctl('screensOff'); });
holdable($('doSleep'), () => { closeControls(); toast('Going to sleep…'); ctl('sleep'); }, () => toast('Hold the button to put the PC to sleep', true));
$('doSnip').addEventListener('click', () => { closeControls(); ctl('snip'); });
$('doPicker').addEventListener('click', () => { closeControls(); ctl('picker'); toast('Pick a colour with the mouse on your main screen'); });
$('doOnTop').addEventListener('click', () => ctl('onTop'));

// ---------- timer and stopwatch: the app keeps the time, the page counts smoothly in between ----------
let tm = null;
const clockText = ms => { const s = Math.max(0, Math.ceil(ms / 1000)), h = Math.floor(s / 3600); return (h ? h + ':' + String(Math.floor(s % 3600 / 60)).padStart(2, '0') : Math.floor(s / 60)) + ':' + String(s % 60).padStart(2, '0'); };
function setTimerState(t) { tm = Object.assign({ at: performance.now() }, t); paintTimer(); }
function paintTimer() {
  if (!tm) return;
  const gone = performance.now() - tm.at, left = tm.active && !tm.paused ? Math.max(0, tm.leftMs - gone) : tm.leftMs, watch = tm.watchMs + (tm.watchRunning ? gone : 0);
  setHidden('timerChip', !tm.active && !tm.watchRunning);
  setClass('timerChip', 'paused', tm.active && tm.paused);
  if (tm.active) setText('timerChip', clockText(left)); else if (tm.watchRunning) setText('timerChip', clockText(watch - 999));
  setHidden('ring', !tm.ringing);
  if (openTab !== 'timer') return;
  setText('tmBig', tm.active ? clockText(left) : '0:00');
  setScale('tmBar', tm.active && tm.totalMs ? left / tm.totalMs : 0, 'X');
  $('tmPause').disabled = $('tmCancel').disabled = !tm.active;
  setText('tmPause', tm.paused ? 'Resume' : 'Pause');
  setText('swBig', clockText(watch - 999)); setText('swGo', tm.watchRunning ? 'Stop' : 'Start');
  $('swReset').disabled = !tm.watchMs;
}
setInterval(() => { if (tm && ((tm.active && !tm.paused) || tm.watchRunning)) paintTimer(); }, 250);
for (const m of [1, 3, 5, 10, 15, 20, 30, 45, 60]) { const b = make('button', 'btn', m + ' min'); b.addEventListener('click', () => ctl('timer', { sec: m * 60 })); $('tmPresets').appendChild(b); }
$('tmLess').addEventListener('click', () => ctl('timerAdd', { sec: -60 }));
$('tmMore').addEventListener('click', () => ctl('timerAdd', { sec: 60 }));
$('tmPause').addEventListener('click', () => ctl('timerPause'));
$('tmCancel').addEventListener('click', () => ctl('timerCancel'));
$('swGo').addEventListener('click', () => ctl('watch'));
$('swReset').addEventListener('click', () => ctl('watchReset'));
$('ringStop').addEventListener('click', () => { $('ring').hidden = true; ctl('timerCancel'); });
$('ringMore').addEventListener('click', () => { $('ring').hidden = true; ctl('timer', { sec: 300 }); });

// ---------- paste: snippets and copied texts ----------
let builtSnippets = null;
function renderPaste(p) {
  setText('pasteTo', p.front ? 'goes into ' + p.front : p.why || 'no app in front');
  setClass('pasteBody', 'locked', !p.front);
  const sn = cfg.snippets || [], key = JSON.stringify(sn);
  if (builtSnippets !== key) {
    builtSnippets = key; const box = $('snipList'); box.innerHTML = '';
    if (!sn.length) box.appendChild(make('span', 'note', 'None yet. Add your own under "snippets" in config.json (tray icon > Open config.json).'));
    sn.forEach((s, i) => {
      const b = make('button', 'item'); b.append(make('b', '', s.label || s.text), make('span', '', s.label ? s.text : ''));
      b.addEventListener('click', () => paste(b, () => ctl('snippet', { index: i }))); box.appendChild(b);
    });
  }
  setHidden('clipCol', !p.history);
  const box = $('clipList'), ck = JSON.stringify(p.items);
  if (box.dataset.key === ck) return;
  box.dataset.key = ck; box.innerHTML = '';
  if (!p.items.length) box.appendChild(make('span', 'note', 'Text you copy shows up here. It stays in memory only and is gone when TouchPanel closes.'));
  for (const c of p.items) {
    const r = make('div', 'item-row'), b = make('button', 'item'), x = make('button', 'x', '✕'); x.setAttribute('aria-label', 'Forget this text');
    b.append(make('span', 'clip', c.secret ? '•'.repeat(Math.min(16, c.length)) + '  looks like a password' : c.text), make('small', '', c.at));
    b.addEventListener('click', () => paste(b, () => ctl('clip', { id: c.id }))); x.addEventListener('click', () => ctl('clipRemove', { id: c.id }));
    r.append(b, x); box.appendChild(r);
  }
}
function paste(b, act) {
  const p = last && last.ctl && last.ctl.paste;
  if (!p || !p.front) { toast((p && p.why) || 'No app in front', true); return; }
  act(); b.classList.add('flash'); setTimeout(() => b.classList.remove('flash'), 220); toast('→  ' + p.front);
}
$('clipClear').addEventListener('click', () => ctl('clipClear'));

// ---------- Home Assistant ----------
const KIND = { light: ['💡', 'Lights'], switch: ['🔌', 'Switches'], fan: ['🌀', 'Fans'], input_boolean: ['🔘', 'Switches'], scene: ['🎬', 'Scenes'], script: ['▶️', 'Scripts'] };
function renderHomeTab(h) {
  setHidden('haSetup', h.configured);
  setText('haNote', h.error || (h.configured && !h.entities ? 'Asking Home Assistant…' : h.configured && !h.entities.length ? 'No lights or scenes found.' : ''));
  setClass('haNote', 'bad', !!h.error);
  const list = h.entities || [], box = $('haList'), key = list.map(e => e.id + e.name).join('|');
  if (box.dataset.key !== key) {
    box.dataset.key = key; box.innerHTML = ''; let title = null, grid = null;
    for (const e of list) {
      const [icon, group] = KIND[e.kind];
      if (group !== title) { title = group; box.appendChild(make('div', 'sec-title', group)); grid = make('div', 'ha-grid'); box.appendChild(grid); }
      const b = make('button', 'act'); b.dataset.id = e.id; b.append(make('span', 'ico', icon), make('span', '', e.name));
      b.addEventListener('click', () => { ctl('homeTap', { id: e.id }); b.classList.add('flash'); setTimeout(() => b.classList.remove('flash'), 260); });
      grid.appendChild(b);
    }
  }
  const by = Object.fromEntries(list.map(e => [e.id, e]));
  for (const b of box.querySelectorAll('.act')) { const e = by[b.dataset.id]; setClass(b, 'on', e.on); b.disabled = e.off; }
}
$('haSetupBtn').addEventListener('click', () => { ctl('homeSetup'); toast('Opened on your main screen'); });

// ---------- weather ----------
function renderWeatherLine(w) {
  setHidden('wx', !w); setHidden('idleWx', !w);
  if (!w) return;
  const text = w.icon + ' ' + w.temp + '°  ' + w.text;
  setText('wx', text); setText('idleWx', text + '   ' + w.min + '° to ' + w.max + '°');
}
function renderForecast(f) {
  setText('wxPlace', f ? f.place || 'Forecast' : 'Waiting for the forecast…');
  const key = JSON.stringify(f); if ($('wxHours').dataset.key === key) return;
  $('wxHours').dataset.key = key; $('wxHours').innerHTML = ''; $('wxDays').innerHTML = '';
  if (!f) return;
  for (const h of f.hours) { const d = make('div', 'wx-h'); d.append(make('span', 'label', h.h), make('span', 'ico', h.icon), make('b', '', h.temp + '°'), make('small', '', h.rain >= 10 ? h.rain + ' %' : '')); $('wxHours').appendChild(d); }
  for (const x of f.days) { const d = make('div', 'wx-d'); d.append(make('span', '', x.day), make('span', 'ico', x.icon), make('span', 'note', x.text), make('b', '', x.max + '°'), make('span', 'lo', x.min + '°')); $('wxDays').appendChild(d); }
}

// ---------- notifications ----------
function renderNotifs(n) {
  const box = $('ntList'), key = JSON.stringify(n); if (box.dataset.key === key) return;
  box.dataset.key = key; box.innerHTML = '';
  if (n.problem || !n.items.length) box.appendChild(make('span', 'note', n.problem || 'No notifications.'));
  for (const i of n.items) {
    const r = make('div', 'item-row'), t = make('div', 'item nt'), x = make('button', 'x', '✕'); x.setAttribute('aria-label', 'Dismiss');
    const h = make('div', 'nt-h'); h.append(make('span', 'label', i.app), make('small', '', i.at));
    t.append(h, make('b', '', i.title), make('span', '', i.text));
    x.addEventListener('click', () => { r.remove(); ctl('notifDismiss', { id: i.id }); if (!box.querySelector('.item-row')) closeControls(); }); r.dataset.id = i.id; r.append(t, x); box.appendChild(r);
  }
  $('ntClear').disabled = !n.items.length;
}
$('ntClear').addEventListener('click', () => { $('ntClear').disabled = true; ctl('notifClear', { ids: [...document.querySelectorAll('#ntList .item-row')].map(r => +r.dataset.id) }); });
// The app's answer, after it has looked whether Windows really removed them.
function notifsCleared(left) {
  $('ntClear').disabled = false;
  if (left) { toast(`Windows kept ${left} of them`, true); return; }
  if (openTab === 'notif') closeControls();
  toast('Notifications cleared');
}

// ---------- video ----------
let builtVideo = null, vSeeking = false, vHold = null;
const vBar = $('vSeek'), vFrac = e => { const r = vBar.getBoundingClientRect(); return Math.max(0, Math.min(1, (e.clientX - r.left) / r.width)); };
const vShow = f => { setScale('vProg', f, 'X'); $('vKnob').style.transform = 'translateX(' + (-(1 - f) * 100).toFixed(2) + '%)'; };
vBar.addEventListener('pointerdown', e => { vSeeking = true; vBar.setPointerCapture(e.pointerId); vShow(vFrac(e)); });
vBar.addEventListener('pointermove', e => { if (vSeeking) vShow(vFrac(e)); });
vBar.addEventListener('pointercancel', () => { vSeeking = false; });
vBar.addEventListener('pointerup', e => {
  if (!vSeeking) return; vSeeking = false;
  const m = last && last.media; if (!m || !m.front || !m.canSeek) return;
  const sec = vFrac(e) * m.duration; send({ cmd: 'media', action: 'seek', value: sec }); vHold = { sec, until: Date.now() + 2500 };
});
for (const [id, action] of [['vBack', 'back'], ['vPlay', 'play'], ['vFwd', 'forward']]) $(id).addEventListener('click', () => { vHold = null; send({ cmd: 'video', action }); });

function renderVideo(s, prof) {
  // the player's own title and position when Windows knows them; else the window title and the player's keys
  const m = s.media && s.media.front ? s.media : null, keys = prof.video || {};
  if (builtVideo !== prof.id) { buildSections($('vDeck'), prof.sections, prof.id); builtVideo = prof.id; }
  setText('vApp', prof.name + (m ? (m.playing ? ' · playing' : ' · paused') : ''));
  setText('vTitle', m && m.title || ((s.app && s.app.title) || prof.name).replace(/\s[-–—]\s(YouTube|Mozilla Firefox|Google Chrome|Netflix|PotPlayer|mpv).*$/i, ''));
  setText('vArtist', m ? m.artist || '' : '');
  setSrc('vArt', m && m.thumb || null);
  const seek = !!(m && m.canSeek), step = seek ? 10 : keys.step || 10;
  setHidden('vProgress', !seek);
  if (seek) {
    const pos = vHold && Date.now() < vHold.until ? vHold.sec : m.position;
    if (!vSeeking) vShow(m.duration ? Math.min(1, pos / m.duration) : 0);
    setText('vPos', mmss(pos)); setText('vDur', '-' + mmss(m.duration - pos));
  }
  setText('vPlay', m ? (m.playing ? '⏸' : '▶') : '⏯'); setText('vBackN', '−' + step); setText('vFwdN', '+' + step);
  $('vPlay').disabled = !m && !(keys.play && s.keysLive);
  $('vBack').disabled = $('vFwd').disabled = !seek && !(keys.back && s.keysLive);
  setClass('vDeck', 'locked', !s.keysLive);
  setText('vNote', s.keysLive ? prof.note || '' : s.keysWhy || '');
}

// ---------- players: which one the media buttons control ----------
function renderPlayers(m) {
  const list = m && m.players && m.players.length > 1 ? m.players : [], key = JSON.stringify(list) + (m && m.app);
  for (const id of ['muPlayers', 'homePlayers']) {
    const box = $(id); if (box.dataset.key === key) continue;
    box.dataset.key = key; box.innerHTML = '';
    for (const p of list) { const b = make('button', 'chip pick' + (p.app === m.app ? ' on' : ''), p.source + (p.playing ? ' ♪' : '')); b.addEventListener('click', () => send({ cmd: 'player', app: p.app })); box.appendChild(b); }
  }
  setHidden('muSource', list.length > 0);
}

// ---------- jog strip: drag to step through frames; the faster the drag, the more frames per centimetre ----------
const jog = $('jog');
let jogX = null, jogT = 0, jogAcc = 0, jogOut = 0, jogSum = 0, jogTimer = null, jogShift = 0;
function jogFlush() { jogTimer = null; if (jogOut) { send({ cmd: 'jog', profile: last.profile, frames: jogOut }); jogOut = 0; } }
jog.addEventListener('pointerdown', e => {
  if (!last || !last.keysLive) { toast((last && last.keysWhy) || 'Not in front', true); return; }
  jog.setPointerCapture(e.pointerId); jogX = e.clientX; jogT = e.timeStamp; jogAcc = jogSum = 0; setClass(jog, 'drag', true); setText('jogN', '0');
});
jog.addEventListener('pointermove', e => {
  if (jogX == null) return;
  const dx = e.clientX - jogX, speed = Math.abs(dx) / Math.max(1, e.timeStamp - jogT);
  jogX = e.clientX; jogT = e.timeStamp;
  jogAcc += dx / 12 * (1 + Math.min(4, speed * 1.6));
  const n = Math.trunc(jogAcc); jogShift = (jogShift + dx) % 60; $('jogTicks').style.transform = 'translateX(' + jogShift.toFixed(1) + 'px)';
  if (!n) return;
  jogAcc -= n; jogOut += n; jogSum += n; setText('jogN', (jogSum > 0 ? '+' : '') + jogSum);
  if (!jogTimer) jogTimer = setTimeout(jogFlush, 40);
});
for (const ev of ['pointerup', 'pointercancel']) jog.addEventListener(ev, () => { if (jogX == null) return; jogX = null; setClass(jog, 'drag', false); setText('jogN', 'drag'); });

// ---------- every update ----------
function renderControls(s, view, prof) {
  const c = s.ctl; if (!c) return;
  if (view) {
    if (view === 'video' && prof) renderVideo(s, prof);
    setHidden(jog, !(prof && prof.jog)); setClass(jog, 'locked', !s.keysLive);
    renderPlayers(s.media);
  }
  setTimerState(c.timer);
  renderWeatherLine(c.weather);
  setHidden('awakeChip', !c.awake); setClass('doAwake', 'on', c.awake);
  setHidden('notifChip', !c.notif); if (c.notif) setText('notifChip', c.notif + ' new');
  for (const b of document.querySelectorAll('#ctlTabs button')) setHidden(b, (b.dataset.tab === 'weather' && !c.weatherOn) || (b.dataset.tab === 'notif' && c.notif == null));
  if (!openTab) return;
  if (openTab === 'pc' && c.pc) renderPc(c.pc);
  if (openTab === 'paste' && c.paste) renderPaste(c.paste);
  if (openTab === 'home' && c.home) renderHomeTab(c.home);
  if (openTab === 'weather') renderForecast(c.forecast);
  if (openTab === 'notif' && c.notifs) renderNotifs(c.notifs);
}

// ---------- demo mode: sample data for the screenshots ----------
function demoControls(t, d) {
  t.ctl = {
    awake: d === 'pc', weatherOn: true, notif: 2, weather: { temp: 7, text: 'Partly cloudy', icon: '⛅', min: 2, max: 9 },
    timer: { active: d === 'timer', paused: false, ringing: false, leftMs: 754000, totalMs: 1200000, watchMs: 0, watchRunning: false },
    pc: { brightness: { read: true, day: true, night: true, monitors: [{ id: 'a', name: 'Main monitor', value: 80 }, { id: 'b', name: 'Second monitor', value: 45 }, { id: 'c', name: 'Touchscreen', value: 60 }] }, picker: true, onTop: false, front: 'Photoshop' },
    paste: { front: 'Mail', history: true, items: [{ id: 1, at: '14:32', text: 'https://github.com/mvpetev/TouchPanel', length: 38 }, { id: 2, at: '14:20', secret: true, length: 18 }, { id: 3, at: '13:58', text: 'Order 20451, two boxes, Thursday morning', length: 40 }] },
    home: { configured: true, entities: [['light', 'Desk lamp', 1], ['light', 'Ceiling', 0], ['light', 'Shelf strip', 1], ['light', 'Hallway', 0], ['scene', 'Movie night'], ['scene', 'Focus'], ['scene', 'Good night']].map(([kind, name, on], i) => ({ id: kind + '.' + i, kind, name, on: !!on, off: false })) },
    forecast: { place: 'London', hours: [7, 8, 9, 9, 8, 7, 6, 5, 5, 4, 3, 3].map((temp, i) => ({ h: String((13 + i) % 24).padStart(2, '0') + ':00', temp, rain: i > 5 && i < 9 ? 40 : 0, icon: i > 5 && i < 9 ? '🌧️' : i > 4 ? '☁️' : '⛅' })),
      days: [['Today', '⛅', 'Partly cloudy', 9, 2], ['Wednesday', '🌧️', 'Rain', 8, 4], ['Thursday', '☁️', 'Overcast', 7, 3], ['Friday', '☀️', 'Clear', 6, -1], ['Saturday', '🌤️', 'Mostly clear', 7, 0], ['Sunday', '🌦️', 'Showers', 9, 5]].map(([day, icon, text, max, min]) => ({ day, icon, text, max, min })) },
    notifs: { items: [{ id: 1, app: 'Calendar', title: 'Studio call', text: '15:00 to 15:30', at: '14:45' }, { id: 2, app: 'Mail', title: 'Neon Coast', text: 'The new mixes are up, have a listen when you can.', at: '14:31' }] },
  };
  if (openTab === 'paste') cfg.snippets = [{ label: 'Thanks', text: 'Thank you, got it!' }, { label: 'Back later', text: 'I\'ll get back to you this afternoon.' }, { label: 'Date', text: '{date}' }];
  if (t.media) t.media.players = [{ app: 'Spotify.exe', source: 'Spotify', playing: true }, { app: 'firefox', source: 'Firefox', playing: false }];
  if (t.view === 'video') { t.app.title = 'Building a desk from scratch'; t.media = Object.assign({}, t.media, { front: true, title: 'Building a desk from scratch', artist: 'Workshop Notes', players: [], thumb: demoHero(), thumbKey: 'demo-v', duration: 1260, position: 512 }); }
}
