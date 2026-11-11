import { test, expect } from './fixtures';
import type { Locator, Page } from '@playwright/test';
import { clickWatchlistSymbol, expectNoBlazorError, navigate } from './ui';

// Y7 / DCA-22: "SL am Level und Einstand". The panel card, the fixes it asks for and the preview's stop line (at a
// level, or "Kein SL-Level"). The card is switched off again at the end; the panel itself is not saved.
test.describe.configure({ mode: 'serial' });

const PRICE_LINE_TITLES = `(() => {
  const map = window.lightweightChartsBlazor?.storedReferencesMap;
  const panes = map ? [...map.values()].filter(o => o && typeof o.getSeries === 'function' && o.getHTMLElement?.()?.isConnected !== false) : [];
  const titles = [];
  for (const p of panes) for (const s of p.getSeries()) for (const l of (s.priceLines?.() ?? [])) titles.push(l.options().title);
  return titles;
})()`;

async function switchTo(panel: Locator, label: string, on: boolean) {
  const input = panel.locator('.dca-switch-row', { hasText: label })
    .filter(label === 'Einstand' ? { hasNotText: 'SL am Level' } : {}).locator('input[type=checkbox]').first();
  // Right after "Dynamisch" the switches may still be disabled - click until it took.
  await expect.poll(async () => {
    if ((await input.isChecked()) !== on) {
      await input.evaluate((el: any) => el.click());
    }
    return input.isChecked();
  }, { timeout: 15_000, intervals: [500] }).toBe(on);
}

async function openStopCard(page: Page): Promise<{ panel: Locator; card: Locator }> {
  await navigate(page, 'DCA-Bots', '/bots');
  const panel = page.locator('.dca-panel');
  await expect(panel).toBeVisible();
  await clickWatchlistSymbol(page, 'BTCUSDT');
  await expect(page.locator('.dca-footer-status')).toContainText('Binance BTCUSDT', { timeout: 120_000 });
  if (!(await panel.getByText(/^Dynamik · /).isVisible())) {
    await panel.getByRole('button', { name: 'Manuelle Anpassung' }).click();
  }
  if (!(await panel.locator('.dca-level-sl').isVisible())) {
    await panel.getByText(/^Dynamik · /).click();
  }
  await panel.getByRole('button', { name: 'Dynamisch', exact: true }).click();
  await switchTo(panel, 'SL am Level und Einstand', true);
  return { panel, card: panel.locator('.dca-level-sl') };
}

test('Panel: Karte SL am Level und Einstand, Vorschau mit dem Stop am Level', async ({ app }) => {
  test.setTimeout(8 * 60_000);
  const { panel, card } = await openStopCard(app);
  try {
    for (const family of ['Wochen-VWAP', 'Monats-VWAP', 'POC Vortag', 'POC Vorwoche']) {
      await expect(card.getByRole('checkbox', { name: family })).toBeChecked();
    }
    await expect(card.getByRole('textbox', { name: 'Einstand ab RR' })).toHaveValue('1');
    await expect(card.getByRole('textbox', { name: 'Mindestabstand zum Kurs, %' })).toHaveValue('0.3');

    await expect.poll(() => panel.evaluate((el: any) => {
      const fix = el.querySelector('.dca-issues-error .dca-fix');
      fix?.click();
      return el.querySelectorAll('.dca-issues-error').length;
    }), { timeout: 20_000, intervals: [500] }).toBe(0);
    await expect(panel.locator('.dca-hint', { hasText: 'Wirksam:' })).toContainText('SL am Level und Einstand');

    await expect.poll(async () => ((await app.evaluate(PRICE_LINE_TITLES)) as string[]).find(t => /^(SL · |Kein SL-Level)/.test(t)) ?? '',
      { timeout: 6 * 60_000, intervals: [2_000] }).not.toBe('');
    const titles = (await app.evaluate(PRICE_LINE_TITLES)) as string[];
    console.log(`Vorschau: ${titles.filter(t => /^(SL · |Kein SL-Level|Einstand)/.test(t)).join(' | ')}`);
    if (titles.some(t => t.startsWith('SL · '))) {
      expect(titles.some(t => t.startsWith('Einstand ab RR 1'))).toBe(true);
    }

    // Without the break-even its line goes.
    await switchTo(card, 'Einstand', false);
    await expect.poll(async () => ((await app.evaluate(PRICE_LINE_TITLES)) as string[]).some(t => t.startsWith('Einstand ab RR'))).toBe(false);
    await switchTo(card, 'Einstand', true);
  } finally {
    await switchTo(panel, 'SL am Level und Einstand', false);
  }
  await expectNoBlazorError(app);
});

const PRICE_LINES = `(() => {
  const map = window.lightweightChartsBlazor?.storedReferencesMap;
  const panes = map ? [...map.values()].filter(o => o && typeof o.getSeries === 'function' && o.getHTMLElement?.()?.isConnected !== false) : [];
  const lines = [];
  for (const p of panes) for (const s of p.getSeries()) for (const l of (s.priceLines?.() ?? [])) lines.push({ title: l.options().title, price: l.options().price });
  return lines;
})()`;

// Y8 / DCA-23: "Leiter bis zum Level" - the preview's ladder ends above the stop's level (Long).
test('Panel: Leiter bis zum Level, Vorschau mit der Leiter über dem Level', async ({ app }) => {
  test.setTimeout(8 * 60_000);
  const { panel, card } = await openStopCard(app);
  try {
    await expect.poll(() => panel.evaluate((el: any) => {
      const fix = el.querySelector('.dca-issues-error .dca-fix');
      fix?.click();
      return el.querySelectorAll('.dca-issues-error').length;
    }), { timeout: 20_000, intervals: [500] }).toBe(0);

    await card.getByRole('button', { name: 'Leiter bis zum Level', exact: true }).click();
    await expect(card.getByRole('textbox', { name: 'Mindestabdeckung der Leiter, %' })).toHaveValue('1');

    const pattern = /^(SL · .* · Leiter bis zum Level|Leiter passt über kein Level)/;
    await expect.poll(async () => ((await app.evaluate(PRICE_LINES)) as { title: string }[]).find(l => pattern.test(l.title))?.title ?? '',
      { timeout: 6 * 60_000, intervals: [2_000] }).not.toBe('');
    const lines = (await app.evaluate(PRICE_LINES)) as { title: string; price: number }[];
    const stop = lines.find(l => pattern.test(l.title))!;
    console.log(`Vorschau: ${stop.title}`);
    if (stop.title.startsWith('SL · ')) {
      const mos = lines.filter(l => /^MO \d+/.test(l.title));
      expect(mos.length).toBeGreaterThan(0);
      expect(Math.min(...mos.map(m => m.price))).toBeGreaterThan(stop.price);
    }

    await card.getByRole('button', { name: 'Leiter fest', exact: true }).click();
    await expect(card.getByRole('textbox', { name: 'Mindestabdeckung der Leiter, %' })).toHaveCount(0);
  } finally {
    await switchTo(panel, 'SL am Level und Einstand', false);
  }
  await expectNoBlazorError(app);
});
