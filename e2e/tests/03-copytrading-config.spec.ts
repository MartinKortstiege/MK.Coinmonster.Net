import { test, expect, Browser, Page } from '@playwright/test';
import { openSharedPage, closeSharedPage } from '../utils/browser';
import { selectMudOption, scrollDialogToBottom, blur, clickAddButtonNear } from '../utils/mud';
import { MASTER_KEY_NAME, CHILD_KEY_NAME, COPY_GROUP_NAME } from '../utils/constants';
import { saveState } from '../utils/state';

test.describe.configure({ mode: 'serial' });

test.describe('03 - Copytrading configuration (group, link, default TP/SL)', () => {
  let browser: Browser;
  let page: Page;

  test.beforeAll(async () => {
    ({ browser, page } = await openSharedPage(true));
  });

  test.afterAll(async () => {
    await closeSharedPage(browser);
  });

  test('creates a Futures copy group with Test01 as Master', async () => {
    await page.goto('/copytrading');
    await clickAddButtonNear(page, 'Copy groups');

    await expect(page.getByText('Add copy group')).toBeVisible();
    await page.getByLabel('Name', { exact: true }).fill(COPY_GROUP_NAME);
    await selectMudOption(page, 'Master account', MASTER_KEY_NAME);
    await selectMudOption(page, 'Trading mode', 'Futures');
    await page.getByRole('button', { name: 'Ok' }).click();

    // The card body itself opens Positions (OpenPositions), not the Detail page - a separate "Edit" button
    // beside the card opens Detail (OpenGroup). See utils/nav.ts's gotoGroupDetail for the same distinction.
    const groupCard = page.locator('.mud-paper', { hasText: COPY_GROUP_NAME }).first();
    await expect(groupCard).toBeVisible();
    const editButton = groupCard.locator('xpath=..').getByRole('button', { name: 'Edit' });
    await editButton.click();

    await expect(page).toHaveURL(/\/copytrading\/\d+$/);
    const groupId = Number(page.url().match(/\/copytrading\/(\d+)$/)?.[1]);
    expect(groupId).toBeGreaterThan(0);
    saveState({ groupId });
  });

  test('adds Test02 as a Child link', async () => {
    await clickAddButtonNear(page, 'Child links');
    await expect(page.getByText('Add copy link')).toBeVisible();

    await selectMudOption(page, 'Child account', CHILD_KEY_NAME);
    await selectMudOption(page, 'Out-of-sync recovery', 'Automatic');
    await page.getByRole('button', { name: 'Ok' }).click();

    // Table cell renders "Bybit - {Name}" (exchange-prefixed), not the raw Name alone.
    await expect(page.getByRole('cell', { name: CHILD_KEY_NAME })).toBeVisible();
  });

  test('configures a default TP/SL fallback on the link and confirms it persists', async () => {
    const row = page.locator('tr', { hasText: CHILD_KEY_NAME });
    await row.getByRole('button', { name: 'Edit' }).click();
    await expect(page.getByText('Edit copy link')).toBeVisible();

    await scrollDialogToBottom(page);
    await page.getByLabel('Default TP %', { exact: true }).fill('5');
    await blur(page);
    await page.getByLabel('Default SL %', { exact: true }).fill('3');
    await blur(page);
    await page.getByRole('button', { name: 'Ok' }).click();

    // Reopen to confirm the values actually round-tripped through the server, not just the local form state.
    const row2 = page.locator('tr', { hasText: CHILD_KEY_NAME });
    await row2.getByRole('button', { name: 'Edit' }).click();
    await scrollDialogToBottom(page);
    await expect(page.getByLabel('Default TP %', { exact: true })).toHaveValue('5.0000');
    await expect(page.getByLabel('Default SL %', { exact: true })).toHaveValue('3.0000');
    await page.getByRole('button', { name: 'Cancel' }).click();
  });
});
