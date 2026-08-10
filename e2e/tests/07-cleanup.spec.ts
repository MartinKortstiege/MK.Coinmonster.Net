import { test, expect, Browser, Page } from '@playwright/test';
import { openSharedPage, closeSharedPage } from '../utils/browser';
import { gotoGroupDetail } from '../utils/nav';
import { waitForSnackbar } from '../utils/mud';
import { createMasterClient, IMasterTradingClient } from '../utils/master-client';
import { loadScenario } from '../utils/scenario';
import { COPY_GROUP_NAME, CHILD_KEY_NAME, MASTER_KEY_NAME, SYMBOL, SYMBOL_2, SYMBOL_3 } from '../utils/constants';

test.describe.configure({ mode: 'serial' });
test.setTimeout(60_000);

test.describe('07 - Cleanup', () => {
  let browser: Browser;
  let page: Page;
  let master: IMasterTradingClient;

  test.beforeAll(async () => {
    ({ browser, page } = await openSharedPage(true));
    master = createMasterClient(loadScenario());
  });

  test.afterAll(async () => {
    await closeSharedPage(browser);
  });

  test('closes any remaining Master positions', async () => {
    // closeLong() is already a no-op if the symbol is flat - safe to call unconditionally for every symbol
    // any earlier spec may have opened.
    await master.closeLong(SYMBOL);
    await master.closeLong(SYMBOL_2);
    await master.closeLong(SYMBOL_3);
  });

  test('deletes the Copy Link and Copy Group', async () => {
    await gotoGroupDetail(page, COPY_GROUP_NAME);

    // gotoGroupDetail only waits for the URL to change, not for the group's own async Links fetch to
    // resolve - checking linkRow.count() immediately can race ahead of that and see zero rows even though
    // the link is really there (confirmed live: the link-row Delete button was still on the page a moment
    // later, right when the ambiguous page-wide 'Delete' locator below then matched both it and the group's
    // own Delete button). Waiting for the row first makes the count check trustworthy either way.
    const linkRow = page.locator('tr', { hasText: CHILD_KEY_NAME });
    await linkRow.first().waitFor({ state: 'visible', timeout: 10_000 }).catch(() => {});
    if (await linkRow.count() > 0) {
      await linkRow.getByRole('button', { name: 'Delete' }).click();
      await expect(page.getByText('Delete copy link?')).toBeVisible();
      await page.getByRole('button', { name: 'Ok' }).click();
      await expect(linkRow).toHaveCount(0);
    }

    await page.getByRole('button', { name: 'Delete', exact: true }).click();
    await expect(page.getByText('Delete copy group?')).toBeVisible();
    await page.getByRole('button', { name: 'Ok' }).click();

    // If open trades were still tracked, the app offers a "delete anyway" escalation instead of failing
    // silently (CopytradingGroupPage.razor's DeleteGroup) - handle it if it appears.
    const forceDialog = page.getByText('Delete anyway?');
    if (await forceDialog.isVisible({ timeout: 3_000 }).catch(() => false)) {
      await page.getByRole('button', { name: 'Ok' }).click();
    }

    await expect(page).toHaveURL(/\/copytrading$/);
    await expect(page.getByText(COPY_GROUP_NAME)).not.toBeVisible();
  });

  test('attempts to delete both API keys - blocked by recorded balance history, as expected', async () => {
    await page.goto('/config');
    // page.goto only waits for the URL to change, not for the page's own async GetApiKeysAsync fetch to
    // resolve - wait for the section heading first so the row-count check below isn't racing an empty table
    // (same class of bug as gotoGroupPositions/gotoGroupDetail's own doc comments describe).
    await page.locator('h6', { hasText: 'API keys' }).waitFor();

    for (const name of [MASTER_KEY_NAME, CHILD_KEY_NAME]) {
      const row = page.locator('tr', { hasText: name });
      if (await row.count() === 0) continue;
      await row.getByRole('button', { name: 'Delete' }).click();
      await expect(page.getByText('Delete API key?')).toBeVisible();
      await page.getByRole('button', { name: 'Ok' }).click();

      // Both Test01 and Test02 accumulated real balance snapshots via the app's own routine background
      // balance polling over the course of this whole suite - a key with ANY recorded UserBalances history
      // can never be hard-deleted (FK_UserBalances_UserApiKeys_ApiKeyId; confirmed live and now returns a
      // graceful ApiErrors.ApiKeyHasHistory instead of an unhandled 500 - see ApiKeysController.DeleteAsync).
      // This isn't specific to Copytrading and isn't something this suite can or should work around, so the
      // correct assertion here is that deletion is cleanly refused, not that the row disappears.
      const snackbarText = await waitForSnackbar(page);
      expect(snackbarText).toContain('cannot be deleted');
      await expect(row).toHaveCount(1);
    }
  });
});
