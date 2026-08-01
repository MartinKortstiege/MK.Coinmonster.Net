import { test, expect, Browser, Page } from '@playwright/test';
import { openSharedPage, closeSharedPage } from '../utils/browser';
import { gotoGroupPositions } from '../utils/nav';
import { positionRow, readChildQty, readChildTpSl, withinTolerance, refreshPositions } from '../utils/positions';
import { createTest01MasterClient, BybitClient } from '../utils/bybit-client';
import { COPY_GROUP_NAME, SYMBOL, ORDER_SIZE_USDT } from '../utils/constants';

test.describe.configure({ mode: 'serial' });
test.setTimeout(240_000); // real exchange fills + CopyEngine event processing take real wall-clock time (observed up to ~90s mirror latency under load)

// The positions page has no automatic periodic re-fetch of positions from the server (only ticker-price
// re-renders) - see utils/positions.ts's refreshPositions doc comment. Every poll below clicks that
// Refresh button as its first step so a change that already happened on the exchange actually becomes
// visible in the DOM before the assertion re-checks it.
test.describe('04 - Core copy mechanism: entry, TP/SL fallback override, partial close, full close', () => {
  let browser: Browser;
  let page: Page;
  let master: BybitClient;
  let entryPrice: number;

  test.beforeAll(async () => {
    ({ browser, page } = await openSharedPage(true));
    master = createTest01MasterClient();
    await gotoGroupPositions(page, COPY_GROUP_NAME);
  });

  test.afterAll(async () => {
    await closeSharedPage(browser);
  });

  test('Master opens a Long - Child mirrors it and the default TP/SL fallback is applied', async () => {
    const { price } = await master.openLong(SYMBOL, ORDER_SIZE_USDT);
    entryPrice = price;

    const row = positionRow(page, SYMBOL);
    await expect
      .poll(
        async () => {
          await refreshPositions(page);
          return row.count();
        },
        { timeout: 90_000, intervals: [1500] },
      )
      .toBeGreaterThan(0);

    await expect
      .poll(
        async () => {
          await refreshPositions(page);
          return readChildQty(row);
        },
        { timeout: 90_000, intervals: [1500] },
      )
      .toBeGreaterThan(0);

    // Default TP/SL fallback configured in 03-copytrading-config.spec.ts: 5% TP / 3% SL from the Child's OWN
    // entry price (CopyTradeExecutor.ApplyDefaultTpSlFallbackAsync) - not the Master's entry/price.
    await expect
      .poll(
        async () => {
          await refreshPositions(page);
          return readChildTpSl(row);
        },
        { timeout: 20_000, intervals: [1500] },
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
        { timeout: 90_000, intervals: [1500] },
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
        { timeout: 90_000, intervals: [1500] },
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
        { timeout: 90_000, intervals: [1500] },
      )
      .toBe(0);
  });
});
