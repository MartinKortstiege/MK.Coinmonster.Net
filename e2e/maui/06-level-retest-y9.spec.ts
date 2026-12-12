import { test, expect } from './fixtures';
import type { Locator, Page } from '@playwright/test';
import { clickWatchlistSymbol, expectNoBlazorError, navigate } from './ui';

// Y9 / DCA-24: "Einstieg nach Level-Retest". The panel card with its defaults, the impulse switch and the "Wirksam" line.
// The card is switched off again at the end; the panel itself is not saved.
test.describe.configure({ mode: 'serial' });

async function switchTo(scope: Locator, label: string, on: boolean) {
  const input = scope.locator('.dca-switch-row', { hasText: label }).locator('input[type=checkbox]').first();
  // Right after "Dynamisch" the switches may still be disabled - click until it took.
  await expect.poll(async () => {
    if ((await input.isChecked()) !== on) {
      await input.evaluate((el: any) => el.click());
    }
    return input.isChecked();
  }, { timeout: 15_000, intervals: [500] }).toBe(on);
}

async function openRetestCard(page: Page): Promise<{ panel: Locator; card: Locator }> {
  await navigate(page, 'DCA-Bots', '/bots');
  const panel = page.locator('.dca-panel');
  await expect(panel).toBeVisible();
  await clickWatchlistSymbol(page, 'BTCUSDT');
  await expect(page.locator('.dca-footer-status')).toContainText('Binance BTCUSDT', { timeout: 120_000 });
  if (!(await panel.getByText(/^Dynamik · /).isVisible())) {
    await panel.getByRole('button', { name: 'Manuelle Anpassung' }).click();
  }
  if (!(await panel.locator('.dca-level-retest').isVisible())) {
    await panel.getByText(/^Dynamik · /).click();
  }
  await panel.getByRole('button', { name: 'Dynamisch', exact: true }).click();
  const card = panel.locator('.dca-level-retest');
  await switchTo(card, 'Einstieg nach Level-Retest', true);
  return { panel, card };
}

test('Panel: Karte Einstieg nach Level-Retest', async ({ app }) => {
  test.setTimeout(4 * 60_000);
  const { panel, card } = await openRetestCard(app);
  try {
    await expect(card.getByRole('checkbox', { name: 'Wochen-VWAP' })).toBeChecked();
    await expect(card.getByRole('checkbox', { name: 'Monats-VWAP' })).not.toBeChecked();
    await expect(card.getByRole('textbox', { name: 'Retest innerhalb, Kerzen (1m)' })).toHaveValue('240');
    await expect(card.getByRole('textbox', { name: 'Toleranz Retest, %' })).toHaveValue('0.1');
    await expect(card.getByRole('textbox', { name: 'Impuls mindestens, %' })).toHaveCount(0);

    await switchTo(card, 'Nur impulsiver Durchbruch', true);
    await expect(card.getByRole('textbox', { name: 'Impuls mindestens, %' })).toHaveValue('1');
    await expect(card.getByRole('textbox', { name: 'Impuls-Fenster, min' })).toHaveValue('15');
    await switchTo(card, 'Nur impulsiver Durchbruch', false);

    await expect(card.locator('.dca-loss')).toHaveCount(0);
    await expect(panel.locator('.dca-hint', { hasText: 'Wirksam:' })).toContainText('Einstieg nach Level-Retest');
  } finally {
    await switchTo(card, 'Einstieg nach Level-Retest', false);
  }
  await expectNoBlazorError(app);
});
