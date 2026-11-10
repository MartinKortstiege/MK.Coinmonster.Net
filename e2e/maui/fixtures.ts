import { test as base, chromium, type Browser, type Page } from '@playwright/test';
import { spawn, spawnSync } from 'node:child_process';
import { existsSync, readFileSync } from 'node:fs';
import * as path from 'node:path';

// CoinMonsterMaui.Net (WinUI + Blazor WebView2) driven over the WebView2 DevTools port, same approach as
// CoinMonsterMaui.Net/.claude/skills/run-coinmonstermaui/driver.mjs.
const CDP_PORT = Number(process.env.E2E_MAUI_CDP_PORT ?? 9334);
const EXE = process.env.E2E_MAUI_EXE
  ?? path.resolve(__dirname, '../../CoinMonsterMaui.Net/bin/Debug/net10.0-windows10.0.22621.0/win-x64/CoinMonsterMaui.Net.exe');
const EXPECTED_SERVER = process.env.E2E_MAUI_SERVER_URL ?? 'http://127.0.0.1:7400';
const SETTINGS = path.join(process.env.APPDATA ?? '', 'CoinMonsterMaui.Net', 'AppSettings.json');
const SERVER_ACCOUNT = 1;

export type MauiApp = { browser: Browser; page: Page; pid: number };

function runningInstances(): number[] {
  const r = spawnSync('tasklist', ['/FI', 'IMAGENAME eq CoinMonsterMaui.Net.exe', '/FO', 'CSV', '/NH'], { encoding: 'utf8' });
  return (r.stdout ?? '').split(/\r?\n/).filter(l => l.startsWith('"CoinMonsterMaui.Net.exe"')).map(l => Number(l.split('","')[1]));
}

/** Refuses anything but the E2E server in ServerAccount mode: Standalone trades directly with the local exchange key. */
function assertPointsAtE2E() {
  if (!existsSync(SETTINGS)) throw new Error(`${SETTINGS} not found - start CoinMonsterMaui.Net once first.`);
  const s = JSON.parse(readFileSync(SETTINGS, 'utf8').replace(/^\uFEFF/, ''));
  if (s.ServerUrl !== EXPECTED_SERVER || s.ConnectionMode !== SERVER_ACCOUNT) {
    throw new Error(`AppSettings.json points at ${s.ServerUrl} (ConnectionMode ${s.ConnectionMode}), expected ${EXPECTED_SERVER} / ServerAccount - run tools/e2e/Use-MauiWithE2E.ps1 first.`);
  }
}

async function waitForCdp(timeoutMs: number) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      const res = await fetch(`http://127.0.0.1:${CDP_PORT}/json/version`);
      if (res.ok) return;
    } catch { /* not listening yet */ }
    await new Promise(r => setTimeout(r, 500));
  }
  throw new Error(`WebView2 DevTools port ${CDP_PORT} not open after ${timeoutMs} ms`);
}

/** CloseMainWindow instead of kill: the app persists its settings while shutting down. */
function closeApp(pid: number) {
  spawnSync('powershell', ['-NoProfile', '-Command',
    `$p = Get-Process -Id ${pid} -ErrorAction SilentlyContinue; if ($p) { [void]$p.CloseMainWindow(); if (-not $p.WaitForExit(20000)) { $p.Kill() } }`]);
}

export const test = base.extend<{ app: Page }, { maui: MauiApp }>({
  maui: [async ({}, use) => {
    if (process.platform !== 'win32') throw new Error('The MAUI tests need Windows (WinUI/WebView2).');
    if (!existsSync(EXE)) throw new Error(`${EXE} not found - build CoinMonsterMaui.Net first.`);
    const running = runningInstances();
    if (running.length) throw new Error(`CoinMonsterMaui.Net is already running (pid ${running.join(', ')}) - quit it first.`);
    assertPointsAtE2E();

    const child = spawn(EXE, [], {
      cwd: path.dirname(EXE),
      env: { ...process.env, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: `--remote-debugging-port=${CDP_PORT}` },
      detached: true,
      stdio: 'ignore',
    });
    child.unref();
    const pid = child.pid!;
    try {
      await waitForCdp(60_000);
      const browser = await chromium.connectOverCDP(`http://127.0.0.1:${CDP_PORT}`);
      const context = browser.contexts()[0];
      const page = context.pages()[0] ?? await context.waitForEvent('page');
      await use({ browser, page, pid });
      await browser.close().catch(() => { });
    } finally {
      closeApp(pid);
    }
  }, { scope: 'worker', timeout: 120_000 }],

  app: async ({ maui }, use, testInfo) => {
    await use(maui.page);
    // connectOverCDP reuses the app's own context, so Playwright's screenshot/video options don't apply.
    await testInfo.attach('screenshot', { body: await maui.page.screenshot(), contentType: 'image/png' });
  },
});

export { expect } from '@playwright/test';
