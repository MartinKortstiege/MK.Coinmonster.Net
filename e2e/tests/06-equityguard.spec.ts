import { test, expect, Browser, Page } from '@playwright/test';
import { openSharedPage, closeSharedPage } from '../utils/browser';
import { gotoGroupDetail, gotoGroupPositions } from '../utils/nav';
import { positionRow, readChildQty, refreshPositions, waitForChildEntry } from '../utils/positions';
import { setMudSwitchAfter, scrollDialogToBottom, blur } from '../utils/mud';
import { createMasterClient, IMasterTradingClient } from '../utils/master-client';
import { loadScenario } from '../utils/scenario';
import { hasEquityGuardTriggeredEntry } from '../utils/db';
import { loadState } from '../utils/state';
import { COPY_GROUP_NAME, CHILD_KEY_NAME, SYMBOL } from '../utils/constants';

// Deliberately much bigger than the shared ORDER_SIZE_USDT - confirmed live (server logs, both this test's
// own runs and the real EquityGuardWarning/-Triggered history in logs/copymanager-*.log) that
// Bybit Demo Trading's DOGEUSDT feed can go 5+ minutes without ever producing so much as a 0.009 USDT dip on
// a 40 USDT position; EquityGuardService only ever reacts to the Child position's real UnrealizedPnl (not a
// synthetic value this suite controls - see CheckLinkAsync's own doc comment), so the only lever available
// here is position size and how long the poll below is willing to wait. Even 3000 and 20000 USDT notional
// were confirmed live to still occasionally not trigger within a 400s/~13-sweep window - this account's Test
// group is one of several this Runtime instance's background services sweep every cycle, and a slow REST
// round-trip against an unrelated group can push a given sweep's timing around too, on top of the price
// itself. Sized up further and given a much longer window; this test is meant to be run deliberately, not on
// every commit, and is allowed to take a while.
const EQUITYGUARD_ORDER_SIZE_USDT = parseFloat(process.env.E2E_EQUITYGUARD_ORDER_SIZE_USDT ?? '100000');

test.describe.configure({ mode: 'serial' });
// EquityGuardService's default poll interval is 30s (Copytrading:EquityGuardIntervalSeconds) - this suite
// deliberately does not touch server config to speed that up, so this spec needs real headroom.
test.setTimeout(1_000_000);

test.describe('06 - Equityguard: trigger and reactivate', () => {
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

  test('enables Equityguard with a trivially small threshold, opens a position, and waits for it to trigger', async () => {
    await gotoGroupDetail(page, COPY_GROUP_NAME);
    const linkRow = page.locator('tr', { hasText: CHILD_KEY_NAME });
    await linkRow.getByRole('button', { name: 'Edit' }).click();
    await expect(page.getByText('Edit copy link')).toBeVisible();

    await scrollDialogToBottom(page);
    await setMudSwitchAfter(page, 'Equityguard', 'Enabled', true); // the section's own switch, not the link's top-level "Enabled"
    // Deliberately tiny, not a realistic risk threshold - but NOT a guaranteed-instant trigger either:
    // EquityGuardService only fires once it observes the Child's real UnrealizedPnl already negative
    // (CheckLinkAsync returns immediately if unrealizedPnl >= 0 - see that method's own doc comment), and
    // right after a fresh Market fill that dips negative from spread alone about as often as it doesn't
    // (observed live across many entries this session: sometimes -0.01, sometimes +0.01, essentially a coin
    // flip at any given 30s sweep). The wide poll window below (many sweep cycles) and the larger
    // EQUITYGUARD_ORDER_SIZE_USDT (bigger $ swing per bp of price move) make a breach highly likely without
    // needing to fake or read Child PnL directly from the test.
    await page.getByLabel('Max. loss (USDT)', { exact: true }).fill('0.01');
    await blur(page);
    await page.getByRole('button', { name: 'Ok' }).click();

    await gotoGroupPositions(page, COPY_GROUP_NAME);
    await master.openLong(SYMBOL, EQUITYGUARD_ORDER_SIZE_USDT);

    const row = positionRow(page, SYMBOL);
    await expect
      .poll(async () => { await refreshPositions(page); return row.count(); }, { timeout: 150_000, intervals: [1500] })
      .toBeGreaterThan(0);
    // waitForChildEntry, not a plain poll - confirmed live (same gap 04-copy-execution.spec.ts's own comment
    // documents): the event-driven mirror can miss a fill outright with nothing to auto-recover it, and this
    // test's own large EQUITYGUARD_ORDER_SIZE_USDT entry is just as exposed to that as any other. Falls back
    // to the dashboard's own Sync button instead of failing outright when the mirror alone doesn't land it.
    await waitForChildEntry(page, row);

    // Poll across many of EquityGuardService's own 30s sweep cycles - CopyingStopped/the banner are only
    // loaded once per page load (CopytradingPositionsPage.razor), not pushed live via the stream, so each
    // iteration needs a fresh load. Deliberately re-navigates via gotoGroupPositions (UI clicks through
    // /copytrading), NOT page.reload(): confirmed live that a plain reload can land on this app's known
    // Blazor WASM SPA hydration quirk (blank content area - see gotoGroupPositions's own doc comment) just as
    // easily as a direct page.goto() does, which would read as "banner not visible" and fail the assertion
    // even on an iteration where EquityGuardService had already triggered.
    // Wide window: confirmed live across repeated runs that even at EQUITYGUARD_ORDER_SIZE_USDT=3000 the
    // actual trigger latency varies hugely sweep-to-sweep (observed live: once at t+36s, once at t+260s) -
    // CheckLinkAsync only acts on whichever sweep happens to observe a negative UnrealizedPnl, and a real
    // price feed doesn't guarantee that on any particular one of its 30s samples.
    await expect
      .poll(
        async () => {
          await gotoGroupPositions(page, COPY_GROUP_NAME);
          // gotoGroupPositions only waits for the URL to change, not for the page's own async group/link
          // fetch to resolve - without this, an immediate isVisible() check below can race ahead of that
          // fetch and read a false "not visible" on every single iteration, even once CopyingStopped is
          // really true server-side (observed live: DB/journal confirmed a trigger at t+25s, yet this poll
          // still reported false through its entire window). "Filter Symbol" only renders once the page's
          // own data has loaded, so waiting for it first is a reliable proxy for "safe to read the banner now".
          await page.getByPlaceholder('Filter Symbol').waitFor({ state: 'visible', timeout: 15_000 });
          return page.getByText('Copying gestoppt').isVisible();
        },
        { timeout: 600_000, intervals: [15_000] },
      )
      .toBe(true);

    const groupId = loadState().groupId;
    expect(groupId).toBeTruthy();
    expect(hasEquityGuardTriggeredEntry(groupId!)).toBe(true);

    // The Child position must have been force-closed by Equityguard itself, not left dangling.
    const rowAfter = positionRow(page, SYMBOL);
    if (await rowAfter.count() > 0) {
      expect(await readChildQty(rowAfter)).toBe(0);
    }
  });

  test('reactivating clears "Copying stopped" without touching the Equityguard settings', async () => {
    const reactivateButton = page.getByRole('button', { name: 'Reaktivieren' });
    await expect(reactivateButton).toBeVisible();
    await reactivateButton.click();

    await expect(page.getByText('Copying gestoppt')).not.toBeVisible();

    // Turn Equityguard back off so it doesn't interfere with 07-cleanup.spec.ts's own position closes.
    await gotoGroupDetail(page, COPY_GROUP_NAME);
    const linkRow = page.locator('tr', { hasText: CHILD_KEY_NAME });
    await linkRow.getByRole('button', { name: 'Edit' }).click();
    await scrollDialogToBottom(page);
    await setMudSwitchAfter(page, 'Equityguard', 'Enabled', false);
    await page.getByRole('button', { name: 'Ok' }).click();
  });
});
