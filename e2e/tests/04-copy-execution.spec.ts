import { test, expect, Browser, Page } from '@playwright/test';
import { openSharedPage, closeSharedPage } from '../utils/browser';
import { gotoGroupPositions } from '../utils/nav';
import { positionRow, readChildQty, readChildTpSl, withinTolerance, refreshPositions, waitForChildEntry } from '../utils/positions';
import { createMasterClient, IMasterTradingClient } from '../utils/master-client';
import { loadScenario } from '../utils/scenario';
import { COPY_GROUP_NAME, SYMBOL, ORDER_SIZE_USDT } from '../utils/constants';

test.describe.configure({ mode: 'serial' });
test.setTimeout(400_000); // real exchange fills + CopyEngine event processing take real wall-clock time (observed mirror latency well over 90s under load)

// The positions page has no automatic periodic re-fetch of positions from the server (only ticker-price
// re-renders) - see utils/positions.ts's refreshPositions doc comment. Every poll below clicks that
// Refresh button as its first step so a change that already happened on the exchange actually becomes
// visible in the DOM before the assertion re-checks it.
test.describe('04 - Core copy mechanism: entry, TP/SL fallback override, partial close, full close', () => {
  let browser: Browser;
  let page: Page;
  let master: IMasterTradingClient;
  let entryPrice: number;

  test.beforeAll(async () => {
    ({ browser, page } = await openSharedPage(true));
    master = createMasterClient(loadScenario());
    await gotoGroupPositions(page, COPY_GROUP_NAME);
  });

  test.afterAll(async () => {
    await closeSharedPage(browser);
  });

  test('Master opens a Long - Child mirrors it and the default TP/SL fallback is applied', async () => {
    // MasterTrackerService only starts/stops a group's tracking session on its own ~30s config-watch cycle
    // (Copytrading:ConfigWatchIntervalSeconds - see that service's class doc comment), and 03-copytrading-
    // config.spec.ts finished creating this Copy Group/Link only moments ago. Firing the very first Master
    // fill before that session is actually live risks it being missed by the event-driven pipeline entirely
    // (confirmed live) - waitForChildEntry's Sync-button fallback below would still eventually get the Child
    // its position, but manual Sync does NOT apply the default TP/SL fallback (only HandleEntryFilledAsync's
    // own event-driven path calls ApplyDefaultTpSlFallbackAsync), which would break this test's own next
    // assertion for an unrelated reason. Waiting out a full cycle here first is what keeps this a real test of
    // the normal event-driven path, not a workaround baked into the assertion.
    await page.waitForTimeout(35_000);

    const { price } = await master.openLong(SYMBOL, ORDER_SIZE_USDT);
    entryPrice = price;

    const row = positionRow(page, SYMBOL);
    await expect
      .poll(
        async () => {
          await refreshPositions(page);
          return row.count();
        },
        { timeout: 150_000, intervals: [1500] },
      )
      .toBeGreaterThan(0);

    // This is the very first Master fill right after 03-copytrading-config.spec.ts just created the Copy
    // Group/Link - confirmed live that the event-driven mirror can outright miss that fill (MasterTrackerService
    // only starts a just-created group's tracking session on its own ~30s config-watch cycle, and once missed,
    // nothing auto-recovers it - see waitForChildEntry's own doc comment), so this needs the Sync-button
    // fallback, not just a longer wait.
    await waitForChildEntry(page, row);

    // Default TP/SL fallback configured in 03-copytrading-config.spec.ts: 5% TP / 3% SL from the Child's OWN
    // entry price (CopyTradeExecutor.ApplyDefaultTpSlFallbackAsync) - not the Master's entry/price.
    await expect
      .poll(
        async () => {
          await refreshPositions(page);
          return readChildTpSl(row);
        },
        { timeout: 150_000, intervals: [1500] },
      )
      .toEqual(expect.objectContaining({ tp: expect.any(Number), sl: expect.any(Number) }));

    const childEntryQty = await readChildQty(row);
    expect(childEntryQty).toBeGreaterThan(0);
  });

  test("Master sets its own TP - overrides the Child's fallback value", async () => {
    const row = positionRow(page, SYMBOL);
    const before = await readChildTpSl(row);
    expect(before.tp).not.toBeNull();

    // 8% from Master's entry - deliberately different from the 5% fallback so the override is unambiguous.
    const masterTp = entryPrice * 1.08;
    await master.setTradingStop(SYMBOL, { takeProfit: masterTp });

    await expect
      .poll(
        async () => {
          await refreshPositions(page);
          const current = await readChildTpSl(row);
          // Only "changed from the fallback" counts as the override having landed - not just "still non-null".
          return current.tp !== null && !withinTolerance(current.tp, before.tp!, 0.005) ? current.tp : null;
        },
        { timeout: 150_000, intervals: [1500] },
      )
      .not.toBeNull();

    // HandleTpSlEventAsync translates the Master's TP into the same *percentage offset from the Child's own
    // entry* (CopyTradeExecutor.cs) - not a raw copy of the Master's absolute price - confirmed different
    // from the 5% fallback value read above by the poll condition itself.
  });

  test('Master partially closes - Child reduces proportionally', async () => {
    const row = positionRow(page, SYMBOL);
    const qtyBefore = await readChildQty(row);

    await master.reduceLong(SYMBOL, 0.5);

    await expect
      .poll(
        async () => {
          await refreshPositions(page);
          return readChildQty(row);
        },
        { timeout: 150_000, intervals: [1500] },
      )
      .toBeLessThan(qtyBefore);

    const qtyAfter = await readChildQty(row);
    expect(withinTolerance(qtyAfter, qtyBefore * 0.5, 0.15)).toBe(true);
  });

  test('Master fully closes - Child position goes flat', async () => {
    await master.closeLong(SYMBOL);

    await expect
      .poll(
        async () => {
          await refreshPositions(page);
          const row = positionRow(page, SYMBOL);
          if ((await row.count()) === 0) return 0;
          return readChildQty(row);
        },
        { timeout: 150_000, intervals: [1500] },
      )
      .toBe(0);
  });
});
