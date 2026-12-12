#!/usr/bin/env node
// Driver for CoinMonsterMaui.Net on Windows: launches the unpackaged WinUI/Blazor-WebView2 app with the WebView2
// DevTools port open and drives the page over the Chrome DevTools Protocol (CDP). One command per invocation;
// state between invocations is just the PID file and the CDP port. Node >= 22 (global fetch + WebSocket), no deps.
//
//   node driver.mjs <command> [args]      - see `node driver.mjs help`
import { spawn, spawnSync } from 'node:child_process';
import { copyFileSync, existsSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { createConnection } from 'node:net';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const PORT = Number(process.env.CMM_CDP_PORT ?? 9333);
const UNIT = resolve(dirname(fileURLToPath(import.meta.url)), '../../..');
const DEFAULT_EXE = join(UNIT, 'bin/Debug/net10.0-windows10.0.22621.0/win-x64/CoinMonsterMaui.Net.exe');
const STATE_DIR = join(tmpdir(), 'coinmonster-driver');
const PID_FILE = join(STATE_DIR, 'pid');
const SETTINGS = join(process.env.APPDATA ?? '', 'CoinMonsterMaui.Net', 'AppSettings.json');
const SETTINGS_BACKUP = join(STATE_DIR, 'AppSettings.backup.json');

const sleep = ms => new Promise(r => setTimeout(r, ms));
const fail = msg => { console.error(msg); process.exit(1); };

// ---------------------------------------------------------------- process helpers

function readPid() {
  return existsSync(PID_FILE) ? Number(readFileSync(PID_FILE, 'utf8').trim()) : null;
}

function isAlive(pid) {
  if (!pid) return false;
  try { process.kill(pid, 0); return true; } catch { return false; }
}

/** Every running CoinMonsterMaui.Net.exe, including one started from Visual Studio. */
function runningInstances() {
  const r = spawnSync('tasklist', ['/FI', 'IMAGENAME eq CoinMonsterMaui.Net.exe', '/FO', 'CSV', '/NH'], { encoding: 'utf8' });
  return (r.stdout ?? '').split(/\r?\n/).filter(l => l.startsWith('"CoinMonsterMaui.Net.exe"')).map(l => Number(l.split('","')[1]));
}

// ---------------------------------------------------------------- CDP

async function pageTarget() {
  const res = await fetch(`http://localhost:${PORT}/json`);
  const pages = await res.json();
  const page = pages.find(p => p.type === 'page');
  if (!page) throw new Error('no page target yet');
  return page;
}

async function withCdp(fn) {
  const page = await pageTarget();
  const ws = new WebSocket(page.webSocketDebuggerUrl);
  const pending = new Map();
  let id = 0;
  ws.onmessage = e => {
    const msg = JSON.parse(e.data);
    if (msg.id && pending.has(msg.id)) { pending.get(msg.id)(msg); pending.delete(msg.id); }
  };
  await new Promise((r, j) => { ws.onopen = r; ws.onerror = j; });
  const send = (method, params = {}) => new Promise(r => { const i = ++id; pending.set(i, r); ws.send(JSON.stringify({ id: i, method, params })); });
  try { return await fn(send); } finally { ws.close(); }
}

async function evaluate(expression) {
  const res = await withCdp(send => send('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true }));
  if (res.result?.exceptionDetails) throw new Error(res.result.exceptionDetails.exception?.description ?? JSON.stringify(res.result.exceptionDetails));
  return res.result?.result?.value;
}

/** True while TradingChartPage shows a loading overlay/badge inside its chart container ("Lade BTCUSDT...",
 *  "Lade ältere Daten..."). The app-wide status bar ("Lade TradingView-Indikator ...") is outside and ignored. */
const IS_LOADING = `[...document.querySelectorAll('[id^="tcp-chart-"] span')].some(s => /^Lade .*\\.\\.\\.$/.test(s.innerText.trim()))`;
const IS_READY = `!!document.querySelector('[id^="tcp-chart-"] canvas') && !!document.querySelector('input')?.value && !(${IS_LOADING})`;

/** Watchlist and candles both come from the CryptoManager.Net server (AppSettings.ServerUrl). Without it the
 *  app starts fine but stays empty ("Kein Symbol ausgewählt") - fail fast instead of waiting for a chart. */
const NO_SYMBOL = `document.body.innerText.includes('Kein Symbol ausgewählt') && !document.querySelector('input')?.value`;

async function waitFor(expression, timeoutMs, what) {
  const t0 = Date.now();
  for (;;) {
    try { if (await evaluate(expression)) return Date.now() - t0; } catch { /* page not there yet */ }
    if (Date.now() - t0 > 15_000) {
      try { if (await evaluate(NO_SYMBOL)) fail(`no symbol/watchlist after 15 s - is the server at ${serverUrl()} running? (node driver.mjs server)`); } catch { }
    }
    if (Date.now() - t0 > timeoutMs) fail(`timeout after ${timeoutMs} ms waiting for ${what}`);
    await sleep(500);
  }
}

function serverUrl() {
  try { return readSettings().ServerUrl; } catch { return '(AppSettings.json unreadable)'; }
}

/** Plain TCP connect - Node's fetch would reject the ASP.NET dev certificate that Windows itself trusts. */
function canConnect(url, timeoutMs = 3000) {
  const u = new URL(url);
  const port = Number(u.port || (u.protocol === 'https:' ? 443 : 80));
  return new Promise(r => {
    const s = createConnection({ host: u.hostname, port });
    const done = ok => { s.destroy(); r(ok); };
    s.setTimeout(timeoutMs, () => done(false));
    s.once('connect', () => done(true));
    s.once('error', () => done(false));
  });
}

// ---------------------------------------------------------------- page scripts

const CLICK_TEXT = text => `(() => {
  const wanted = ${JSON.stringify(text)}.trim().toLowerCase();
  const all = [...document.querySelectorAll('button, a, [role=button], div, span, p')].filter(e => e.offsetParent !== null && e.innerText);
  const norm = e => e.innerText.trim().toLowerCase();
  const pick = list => list.sort((a, b) => a.innerText.length - b.innerText.length)[0];
  const el = pick(all.filter(e => e.matches('button, a, [role=button]') && norm(e) === wanted))
          ?? pick(all.filter(e => norm(e) === wanted))
          ?? pick(all.filter(e => norm(e).startsWith(wanted)));
  if (!el) return null;
  (el.closest('button, a, [role=button]') ?? el).click();
  return el.innerText.trim();
})()`;

// The bridge's storedReferencesMap is never cleaned up: after navigating between pages it still holds the time
// scale and panes of DISPOSED charts (seen live: Home's 15m chart reported while /bots showed 4h). The current chart
// is the one stored last; panes count only while their element is still in the DOM.
const LIVE_CHART = `
  const map = window.lightweightChartsBlazor?.storedReferencesMap;
  const all = map ? [...map.values()].filter(Boolean) : [];
  const timeScale = all.filter(o => typeof o.getVisibleLogicalRange === 'function').at(-1) ?? null;
  const panes = all.filter(o => typeof o.getSeries === 'function' && o.getHTMLElement?.()?.isConnected !== false);`;

const CHART_STATE = `(() => {
  ${LIVE_CHART}
  if (!timeScale) return 'chart not initialized (no time scale in lightweightChartsBlazor.storedReferencesMap)';
  const fmt = t => (typeof t === 'number' ? new Date(t * 1000).toISOString().slice(0, 16) + 'Z' : JSON.stringify(t));
  const lr = timeScale.getVisibleLogicalRange(), vr = timeScale.getVisibleRange();
  const out = {
    symbol: document.querySelector('input')?.value,
    timeScale: { logical: lr && [Math.round(lr.from), Math.round(lr.to)], visible: vr && [fmt(vr.from), fmt(vr.to)] },
    series: []
  };
  const seen = new Set(), entries = [];
  for (const obj of panes) {
    let pane = '?'; try { pane = obj.paneIndex(); } catch { }
    for (const s of obj.getSeries()) {
      if (seen.has(s)) continue;
      seen.add(s);
      entries.push([pane, s]);
    }
  }
  // Time points that are no candle widen the shared time axis there ("candles far apart") - counted per series.
  const candles = entries.find(([, s]) => s.seriesType() === 'Candlestick');
  const candleTimes = new Set(candles ? candles[1].data().map(p => p.time) : []);
  for (const [pane, s] of entries) {
    const d = s.data();
    const foreign = s.seriesType() === 'Candlestick' ? 0 : d.filter(p => !candleTimes.has(p.time)).length;
    out.series.push(\`pane \${pane} \${s.seriesType()} visible=\${s.options().visible} n=\${d.length}\` + (d.length ? \` \${fmt(d[0].time)} .. \${fmt(d[d.length - 1].time)}\` : '') + (foreign ? \` foreign=\${foreign}\` : ''));
  }
  return out;
})()`;

// Patches the time-scale and candlestick-series INSTANCES (Blazor caches the bridge function, so wrapping
// window.lightweightChartsBlazor.lightweightChartsInvoke catches nothing).
const TRACE_START = `(() => {
  window.__cmmTrace = [];
  ${LIVE_CHART}
  const fmt = t => (typeof t === 'number' ? new Date(t * 1000).toISOString().slice(5, 16) : JSON.stringify(t));
  const log = s => window.__cmmTrace.push(Math.round(performance.now()) + ' ' + s);
  let patched = 0;
  for (const obj of [timeScale, ...panes].filter(Boolean)) {
    if (typeof obj.getVisibleLogicalRange === 'function' && !obj.__cmmTraced) {
      const ts = obj, svr = ts.setVisibleRange.bind(ts), svlr = ts.setVisibleLogicalRange.bind(ts), gvr = ts.getVisibleRange.bind(ts);
      ts.setVisibleRange = r => { const x = svr(r); log('setVisibleRange ' + fmt(r.from) + '..' + fmt(r.to) + ' -> logical ' + JSON.stringify(ts.getVisibleLogicalRange())); return x; };
      ts.setVisibleLogicalRange = r => { const x = svlr(r); log('setVisibleLogicalRange ' + JSON.stringify(r) + ' -> ' + JSON.stringify(ts.getVisibleLogicalRange())); return x; };
      ts.getVisibleRange = () => { const r = gvr(); log('getVisibleRange = ' + (r ? fmt(r.from) + '..' + fmt(r.to) : null)); return r; };
      ts.subscribeVisibleLogicalRangeChange(r => log('rangeChanged ' + JSON.stringify(r && [Math.round(r.from), Math.round(r.to)])));
      ts.__cmmTraced = true; patched++;
    }
    if (typeof obj.getSeries === 'function') {
      for (const s of obj.getSeries()) {
        if (s.seriesType() !== 'Candlestick' || s.__cmmTraced) continue;
        const sd = s.setData.bind(s);
        s.setData = d => { const x = sd(d); log('candles.setData n=' + d.length + (d.length ? ' ' + fmt(d[0].time) + '..' + fmt(d[d.length - 1].time) : '')); return x; };
        s.__cmmTraced = true; patched++;
      }
    }
  }
  return 'trace on (' + patched + ' objects patched, log cleared)';
})()`;

// ---------------------------------------------------------------- settings helpers

function readSettings() {
  return JSON.parse(readFileSync(SETTINGS, 'utf8').replace(/^﻿/, ''));
}

function refuseWhileRunning(action) {
  const running = runningInstances();
  if (running.length) fail(`${action}: CoinMonsterMaui.Net is running (pid ${running.join(', ')}) - it rewrites AppSettings.json itself. Quit it first.`);
}

// ---------------------------------------------------------------- commands

const commands = {
  async server() {
    const url = serverUrl();
    const ok = await canConnect(url);
    console.log(`${url}: ${ok ? 'reachable' : 'NOT reachable'}`);
    if (!ok) process.exit(1);
  },

  async launch(exe = DEFAULT_EXE) {
    if (!existsSync(exe)) fail(`exe not found: ${exe} - build first (see SKILL.md)`);
    if (!(await canConnect(serverUrl()))) fail(`server ${serverUrl()} not reachable - the app would start empty. Ask the user to start it (never start a server runtime yourself: it can trade on real accounts).`);
    const running = runningInstances();
    if (running.length) fail(`already running (pid ${running.join(', ')}) - quit it first (another instance would share AppSettings.json and lock the build output)`);
    mkdirSync(STATE_DIR, { recursive: true });
    let child;
    try {
      child = spawn(exe, [], {
        cwd: dirname(exe),
        env: { ...process.env, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: `--remote-debugging-port=${PORT}` },
        detached: true,
        stdio: 'ignore',
      });
    } catch (e) {
      // Seen live: Smart App Control blocked a freshly built (unsigned) exe - Node only reports "spawn UNKNOWN".
      if (e.code === 'UNKNOWN') fail(`spawn UNKNOWN - most likely Windows Application Control / Smart App Control blocked ${exe} (Event Viewer: Microsoft-Windows-CodeIntegrity/Operational, IDs 3033/3077). Don't work around it - tell the user.`);
      throw e;
    }
    child.unref();
    writeFileSync(PID_FILE, String(child.pid));
    console.log(`launched pid ${child.pid}, CDP port ${PORT}`);
    const ms = await waitFor(IS_READY, 120_000, 'chart ready');
    console.log(`ready after ${ms} ms: ${await evaluate(`document.querySelector('input').value`)}`);
  },

  async 'wait-idle'(timeoutMs = '60000') {
    const ms = await waitFor(IS_READY, Number(timeoutMs), 'chart idle');
    console.log(`idle after ${ms} ms`);
  },

  async ss(file = join(STATE_DIR, 'shots', `shot-${Date.now()}.png`)) {
    const res = await withCdp(send => send('Page.captureScreenshot', { format: 'png' }));
    mkdirSync(dirname(resolve(file)), { recursive: true });
    writeFileSync(file, Buffer.from(res.result.data, 'base64'));
    console.log(resolve(file));
  },

  /** Screenshot as if the window were w×h CSS px (device scale 1), optionally cut to one element (CSS selector) - for
   *  documentation images. The native window stays as it is: the override only lives in this one CDP session (every
   *  driver command opens its own), so the page snaps back to the window afterwards. "0 0" keeps the window's size
   *  (only the cut) - the chart's zoom survives that; a resize resets it. */
  async 'ss-at'(w, h, file, selector) {
    if (!w || !h || !file) fail('usage: ss-at <width|0> <height|0> <file.png> [css selector]');
    const resize = Number(w) > 0 && Number(h) > 0;
    const res = await withCdp(async send => {
      if (resize) await send('Emulation.setDeviceMetricsOverride', { width: Number(w), height: Number(h), deviceScaleFactor: 1, mobile: false });
      try {
        if (resize) await sleep(1500); // Blazor/MudBlazor and the chart re-layout on the resize
        let clip;
        if (selector) {
          const rect = await send('Runtime.evaluate', {
            expression: `(() => { const r = document.querySelector(${JSON.stringify(selector)})?.getBoundingClientRect(); return r ? [r.x, r.y, r.width, r.height, devicePixelRatio] : null; })()`,
            returnByValue: true,
          });
          const box = rect.result?.result?.value;
          if (!box) throw new Error(`no element for selector ${selector}`);
          // At the window's size the cut keeps its device pixels (sharp on a scaled display).
          clip = { x: Math.max(0, box[0]), y: Math.max(0, box[1]), width: box[2], height: box[3], scale: resize ? 1 : box[4] };
        }
        return await send('Page.captureScreenshot', clip ? { format: 'png', clip } : { format: 'png' });
      } finally {
        if (resize) await send('Emulation.clearDeviceMetricsOverride');
      }
    });
    mkdirSync(dirname(resolve(file)), { recursive: true });
    writeFileSync(file, Buffer.from(res.result.data, 'base64'));
    console.log(resolve(file));
  },

  async eval(expression) {
    if (!expression) fail('usage: eval "<js expression>"');
    console.log(JSON.stringify(await evaluate(expression), null, 2));
  },

  async click(...words) {
    const text = words.join(' ');
    const clicked = await evaluate(CLICK_TEXT(text));
    if (!clicked) fail(`nothing visible with text "${text}"`);
    console.log(`clicked: ${clicked}`);
  },

  async symbol(name) {
    if (!name) fail('usage: symbol <watchlist name, e.g. ETHUSDT>');
    const clicked = await evaluate(`(() => { const el = [...document.querySelectorAll('*')].find(e => e.children.length === 0 && e.textContent.trim() === ${JSON.stringify(name)}); if (!el) return false; el.click(); return true; })()`);
    if (!clicked) fail(`"${name}" not found in the watchlist (collapsed? filtered?)`);
    await waitFor(`document.querySelector('input')?.value === ${JSON.stringify(name)} && (${IS_READY})`, 60_000, `${name} loaded`);
    console.log(`symbol ${name}`);
  },

  async interval(label) {
    if (!label) fail('usage: interval <1M|5M|15M|1H|4H|1D>');
    const clicked = await evaluate(`(() => { const b = [...document.querySelectorAll('button')].find(x => x.innerText.trim().toUpperCase() === ${JSON.stringify(label.toUpperCase())}); if (!b) return false; b.click(); return true; })()`);
    if (!clicked) fail(`no toolbar button "${label}"`);
    await sleep(300);
    await waitFor(IS_READY, 60_000, `interval ${label} loaded`);
    console.log(`interval ${label}`);
  },

  /** Types into the focused element like a user (CDP Input.insertText) - focus/select it first via eval or click.
   *  MudBlazor inputs only see real input events, setting .value from JS does nothing. */
  async type(...words) {
    const text = words.join(' ');
    await withCdp(send => send('Input.insertText', { text }));
    console.log(`typed: ${text}`);
  },

  /** Presses a key on the focused element: Enter, Tab, Escape, Backspace, ArrowDown, ArrowUp. */
  async press(key = 'Enter') {
    const codes = { Enter: 13, Tab: 9, Escape: 27, Backspace: 8, ArrowDown: 40, ArrowUp: 38 };
    if (!codes[key]) fail(`unknown key "${key}" - one of ${Object.keys(codes).join(', ')}`);
    await withCdp(async send => {
      for (const type of ['keyDown', 'keyUp']) {
        await send('Input.dispatchKeyEvent', { type, key, code: key, windowsVirtualKeyCode: codes[key], text: key === 'Enter' ? '\r' : undefined });
      }
    });
    console.log(`pressed: ${key}`);
  },

  /** Drag across the chart in CSS pixels - dragging right pans into the past (triggers history loading at the edge). */
  async drag(x1, y1, x2, y2, steps = '10') {
    const [ax, ay, bx, by, n] = [x1, y1, x2, y2, steps].map(Number);
    if ([ax, ay, bx, by].some(Number.isNaN)) fail('usage: drag <x1> <y1> <x2> <y2> [steps]  (CSS pixels)');
    await withCdp(async send => {
      await send('Input.dispatchMouseEvent', { type: 'mousePressed', x: ax, y: ay, button: 'left', clickCount: 1 });
      for (let i = 1; i <= n; i++) {
        await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x: ax + (bx - ax) * i / n, y: ay + (by - ay) * i / n, button: 'left', buttons: 1 });
        await sleep(16);
      }
      await send('Input.dispatchMouseEvent', { type: 'mouseReleased', x: bx, y: by, button: 'left', clickCount: 1 });
    });
    console.log(`dragged ${ax},${ay} -> ${bx},${by}`);
  },

  /** Real right click (CDP mouse events, button "right") at CSS pixels - opens the chart's candle context menu. */
  async rclick(x, y) {
    const [px, py] = [x, y].map(Number);
    if ([px, py].some(Number.isNaN)) fail('usage: rclick <x> <y>  (CSS pixels)');
    await withCdp(async send => {
      await send('Input.dispatchMouseEvent', { type: 'mouseMoved', x: px, y: py });
      await send('Input.dispatchMouseEvent', { type: 'mousePressed', x: px, y: py, button: 'right', buttons: 2, clickCount: 1 });
      await send('Input.dispatchMouseEvent', { type: 'mouseReleased', x: px, y: py, button: 'right', clickCount: 1 });
    });
    console.log(`right-clicked ${px},${py}`);
  },

  async state() {
    console.log(JSON.stringify(await evaluate(CHART_STATE), null, 2));
  },

  async trace(action = 'dump') {
    if (action === 'start') console.log(await evaluate(TRACE_START));
    else console.log(JSON.stringify(await evaluate('window.__cmmTrace ?? "trace not started"'), null, 2));
  },

  async quit() {
    // Only the instance this driver launched - never one the user started (e.g. a Visual Studio debug session).
    const pid = readPid();
    if (!isAlive(pid)) {
      rmSync(PID_FILE, { force: true });
      const others = runningInstances();
      return console.log(others.length ? `nothing launched by the driver; other instance(s) left alone: pid ${others.join(', ')}` : 'not running');
    }
    // CloseMainWindow, not kill: TradingChartPage persists pane heights/settings while disposing.
    const r = spawnSync('powershell', ['-NoProfile', '-Command',
      `$p = Get-Process -Id ${pid} -ErrorAction SilentlyContinue; if ($p) { [void]$p.CloseMainWindow(); if ($p.WaitForExit(20000)) { 'exited' } else { 'still running' } } else { 'not running' }`], { encoding: 'utf8' });
    const outcome = r.stdout.trim();
    if (outcome !== 'still running') rmSync(PID_FILE, { force: true });
    console.log(`pid ${pid}: ${outcome}`);
    if (outcome === 'still running') process.exit(1);
  },

  async settings(action = 'show', path, value) {
    if (action === 'show') {
      const s = readSettings();
      const v = path ? path.split('.').reduce((o, k) => o?.[k], s) : s;
      return console.log(JSON.stringify(v, null, 2));
    }
    if (action === 'backup') {
      mkdirSync(STATE_DIR, { recursive: true });
      if (existsSync(SETTINGS_BACKUP) && path !== '--force') fail(`backup already exists (${SETTINGS_BACKUP}) - restore it first, or "settings backup --force" to replace it`);
      copyFileSync(SETTINGS, SETTINGS_BACKUP);
      return console.log(`backed up to ${SETTINGS_BACKUP}`);
    }
    if (action === 'restore') {
      refuseWhileRunning('settings restore');
      if (!existsSync(SETTINGS_BACKUP)) fail('no backup to restore');
      copyFileSync(SETTINGS_BACKUP, SETTINGS);
      rmSync(SETTINGS_BACKUP);
      return console.log(`restored ${SETTINGS}`);
    }
    if (action === 'set') {
      if (!path || value === undefined) fail('usage: settings set <dotted.path> <json value>, e.g. settings set Features.ChartOverlayDemo true');
      refuseWhileRunning('settings set');
      const s = readSettings();
      const keys = path.split('.');
      const parent = keys.slice(0, -1).reduce((o, k) => (o[k] ??= {}), s);
      let parsed; try { parsed = JSON.parse(value); } catch { parsed = value; }
      parent[keys.at(-1)] = parsed;
      writeFileSync(SETTINGS, JSON.stringify(s, null, 2));
      return console.log(`${path} = ${JSON.stringify(parsed)}`);
    }
    fail('usage: settings show [path] | backup [--force] | restore | set <path> <json>');
  },

  help() {
    console.log(`commands:
  server                       is AppSettings.ServerUrl reachable? (the app needs it for watchlist + candles)
  launch [exe]                 start the app with CDP on port ${PORT}, wait until the chart is loaded
  wait-idle [ms]               wait until no chart loading overlay is shown
  ss [file.png]                screenshot (device pixels) -> prints the path
  eval "<js>"                  evaluate in the page (promises awaited), print JSON
  click <text>                 click the visible button/element with that text (exact, then prefix; case-insensitive)
  symbol <NAME>                click a watchlist row (e.g. ETHUSDT) and wait until it is loaded
  interval <1M|5M|15M|1H|4H|1D> switch the chart interval and wait
  drag x1 y1 x2 y2 [steps]     mouse drag in CSS pixels (drag right = pan into the past)
  rclick x y                   right click in CSS pixels (chart candle context menu)
  state                        time scale visible range + every series' data extent
  trace start | trace dump     record time-scale / candle setData calls
  quit                         close the window gracefully (CloseMainWindow)
  settings show [path] | backup [--force] | restore | set <path> <json>
                               %APPDATA%/CoinMonsterMaui.Net/AppSettings.json (the user's real settings)`);
  },
};

const [cmd = 'help', ...args] = process.argv.slice(2);
if (!commands[cmd]) fail(`unknown command "${cmd}" - try: node driver.mjs help`);
try {
  await commands[cmd](...args);
} catch (e) {
  fail(`${cmd} failed: ${e.message}${e.cause ? ` (${e.cause.code ?? e.cause.message})` : ''}`);
}
