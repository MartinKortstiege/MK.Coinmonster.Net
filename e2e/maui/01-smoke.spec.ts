import { test, expect } from './fixtures';
import { expectChartWithCandles, expectNoBlazorError, navigate, pickWatchlistSymbol, symbolInput } from './ui';

// Smoke run through CoinMonsterMaui.Net against the E2E instance. Read-only on purpose: bots.db/backtest.db and the
// chart settings are the user's real data - nothing is saved, deleted, backtested or ordered here.
test.describe.configure({ mode: 'serial' });

test('Markets: Chart und Watchlist laden', async ({ app }) => {
  await expect(symbolInput(app)).not.toHaveValue('', { timeout: 60_000 });
  await expectChartWithCandles(app);
  await expectNoBlazorError(app);
});

test('Markets: Symbol- und Intervallwechsel', async ({ app }) => {
  await pickWatchlistSymbol(app, 'BTCUSDT');

  await app.getByRole('button', { name: /^4h$/i }).click();
  await expectChartWithCandles(app);

  await pickWatchlistSymbol(app, 'ETHUSDT');
  await expectNoBlazorError(app);
});

test('DCA-Bots: Panel, Footer und Bot-Liste', async ({ app }) => {
  await navigate(app, 'DCA-Bots', '/bots');

  await expect(app.locator('.dca-panel')).toBeVisible();
  await expect(app.locator('.dca-footer')).toBeVisible();
  await expect(app.locator('.dca-footer').getByRole('button', { name: /backtest/i })).toBeVisible();
  await expect(app.locator('.botlist-header')).toContainText('Konfigurationen');
  await expectNoBlazorError(app);
});

test('DCA-Bots: gespeicherte Konfiguration ins Panel laden', async ({ app }) => {
  await app.locator('.botlist-header button', { hasText: 'Konfigurationen' }).click();
  const rows = app.locator('.botlist-body tbody tr');
  test.skip(await rows.count() === 0, 'Keine gespeicherten DCA-Konfigurationen in bots.db');

  // First icon button of a row = "Ins Panel laden" (only loads, never writes).
  await rows.first().locator('button').first().click();

  await expect(app.locator('.dca-footer-status')).toContainText('Kerzen:', { timeout: 60_000 });
  await expectChartWithCandles(app);
  await expectNoBlazorError(app);
});

test('Konto: Verbindungsmodus und Server-Login', async ({ app }) => {
  await navigate(app, 'Konto', '/account');

  await expect(app.getByText('Konto & Trading-Verbindung')).toBeVisible();
  await expect(app.getByRole('button', { name: /server-konto/i })).toBeVisible();
  await expect(app.getByRole('button', { name: /anmelden/i })).toBeVisible();
  await expectNoBlazorError(app);
});

test('Markets: zurück zum Chart', async ({ app }) => {
  await navigate(app, 'Markets', '/');
  await expectChartWithCandles(app);
  await expectNoBlazorError(app);
});
