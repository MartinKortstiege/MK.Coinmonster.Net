import { test, expect } from './fixtures';
import type { Locator, Page, TestInfo } from '@playwright/test';
import * as fs from 'node:fs';
import { clickWatchlistSymbol, expectNoBlazorError, navigate } from './ui';

// Acceptance Y4 / DCA-19 (CLAUDE_CODE_PROMPTS_Dynamischer-DCA-Bot.md, Prompt Y4): BTCUSDT 1 year, walk-forward, template
// with impulse trailing and reentry - card, columns, filter and the twin comparison checked, the figures written to
// abnahme-y4.json. Writes into the real bots.db (the job, two compared backtests) - therefore only with
// E2E_MAUI_ACCEPTANCE=1 (playwright.maui.config.ts). Never orders: the app runs against the E2E instance.
test.describe.configure({ mode: 'serial' });

const EFFORT = process.env.E2E_MAUI_EFFORT ?? 'Gründlich';
// Only the checks on the newest stored job (e.g. after a run that failed behind the optimization).
const REUSE_LAST_JOB = !!process.env.E2E_MAUI_REUSE_LAST_JOB;
// Seen in the first runs: the panel's last margin gave MOs below Binance's 50 USDT minimum (V02), and with 3x every
// finalist of a quick run was liquidated in a section.
const MARGIN = '1000';
const LEVERAGE = '2';

type Table = { headers: string[]; rows: string[][] };

/** Header and cell texts of a MudSimpleTable (one line per cell). */
async function readTable(table: Locator): Promise<Table> {
  return table.evaluate((el: any) => {
    const text = (c: any) => (c.innerText as string).replace(/\s+/g, ' ').trim();
    return {
      headers: [...el.querySelectorAll('thead th')].map(text),
      rows: [...el.querySelectorAll('tbody tr')].map((r: any) => [...r.querySelectorAll('td')].map(text)),
    };
  });
}

async function switchOn(panel: Locator, label: string) {
  const row = panel.locator('.dca-switch-row', { hasText: label });
  const input = row.locator('input[type=checkbox]');
  if (!(await input.isChecked())) {
    await row.locator('.mud-switch').click();
  }
  await expect(input).toBeChecked();
}

async function selectOption(page: Page, select: Locator, option: string) {
  await select.click();
  const item = page.locator('.mud-popover-open .mud-list-item', { hasText: new RegExp(`^${option}$`) });
  await expect(item).toBeVisible();
  // Seen in the full run: the layout's overlay "intercepts pointer events" for the popover's items.
  await item.evaluate((el: any) => el.click());
}

/** The template in the panel (BTCUSDT, "Mittelfristig", both blocks on) and the dialog's choices, then the job starts. */
async function startOptimization(page: Page, testInfo: TestInfo) {
  await navigate(page, 'DCA-Bots', '/bots');
  const panel = page.locator('.dca-panel');
  await expect(panel).toBeVisible();
  await clickWatchlistSymbol(page, 'BTCUSDT');
  await expect(page.locator('.dca-footer-status')).toContainText('Binance BTCUSDT', { timeout: 120_000 });

  await panel.getByRole('button', { name: 'Mittelfristig', exact: true }).click();
  await panel.getByRole('button', { name: 'Long', exact: true }).click();
  const margin = panel.locator('.dca-margin input');
  await margin.fill(MARGIN);
  await margin.press('Tab');
  if (await panel.getByText('Höher als das verfügbare Kapital').isVisible()) {
    await panel.locator('.dca-capital').click();
    const capital = panel.locator('.dca-capital-input input');
    await capital.fill('10000');
    await capital.press('Tab');
  }

  if (!(await panel.getByText('Impuls-Trailing am TP').isVisible())) {
    if (!(await panel.getByText(/^Dynamik · /).isVisible())) {
      await panel.getByRole('button', { name: 'Manuelle Anpassung' }).click();
    }
    await panel.getByText(/^Dynamik · /).click();
  }
  await panel.getByRole('button', { name: 'Dynamisch', exact: true }).click();
  await switchOn(panel, 'Impuls-Trailing am TP');
  await switchOn(panel, 'Wiedereinstieg nach Rücksetzer');

  // The panel offers fixes for what the blocks collide with (e.g. a trailing take profit).
  for (let i = 0; i < 5 && (await panel.locator('.dca-issues-error .dca-fix').count()) > 0; i++) {
    await panel.locator('.dca-issues-error .dca-fix').first().click();
  }
  await expect(panel.locator('.dca-issues-error')).toHaveCount(0);
  await expect(panel.getByText(/^Dynamik · Dynamisch/)).toBeVisible();
  await expect(panel.locator('.dca-optimize')).toBeEnabled({ timeout: 120_000 });
  await expectNoBlazorError(page);

  // ---------------------------------------------------------------- dialog
  await panel.locator('.dca-optimize').click();
  const dialog = page.locator('.mud-dialog', { hasText: 'Optimierung starten' });
  await expect(dialog).toBeVisible();
  await expect(dialog).toContainText('Impuls-Trailing am TP, Wiedereinstieg nach Rücksetzer');
  await expect(dialog).toContainText('statischer Zwilling');
  await dialog.getByRole('button', { name: '1J', exact: true }).click();
  const leverage = dialog.locator('.opt-two input').first();
  await leverage.fill(LEVERAGE);
  await leverage.press('Tab');
  await dialog.getByRole('button', { name: new RegExp(`^${EFFORT}`) }).click();
  await dialog.getByRole('button', { name: 'Ausgewogen', exact: true }).click();
  const walkForward = dialog.locator('.opt-switch input[type=checkbox]');
  if (!(await walkForward.isChecked())) {
    await dialog.locator('.opt-switch .mud-switch').click();
  }
  await expect(walkForward).toBeChecked();
  await testInfo.attach('dialog', { body: await dialog.screenshot(), contentType: 'image/png' });
  await dialog.getByRole('button', { name: 'Optimierung starten' }).click();
}

test('@abnahme Y4: Optimierung BTCUSDT 1 Jahr, Walk-Forward, Impuls-Trailing + Wiedereinstieg', async ({ app }, testInfo) => {
  test.setTimeout(90 * 60_000);
  const page = app;
  const status = page.locator('.opt-toolbar .opt-status');
  if (REUSE_LAST_JOB) {
    await navigate(page, 'DCA-Bots', '/bots');
    await page.locator('.botlist-header button', { hasText: 'Optimierung' }).click();
    // The newest job of this test - the user may have run others since.
    await page.locator('.opt-job-select').click();
    const job = page.locator('.mud-popover-open .mud-list-item', { hasText: new RegExp(`BTCUSDT Long ${LEVERAGE}x · 1J · ${EFFORT} · Walk-Forward`) }).first();
    await expect(job).toBeVisible();
    await job.evaluate((el: any) => el.click());
  } else {
    await startOptimization(page, testInfo);
    await expect(status).toHaveText('läuft', { timeout: 20 * 60_000 }); // the data loads first (1 year archive)
    await expect(status).not.toHaveText('läuft', { timeout: 80 * 60_000 });
  }

  await expect(status, (await page.locator('.opt-tab').innerText()).slice(0, 2000)).toHaveText('fertig');
  await expect(page.locator('.opt-summary')).toContainText('Walk-Forward');
  await expectNoBlazorError(page);

  // ---------------------------------------------------------------- card "Statisch gegen Dynamisch"
  const card = page.locator('.opt-counts', { hasText: 'Statisch gegen Dynamisch' });
  await expect(card).toBeVisible();
  // Right after picking a job the card may still show the previous job's variants.
  await expect.poll(async () => (await readTable(card.locator('table'))).rows.map(r => r[1]), { timeout: 30_000 }).toEqual(['Statisch', 'Dynamisch']);
  const cardTable = await readTable(card.locator('table'));

  // ---------------------------------------------------------------- ranking: columns, template's twin
  const rankingTable = page.locator('.opt-ranking-head ~ .mud-simple-table table').first();
  await expect(rankingTable).toBeVisible();
  let ranking = await readTable(rankingTable);
  const twinColumn = ranking.headers.indexOf('Statisch');
  const advantageColumn = ranking.headers.indexOf('Dynamik-Vorteil');
  const testColumn = ranking.headers.indexOf('Prüfwert');
  expect(twinColumn, ranking.headers.join(' | ')).toBeGreaterThan(0);
  expect(advantageColumn).toBeGreaterThan(0);
  const templateRow = ranking.rows.find(r => r[1].startsWith('Ihre Einstellung'));
  expect(templateRow, 'Zeile „Ihre Einstellung“').toBeDefined();
  expect(templateRow!.filter(c => /^V\d\d:/.test(c)), 'Ihre Einstellung ist gültig').toEqual([]);
  expect(templateRow![twinColumn], 'Zwilling der dynamischen Vorlage').not.toMatch(/^(–|statisch)?$/);
  // Ranked finalists depend on the market (all may be liquidated somewhere) - recorded, not required.
  const ranked = ranking.rows.filter(r => /^\d+/.test(r[1]));

  const result = {
    job: (await page.locator('.opt-summary').innerText()).replace(/\s+/g, ' ').trim(),
    card: cardTable,
    template: { twin: templateRow![twinColumn], advantage: templateRow![advantageColumn], test: testColumn >= 0 ? templateRow![testColumn] : null },
    top3: ranked.slice(0, 3).map(r => ({
      rank: r[1],
      test: testColumn >= 0 ? r[testColumn] : null,
      twin: r[twinColumn],
      advantage: r[advantageColumn],
      config: r[ranking.headers.indexOf('Konfiguration')],
    })),
  };

  // Screenshot for the help (6.2): card and the top of the ranking.
  await card.scrollIntoViewIfNeeded();
  const top = (await card.boundingBox())!;
  const bottom = (await rankingTable.boundingBox())!;
  const height = Math.min(bottom.y + bottom.height, top.y + 760) - top.y;
  const shot = await page.screenshot({ clip: { x: top.x, y: top.y, width: Math.max(top.width, bottom.width), height } });
  fs.writeFileSync(testInfo.outputPath('optimierung-statisch-dynamisch.png'), shot);
  await testInfo.attach('optimierung-statisch-dynamisch', { body: shot, contentType: 'image/png' });

  // ---------------------------------------------------------------- filter by variant
  // The variant select comes first in the ranking's head, before the one for the number of MOs.
  const variantSelect = page.locator('.opt-ranking-head .opt-count-select').first();
  await expect(variantSelect).toContainText('Alle Varianten');
  await selectOption(page, variantSelect, 'Dynamisch');
  await expect(page.locator('.opt-section-title-text')).toContainText('nur Dynamisch');
  // The title changes at once, the rows when the filtered ranking has loaded.
  await expect.poll(async () => (await readTable(rankingTable)).rows.filter(r => !r[1].startsWith('Ihre')).every(r => r[twinColumn] !== 'statisch'),
    { message: 'nur dynamische Kandidaten' }).toBe(true);

  await selectOption(page, variantSelect, 'Statisch');
  await expect(page.locator('.opt-section-title-text')).toContainText('nur Statisch');
  await expect.poll(async () => (await readTable(rankingTable)).rows.filter(r => !r[1].startsWith('Ihre')).every(r => r[twinColumn] === 'statisch'),
    { message: 'nur statische Kandidaten' }).toBe(true);

  await selectOption(page, variantSelect, 'Alle Varianten');
  await expect(page.locator('.opt-section-title-text')).not.toContainText('nur ');

  // ---------------------------------------------------------------- compare a dynamic finalist (or the template) with its twin
  const twinButtons = rankingTable.locator(`tbody tr td:nth-child(${twinColumn + 1}) button`);
  expect(await twinButtons.count(), 'Vergleichen-Knopf beim Zwilling').toBeGreaterThan(0);
  // A plain click waits forever: the tooltip of the value next to it covers the button (seen in the first run).
  await twinButtons.first().evaluate((b: any) => b.click());
  const compareDialog = page.locator('.mud-dialog', { hasText: 'Backtests vergleichen' });
  await expect(compareDialog).toBeVisible({ timeout: 15 * 60_000 }); // two full backtests over the whole period
  await testInfo.attach('vergleich-zwilling', { body: await compareDialog.screenshot(), contentType: 'image/png' });
  await expect(compareDialog).toContainText('Dynamik');
  await page.keyboard.press('Escape');
  await expect(compareDialog).toBeHidden();
  await expectNoBlazorError(page);

  fs.writeFileSync(testInfo.outputPath('abnahme-y4.json'), JSON.stringify(result, null, 2));
  await testInfo.attach('abnahme-y4.json', { body: JSON.stringify(result, null, 2), contentType: 'application/json' });
  console.log(JSON.stringify(result, null, 2));
});
