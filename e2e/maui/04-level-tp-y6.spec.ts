import { test, expect } from './fixtures';
import type { Locator, Page } from '@playwright/test';
import { clickWatchlistSymbol, expectNoBlazorError, navigate } from './ui';

// Y6 / DCA-21: "TP am Level". The panel card with its family ticks and the fixes it asks for, the preview with the
// candidate levels and the labelled TP. "@abnahme": a 30-day backtest with the level TP and its result section (not
// saved). The card is switched off again at the end; the panel itself is not saved.
test.describe.configure({ mode: 'serial' });

/** Titles of all price lines of the chart panes still in the DOM. */
const PRICE_LINE_TITLES = `(() => {
  const map = window.lightweightChartsBlazor?.storedReferencesMap;
  const panes = map ? [...map.values()].filter(o => o && typeof o.getSeries === 'function' && o.getHTMLElement?.()?.isConnected !== false) : [];
  const titles = [];
  for (const p of panes) for (const s of p.getSeries()) for (const l of (s.priceLines?.() ?? [])) titles.push(l.options().title);
  return titles;
})()`;

const TP_LINE = /^(TP · |Take Profit|Kein Level mit RR)/;

async function switchTo(panel: Locator, label: string, on: boolean) {
  const input = panel.locator('.dca-switch-row', { hasText: label }).locator('input[type=checkbox]');
  // Right after "Dynamisch" the switches may still be disabled - click until it took.
  await expect.poll(async () => {
    if ((await input.isChecked()) !== on) {
      await input.evaluate((el: any) => el.click());
    }
    return input.isChecked();
  }, { timeout: 15_000, intervals: [500] }).toBe(on);
}

/** DCA page, BTCUSDT, the Dynamik section open on "Dynamisch" with "TP am Level" on. */
async function openLevelCard(page: Page): Promise<{ panel: Locator; card: Locator }> {
  await navigate(page, 'DCA-Bots', '/bots');
  const panel = page.locator('.dca-panel');
  await expect(panel).toBeVisible();
  await clickWatchlistSymbol(page, 'BTCUSDT');
  await expect(page.locator('.dca-footer-status')).toContainText('Binance BTCUSDT', { timeout: 120_000 });

  if (!(await panel.getByText(/^Dynamik · /).isVisible())) {
    await panel.getByRole('button', { name: 'Manuelle Anpassung' }).click();
  }
  if (!(await panel.locator('.dca-level-tp').isVisible())) {
    await panel.getByText(/^Dynamik · /).click();
  }
  await panel.getByRole('button', { name: 'Dynamisch', exact: true }).click();
  await switchTo(panel, 'TP am Level', true);
  return { panel, card: panel.locator('.dca-level-tp') };
}

/** Clicks the panel's one-click fixes (stop loss on, regular TP, ...) until no error is left. */
async function applyFixes(panel: Locator) {
  await expect.poll(() => panel.evaluate((el: any) => {
    const fix = el.querySelector('.dca-issues-error .dca-fix');
    fix?.click();
    return el.querySelectorAll('.dca-issues-error').length;
  }), { timeout: 20_000, intervals: [500] }).toBe(0);
}

test('Panel: Karte TP am Level, Vorschau mit Levels und beschriftetem TP', async ({ app }) => {
  test.setTimeout(8 * 60_000);
  const { panel, card } = await openLevelCard(app);
  try {
    for (const family of ['Wochen-VWAP', 'Monats-VWAP', 'POC Vortag', 'POC Vorwoche']) {
      await expect(card.getByRole('checkbox', { name: family })).toBeChecked();
    }
    await expect(card.getByRole('checkbox', { name: 'Tages-VWAP' })).not.toBeChecked();
    await expect(card.getByRole('textbox', { name: 'Mindest-RR' })).toHaveValue('2');

    await applyFixes(panel);
    await expect(panel.getByText(/^Dynamik · Dynamisch/)).toBeVisible();
    await expect(panel.locator('.dca-hint', { hasText: 'Wirksam:' })).toContainText('TP am Level');
    await expect(card.locator('.dca-loss')).toHaveCount(0);

    // The preview: candidate levels (from the archive's last candle - loaded in the background) and the TP line.
    await expect.poll(async () => ((await app.evaluate(PRICE_LINE_TITLES)) as string[]).find(t => TP_LINE.test(t)) ?? '',
      { timeout: 6 * 60_000, intervals: [2_000] }).not.toMatch(/geladen|^$/);
    const titles = (await app.evaluate(PRICE_LINE_TITLES)) as string[];
    console.log(`Vorschau: ${titles.filter(t => TP_LINE.test(t) || /VWAP|POC/.test(t)).join(' | ')}`);
    expect(titles).toEqual(expect.arrayContaining(['Wochen-VWAP', 'Monats-VWAP']));

    // A family unticked: its line goes.
    await card.getByRole('checkbox', { name: 'Monats-VWAP' }).evaluate((el: any) => el.click());
    await expect.poll(async () => (await app.evaluate(PRICE_LINE_TITLES)) as string[], { timeout: 6 * 60_000, intervals: [2_000] })
      .not.toContain('Monats-VWAP');
    await card.getByRole('checkbox', { name: 'Monats-VWAP' }).evaluate((el: any) => el.click());
  } finally {
    await switchTo(panel, 'TP am Level', false);
  }
  await expectNoBlazorError(app);
});

test('Backtest 30 Tage mit TP am Level (Prozent-TP als Ersatz) @abnahme', async ({ app }) => {
  test.setTimeout(15 * 60_000);
  const { panel, card } = await openLevelCard(app);
  try {
    await applyFixes(panel);
    await card.getByRole('button', { name: 'Ohne Level: Prozent-TP', exact: true }).click();

    const footerButtons = `[...document.querySelectorAll('.dca-footer button')].map(b => b.innerText.trim().toUpperCase()).join('|')`;
    const backtest = app.locator('.dca-footer button', { hasText: /^Backtest$/i });
    await expect(backtest).toBeEnabled({ timeout: 120_000 });
    await backtest.evaluate((el: any) => el.click());
    await expect.poll(() => app.evaluate(footerButtons), { timeout: 30_000 }).toContain('ABBRECHEN');
    await expect.poll(async () => {
      const buttons = await app.evaluate(footerButtons) as string;
      console.log(`${new Date().toISOString().slice(11, 19)} ${(await app.locator('.dca-footer-status').innerText()).replace(/\s+/g, ' ')}`);
      return buttons;
    }, { timeout: 12 * 60_000, intervals: [5_000] }).not.toContain('ABBRECHEN');
    await expectNoBlazorError(app);

    const section = app.locator('.botlist .result-level-tp');
    await expect(section).toBeVisible();
    await expect(section).toContainText('Zyklen mit Prozent-TP');
    await expect(section).toContainText('Ø RR beim Start');
    console.log(`Ergebnis TP am Level: ${(await section.innerText()).replace(/\s+/g, ' ')}`);
  } finally {
    await switchTo(panel, 'TP am Level', false);
  }
  await expectNoBlazorError(app);
});
