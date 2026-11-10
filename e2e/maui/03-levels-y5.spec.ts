import { test, expect } from './fixtures';
import type { Locator, Page } from '@playwright/test';
import { expectChartWithCandles, expectNoBlazorError, navigate, pickWatchlistSymbol } from './ui';

// Y5 / DCA-20: levels. Read-only part: the chart's POC lines (menu group "Volumenprofil") - toggles are put back as
// they were. The panel part adds entry conditions on the new features and removes them again (nothing saved).
// "@abnahme": a backtest with "Kurs über POC Vortag" and "Kurs über Anchored VWAP ATH" (loads the 1h archive).
test.describe.configure({ mode: 'serial' });

/** Visible line series with at least one value, over the panes still in the DOM. */
const VISIBLE_LINES = `(() => {
  const map = window.lightweightChartsBlazor?.storedReferencesMap;
  const panes = map ? [...map.values()].filter(o => o && typeof o.getSeries === 'function' && o.getHTMLElement?.()?.isConnected !== false) : [];
  let n = 0;
  for (const p of panes) for (const s of p.getSeries())
    if (s.seriesType() === 'Line' && s.options().visible !== false && s.data().some(d => typeof d.value === 'number')) n++;
  return n;
})()`;

/** Opens Indikatoren > Volumenprofil (as far as not open yet) and returns the state of the POC switch, null while
 * it isn't there. A click on an item closes the menu (MudMenuItem) - so each step is one JS call, no locator waits on
 * elements that vanish. */
const MENU_STEP = (name: string) => `(() => {
  const box = [...document.querySelectorAll('.mud-popover-open input[type=checkbox]')]
    .find(i => i.closest('.mud-checkbox')?.innerText.trim() === ${JSON.stringify(name)});
  if (box) return box.checked;
  const group = [...document.querySelectorAll('.mud-popover-open p')].find(p => p.innerText.trim() === 'Volumenprofil');
  if (group) { group.click(); return null; }
  const button = [...document.querySelectorAll('button')].find(b => b.innerText.trim().toUpperCase() === 'INDIKATOREN');
  button?.click();
  return null;
})()`;

const CLICK_BOX = (name: string) => `(() => {
  const box = [...document.querySelectorAll('.mud-popover-open input[type=checkbox]')]
    .find(i => i.closest('.mud-checkbox')?.innerText.trim() === ${JSON.stringify(name)});
  box?.click();
  return !!box;
})()`;

/** Closes open MudMenus - a click on their overlay (Escape doesn't). */
async function closeMenus(page: Page) {
  await expect.poll(() => page.evaluate(`(() => {
    const overlays = [...document.querySelectorAll('.mud-overlay')];
    overlays.forEach(o => o.click());
    return document.querySelectorAll('.mud-overlay').length;
  })()`), { timeout: 10_000, intervals: [300] }).toBe(0);
}

async function isChecked(page: Page, name: string): Promise<boolean> {
  let state: boolean | null = null;
  await expect.poll(async () => (state = await page.evaluate(MENU_STEP(name)) as boolean | null), { timeout: 20_000, intervals: [500] }).not.toBeNull();
  await closeMenus(page);
  return state!;
}

async function setChecked(page: Page, name: string, checked: boolean) {
  if ((await isChecked(page, name)) !== checked) {
    await expect.poll(() => page.evaluate(MENU_STEP(name)), { timeout: 20_000, intervals: [500] }).not.toBeNull();
    expect(await page.evaluate(CLICK_BOX(name))).toBe(true);
    await closeMenus(page);
  }
  await expect.poll(() => isChecked(page, name), { timeout: 30_000 }).toBe(checked);
}

test('Chart: POC Vortag und Vorwoche im Indikator-Menü, Linien mit Werten', async ({ app }) => {
  test.setTimeout(4 * 60_000);
  await navigate(app, 'Markets', '/');
  await pickWatchlistSymbol(app, 'BTCUSDT');
  await app.getByRole('button', { name: /^1h$/i }).click();
  await expectChartWithCandles(app);

  const wasOn = { day: await isChecked(app, 'POC - Vortag'), week: await isChecked(app, 'POC - Vorwoche') };

  try {
    // Both on: the 1h fetch in the background fills them (DataReady), then each switch removes exactly one line.
    await setChecked(app, 'POC - Vortag', true);
    await setChecked(app, 'POC - Vorwoche', true);
    await expect.poll(() => app.evaluate(VISIBLE_LINES), { timeout: 60_000 }).toBeGreaterThanOrEqual(2);
    const both = await app.evaluate(VISIBLE_LINES) as number;
    console.log(`sichtbare Linien mit POC: ${both}`);
    await setChecked(app, 'POC - Vortag', false);
    await expect.poll(() => app.evaluate(VISIBLE_LINES), { timeout: 15_000 }).toBe(both - 1);
    await setChecked(app, 'POC - Vorwoche', false);
    await expect.poll(() => app.evaluate(VISIBLE_LINES), { timeout: 15_000 }).toBe(both - 2);
  } catch (e) {
    console.log(`Fehler vor dem Zurücksetzen: ${e}`);
    throw e;
  } finally {
    await setChecked(app, 'POC - Vortag', wasOn.day);
    await setChecked(app, 'POC - Vorwoche', wasOn.week);
  }
  await expectNoBlazorError(app);
});

async function openEntryConditions(page: Page): Promise<Locator> {
  await navigate(page, 'DCA-Bots', '/bots');
  const panel = page.locator('.dca-panel');
  await expect(panel).toBeVisible();
  if (!(await panel.locator('.dca-section', { hasText: 'Einstiegsbedingungen' }).isVisible())) {
    await panel.getByRole('button', { name: 'Manuelle Anpassung' }).click();
  }
  const section = panel.locator('.dca-section', { hasText: 'Einstiegsbedingungen' });
  // An accordion: a click on the open section closes it (the previous test left it open).
  if (!(await panel.getByRole('button', { name: /^Bedingung$/i }).isVisible())) {
    await section.click();
  }
  await expect(panel.getByRole('button', { name: /^Bedingung$/i })).toBeVisible();
  return panel;
}

/** The card of the condition whose title is the n-th - its nearest .dca-card ancestor. */
const cardOf = (panel: Locator, n: number) =>
  panel.locator('.dca-condition-title').nth(n).locator('xpath=ancestor::div[contains(concat(" ", normalize-space(@class), " "), " dca-card ")][1]');

/** Adds a "Kurs über <indicator>" condition and returns its card. */
async function addPriceCondition(page: Page, panel: Locator, indicator: string): Promise<Locator> {
  const before = await panel.locator('.dca-condition-title').count();
  await panel.getByRole('button', { name: /^Bedingung$/i }).click();
  await expect(panel.locator('.dca-condition-title')).toHaveCount(before + 1);
  const card = cardOf(panel, before);
  await card.getByRole('button', { name: 'Kurs', exact: true }).click();
  await card.getByRole('button', { name: 'Kurs über', exact: true }).click();
  await card.locator('.mud-input-control', { hasText: 'Indikator' }).first().click();
  const item = page.locator('.mud-popover-open .mud-list-item', { hasText: new RegExp(`^${indicator}$`) });
  await expect(item).toBeVisible();
  await item.evaluate((el: any) => el.click());
  return card;
}

async function removeConditions(panel: Locator, count: number) {
  for (let i = 0; i < count; i++) {
    const titles = panel.locator('.dca-condition-title');
    const n = await titles.count();
    if (n === 0) return;
    await cardOf(panel, n - 1).locator('button').first().evaluate((el: any) => el.click());
    await expect(titles).toHaveCount(n - 1);
  }
}

test('Panel: Bedingungen auf POC und Anchored VWAP', async ({ app }) => {
  const panel = await openEntryConditions(app);
  const existing = await panel.locator('.dca-condition-title').count();
  test.skip(existing > 3, 'Die Konfiguration im Panel hat schon zu viele Bedingungen');

  try {
    const poc = await addPriceCondition(app, panel, 'POC Vortag');
    await expect(poc.locator('.dca-condition-title')).toHaveText('Kurs über poc(day)@1h');
    const swing = await addPriceCondition(app, panel, 'Anchored VWAP Swing-Tief');
    await expect(swing.locator('.dca-condition-title')).toHaveText('Kurs über avwap(swinglow,2)@1h');
    await expect(swing.getByRole('spinbutton', { name: 'Schwankung %' })).toHaveValue('2');
    await expect(panel.locator('.dca-card .dca-loss')).toHaveCount(0);
  } finally {
    await removeConditions(panel, (await panel.locator('.dca-condition-title').count()) - existing);
  }
  await expectNoBlazorError(app);
});

test('Backtest mit Kurs über POC Vortag und Anchored VWAP ATH @abnahme', async ({ app }) => {
  test.setTimeout(15 * 60_000);
  const panel = await openEntryConditions(app);
  // The chart test left BTCUSDT selected; the panel follows the chart.
  await expect(app.locator('.dca-footer-status')).toContainText('Binance BTCUSDT', { timeout: 120_000 });
  const existing = await panel.locator('.dca-condition-title').count();
  test.skip(existing > 3, 'Die Konfiguration im Panel hat schon zu viele Bedingungen');

  try {
    await addPriceCondition(app, panel, 'POC Vortag');
    await addPriceCondition(app, panel, 'Anchored VWAP ATH');
    await expect(panel.locator('.dca-condition-title')).toHaveText([...Array(existing).fill(/.*/), 'Kurs über poc(day)@1h', 'Kurs über avwap(ath)@1h']);

    const footerButtons = `[...document.querySelectorAll('.dca-footer button')].map(b => b.innerText.trim().toUpperCase()).join('|')`;
    const backtest = app.locator('.dca-footer button', { hasText: /^Backtest$/i });
    await expect(backtest).toBeEnabled({ timeout: 120_000 });
    await backtest.evaluate((el: any) => el.click());
    await expect.poll(() => app.evaluate(footerButtons), { timeout: 30_000 }).toContain('ABBRECHEN');
    await expect.poll(async () => {
      const buttons = await app.evaluate(footerButtons) as string;
      console.log(`${new Date().toISOString().slice(11, 19)} ${(await app.locator('.dca-footer-status').innerText()).replace(/\s+/g, ' ')}`);
      return buttons;
    }, { timeout: 10 * 60_000, intervals: [5_000] }).not.toContain('ABBRECHEN');
    await expectNoBlazorError(app);

    const result = app.locator('.botlist');
    await expect(result.locator('.result-heading')).toBeVisible();
    await expect(result).toContainText('Anchored VWAP ATH: Anker ist das höchste Hoch');
    await expect(result).toContainText('Start gesperrt durch');
    await expect(result).toContainText('Kurs über poc(day)@1h');
  } finally {
    await removeConditions(panel, (await panel.locator('.dca-condition-title').count()) - existing);
  }
  await expectNoBlazorError(app);
});
