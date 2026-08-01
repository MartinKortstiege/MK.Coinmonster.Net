import { test, expect, Browser, Page } from '@playwright/test';
import { openSharedPage, closeSharedPage } from '../utils/browser';
import { selectMudOption, blur } from '../utils/mud';
import { MASTER_KEY_NAME, CHILD_KEY_NAME } from '../utils/constants';

test.describe.configure({ mode: 'serial' });

async function addBybitDemoKey(page: Page, name: string, apiKey: string, apiSecret: string) {
  await page.goto('/config');
  await page.locator('h6', { hasText: 'API keys' }).waitFor();

  const addButton = page.locator('div[role="toolbar"]', { hasText: 'API keys' }).locator('button').last();
  await addButton.click();

  // Scoped to the dialog itself from here on - once a row for an already-added key exists in the table
  // behind it, that row has its own identically-named "Validate" button that an unscoped page-wide locator
  // would otherwise collide with. Filtered specifically to "Add API key" (not just role=dialog) because
  // Validate briefly opens a second, untitled LoadingDialog on top of this one - without the filter, a
  // generic role=dialog locator would intermittently resolve to both at once.
  const dialog = page.getByRole('dialog').filter({ hasText: 'Add API key' });
  await expect(dialog.getByText('Add API key')).toBeVisible();
  await dialog.getByLabel('Name', { exact: true }).fill(name);
  await selectMudOption(dialog, 'Exchange', 'Bybit');
  await selectMudOption(dialog, 'Environment', 'demo');
  await dialog.getByLabel('API Key', { exact: true }).fill(apiKey);
  await dialog.getByLabel('API Secret', { exact: true }).fill(apiSecret);
  // MudTextField's @bind-Value (without Immediate="true", which this dialog's fields don't set) commits on
  // blur/change, not on every keystroke - Playwright's fill() alone never blurs, so without this the last
  // field filled before a button-state check can still read as empty/stale.
  await blur(page);

  await dialog.getByRole('button', { name: 'Validate' }).click();
  // Validate shows an untitled LoadingDialog that flips to "OK"/"Invalid" then auto-closes ~2.5s later
  // (ApiKeyDialog.razor's Validate()) - wait on the concrete outcome (the Ok button becoming enabled)
  // rather than racing that dialog's own timers.
  const okButton = dialog.getByRole('button', { name: 'Ok' });
  await expect(okButton).toBeEnabled({ timeout: 15_000 });
  await okButton.click();

  await expect(page.getByRole('cell', { name, exact: true })).toBeVisible();
}

test.describe('02 - API key configuration (Test01 Master, Test02 Child)', () => {
  let browser: Browser;
  let page: Page;

  test.beforeAll(async () => {
    ({ browser, page } = await openSharedPage(true));
  });

  test.afterAll(async () => {
    await closeSharedPage(browser);
  });

  test('adds and validates the Test01 (Master) Bybit demo trading key', async () => {
    const key = process.env.Bybit_API_KEY_TEST01_DEMO;
    const secret = process.env.Bybit_API_SECRET_TEST01_DEMO;
    if (!key || !secret) throw new Error('Bybit_API_KEY_TEST01_DEMO / Bybit_API_SECRET_TEST01_DEMO must be set');
    await addBybitDemoKey(page, MASTER_KEY_NAME, key, secret);
  });

  test('adds and validates the Test02 (Child) Bybit demo trading key', async () => {
    const key = process.env.Bybit_API_KEY_TEST02_DEMO;
    const secret = process.env.Bybit_API_SECRET_TEST02_DEMO;
    if (!key || !secret) throw new Error('Bybit_API_KEY_TEST02_DEMO / Bybit_API_SECRET_TEST02_DEMO must be set');
    await addBybitDemoKey(page, CHILD_KEY_NAME, key, secret);
  });
});
