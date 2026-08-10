import { test, expect, Browser, Page } from '@playwright/test';
import { openSharedPage, closeSharedPage } from '../utils/browser';
import { gotoGroupPositions, gotoGroupDetail } from '../utils/nav';
import { positionRow, readChildQty, refreshPositions, waitForChildEntry } from '../utils/positions';
import { setMudSwitch } from '../utils/mud';
import { createMasterClient, IMasterTradingClient } from '../utils/master-client';
import { loadScenario } from '../utils/scenario';
import { isSymbolCopyingStopped } from '../utils/db';
import { loadState } from '../utils/state';
import { COPY_GROUP_NAME, CHILD_KEY_NAME, SYMBOL, SYMBOL_2, SYMBOL_3, ORDER_SIZE_USDT } from '../utils/constants';

test.describe.configure({ mode: 'serial' });
test.setTimeout(500_000); // observed mirror latency well over 90s under load in this environment

// See 04-copy-execution.spec.ts's own note: the positions page never auto-refetches positions, every poll
// below clicks Refresh as its first step.

test.describe('05 - Stop-copying: per-position and link-wide', () => {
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

  test('per-position stop-copying: blocks enlarges on that symbol only, unrelated symbols still copy', async () => {
    await gotoGroupPositions(page, COPY_GROUP_NAME);

    await master.openLong(SYMBOL, ORDER_SIZE_USDT);
    const row = positionRow(page, SYMBOL);
    await expect
      .poll(async () => { await refreshPositions(page); return row.count(); }, { timeout: 150_000, intervals: [1500] })
      .toBeGreaterThan(0);
    // Falls back to the dashboard's own "Sync" button if the event-driven mirror doesn't land - this test
    // doesn't depend on the default TP/SL fallback (unlike 04-copy-execution.spec.ts's own entry test), so
    // that fallback's one caveat (manual sync doesn't apply it) doesn't matter here.
    await waitForChildEntry(page, row);
    const qtyBeforeBlock = await readChildQty(row);

    // Last action button in the row is the pause/resume icon (Close, Copy, History, Pause/Resume - see
    // CopytradingPositionsPage.razor's RowTemplate action order). ToggleSymbolStoppedAsync's own onSuccess
    // already reloads positions, no extra refresh needed right after this click.
    await row.locator('button').last().click();
    // A fixed sleep here isn't safe under load (confirmed live: the very next Master enlarge landed a
    // "SymbolCopyingStopped" block miss - qty ended up doubled - because the block wasn't committed
    // server-side yet when the fill event arrived) - wait for the CopyLinkSymbolBlocks row itself instead.
    const groupId = loadState().groupId!;
    await expect.poll(() => isSymbolCopyingStopped(groupId, SYMBOL), { timeout: 15_000, intervals: [500] }).toBe(true);

    await master.openLong(SYMBOL, ORDER_SIZE_USDT); // enlarge - should be silently rejected for this symbol
    // A second Master trade on a totally different symbol must still mirror normally - proves the block is
    // scoped to (link, SYMBOL, side) only, not the whole link.
    await master.openLong(SYMBOL_2, ORDER_SIZE_USDT);

    const row2 = positionRow(page, SYMBOL_2);
    await expect
      .poll(async () => { await refreshPositions(page); return row2.count(); }, { timeout: 150_000, intervals: [1500] })
      .toBeGreaterThan(0);
    await expect
      .poll(async () => { await refreshPositions(page); return readChildQty(row2); }, { timeout: 150_000, intervals: [1500] })
      .toBeGreaterThan(0);

    // Give the (deliberately blocked) enlarge every chance to have gone through before asserting it didn't.
    await refreshPositions(page);
    await page.waitForTimeout(8_000);
    await refreshPositions(page);
    const qtyAfterBlockedEnlarge = await readChildQty(row);
    expect(qtyAfterBlockedEnlarge).toBe(qtyBeforeBlock);

    // Resume - lift the block. The blocked enlarge above already left Master and Child out of sync (Master's
    // real exchange position grew, Child's never did), which flags link.RequiresManualSync - and with
    // OutOfSyncRecoveryMode=Automatic (configured in 03-copytrading-config.spec.ts), a further live Master
    // entry event while that flag is set only mirrors if its fill price happens to be strictly better than
    // Master's current average entry price (CopyTradeExecutor.EvaluateAutomaticRecoveryAsync) - a real market
    // condition this test can't force deterministically (observed live to hang indefinitely waiting for a
    // price move that may never come). The dashboard's own "Sync" button (CanCopy/SyncAsync in
    // CopytradingPositionsPage.razor) is the deterministic, price-independent way a real user resolves this -
    // use that instead of relying on timing/market luck.
    await row.locator('button').last().click();
    await page.waitForTimeout(1000);
    await refreshPositions(page);
    const syncButton = row.getByRole('button', { name: 'Sync', exact: true });
    await expect(syncButton).toBeEnabled({ timeout: 30_000 });
    await syncButton.click();
    await expect
      .poll(async () => { await refreshPositions(page); return readChildQty(row); }, { timeout: 30_000, intervals: [1500] })
      .toBeGreaterThan(qtyAfterBlockedEnlarge);

    await master.closeLong(SYMBOL);
    await master.closeLong(SYMBOL_2);
  });

  test('link-wide "Copying stopped" blocks every new entry on the child until turned off again', async () => {
    await gotoGroupDetail(page, COPY_GROUP_NAME);
    const linkRow = page.locator('tr', { hasText: CHILD_KEY_NAME });
    await linkRow.getByRole('button', { name: 'Edit' }).click();
    await expect(page.getByText('Edit copy link')).toBeVisible();

    await setMudSwitch(page, 'Copying stopped', true);
    await page.getByRole('button', { name: 'Ok' }).click();

    await gotoGroupPositions(page, COPY_GROUP_NAME);
    await expect(page.getByText('Copying gestoppt')).toBeVisible();

    await master.openLong(SYMBOL_3, ORDER_SIZE_USDT);
    await refreshPositions(page);
    await page.waitForTimeout(10_000); // give CopyEngine every chance to (incorrectly) mirror it
    await refreshPositions(page);
    const blockedRow = positionRow(page, SYMBOL_3);
    if (await blockedRow.count() > 0) {
      expect(await readChildQty(blockedRow)).toBe(0);
    }

    // Turn it back off via the same switch (equivalent to the "Reaktivieren" banner button tested implicitly
    // here through the dialog instead).
    await gotoGroupDetail(page, COPY_GROUP_NAME);
    const linkRow2 = page.locator('tr', { hasText: CHILD_KEY_NAME });
    await linkRow2.getByRole('button', { name: 'Edit' }).click();
    await setMudSwitch(page, 'Copying stopped', false);
    await page.getByRole('button', { name: 'Ok' }).click();

    await gotoGroupPositions(page, COPY_GROUP_NAME);
    await expect(page.getByText('Copying gestoppt')).not.toBeVisible();

    // The Master entry placed *while* copying was stopped was correctly rejected outright (no backfill/
    // catch-up mechanism - CopyLink.CopyingStopped just silently skips HandleEntryFilledAsync while it's
    // set, see CopyTradeExecutor.cs), so it's still not mirrored at this point even though the block is now
    // lifted - and with OutOfSyncRecoveryMode=Automatic (03-copytrading-config.spec.ts), a further live entry
    // event only self-heals if its fill price happens to beat Master's current average price - not
    // deterministic (see the per-position test above's own note on this same mechanism). The dashboard's
    // "Sync" button is the deterministic, price-independent way a real user resolves this gap - use that
    // instead of waiting on/forcing another live entry.
    const row3 = positionRow(page, SYMBOL_3);
    await expect.poll(async () => { await refreshPositions(page); return row3.count(); }, { timeout: 30_000, intervals: [1500] }).toBeGreaterThan(0);
    const syncButton3 = row3.getByRole('button', { name: 'Sync', exact: true });
    await expect(syncButton3).toBeEnabled({ timeout: 30_000 });
    await syncButton3.click();
    // 60s, not 30s - matches waitForChildEntry's own fallback window elsewhere in this suite. A manual sync
    // places a real order and waits for it to confirm-fill before the UI reflects it, which can take longer
    // than 30s under load (confirmed live - see the VolumeCalculator.RoundToSymbolStepAsync cache-key fix in
    // CopyTradeExecutor.SyncChildToMasterAsync for the real bug this window was also masking).
    await expect
      .poll(async () => { await refreshPositions(page); return readChildQty(row3); }, { timeout: 60_000, intervals: [1500] })
      .toBeGreaterThan(0);

    await master.closeLong(SYMBOL_3);
  });
});
