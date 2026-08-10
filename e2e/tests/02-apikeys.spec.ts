import { test, expect, Browser, Page } from '@playwright/test';
import { openSharedPage, closeSharedPage } from '../utils/browser';
import { selectMudOption, blur } from '../utils/mud';
import { MASTER_KEY_NAME, CHILD_KEY_NAME } from '../utils/constants';
import { loadScenario, ExchangeCredentials } from '../utils/scenario';

test.describe.configure({ mode: 'serial' });

async function addDemoKey(page: Page, name: string, creds: ExchangeCredentials) {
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
  await selectMudOption(dialog, 'Exchange', creds.exchange);
  await selectMudOption(dialog, 'Environment', 'demo');
  await dialog.getByLabel('API Key', { exact: true }).fill(creds.apiKey);
  await dialog.getByLabel('API Secret', { exact: true }).fill(creds.apiSecret);
  if (creds.passphrase) {
    await dialog.getByLabel('Passphrase', { exact: true }).fill(creds.passphrase);
  }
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

test.describe('02 - API key configuration (Master, Child)', () => {
  let browser: Browser;
  let page: Page;

  test.beforeAll(async () => {
    ({ browser, page } = await openSharedPage(true));
  });

  test.afterAll(async () => {
    await closeSharedPage(browser);
  });

  test('adds and validates the Master demo trading key', async () => {
    const scenario = loadScenario();
    await addDemoKey(page, MASTER_KEY_NAME, scenario.master);
  });

  test('adds and validates the Child demo trading key', async () => {
    const scenario = loadScenario();
    await addDemoKey(page, CHILD_KEY_NAME, scenario.child);
  });
});
