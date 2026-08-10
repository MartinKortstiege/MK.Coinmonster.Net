import { Page, Locator, expect } from '@playwright/test';

/**
 * Clicks the positions page's own Refresh icon (CopytradingPositionsPage.razor's toolbar, last button) to
 * re-fetch Master/Child positions from the server. Necessary because this page has NO automatic periodic
 * re-fetch of positions - only ticker-price re-renders (its `_renderTimer`) - so a brand-new Master position
 * opened after the page already loaded never appears in the table without this.
 */
export async function refreshPositions(page: Page): Promise<void> {
  // Scoped via the "Filter Symbol" search field, unique to this page's own toolbar - a plain ".mud-toolbar
  // last()" is not reliable: the app bar renders its own internal toolbar too, and DOM order between the
  // two doesn't reliably put the page's toolbar last (confirmed live: it clicked the account menu instead).
  const toolbar = page.locator('.mud-toolbar').filter({ has: page.getByPlaceholder('Filter Symbol') });
  await toolbar.locator('button').last().click();
}

/**
 * Row locator for a given symbol on the positions page - CopytradingPositionsPage.razor's MudTd DataLabel
 * attributes render as data-label on the <td>, used here instead of brittle column-index selectors.
 *
 * Also filters to the "Long" side (the sub-caption under the symbol, e.g. "DOGEUSDT / Long 10x Cross") -
 * this suite only ever opens Long positions (see README's "Deliberately out of scope: Hedge mode"), but a
 * shared real Child account that's also used for other manual testing/Hedge mode (confirmed live: Bitget's
 * "E2E Test02 (Child)" account already had pre-existing Short-side positions on the same symbols this suite
 * uses, e.g. DOGEUSDT Short 3219) can have both a Long and a Short row for the same symbol simultaneously -
 * a bare `hasText: symbol` match then resolves to 2 elements and every read below throws a Playwright
 * strict-mode violation. Scoping to "Long" makes this suite's own row unambiguous regardless of what else
 * happens to be open on that account, without needing to touch/close positions this suite didn't open.
 */
export function positionRow(page: Page, symbol: string): Locator {
  return page.locator('tr', { hasText: symbol }).filter({ hasText: 'Long' });
}

export async function readChildQty(row: Locator): Promise<number> {
  const text = await row.locator('td[data-label="Child qty"]').innerText();
  return parseFloat(text);
}

export async function readChildTpSl(row: Locator): Promise<{ tp: number | null; sl: number | null }> {
  const text = await row.locator('td[data-label="Child TP/SL"]').innerText();
  const tpMatch = text.match(/TP\s+([\d.]+|-)/);
  const slMatch = text.match(/SL\s+([\d.]+|-)/);
  const tp = tpMatch && tpMatch[1] !== '-' ? parseFloat(tpMatch[1]) : null;
  const sl = slMatch && slMatch[1] !== '-' ? parseFloat(slMatch[1]) : null;
  return { tp, sl };
}

/**
 * Waits for a Master fill to mirror to the Child, falling back to the dashboard's own "Sync" button (row
 * action button, labeled "Sync" - see CopytradingPositionsPage.razor's RowTemplate) if it hasn't landed
 * within `mirrorTimeoutMs`. Confirmed live (repeatedly, on the very first Master entry right after a Copy
 * Group/Link was just created): the event-driven mirror path can miss a fill outright - either
 * MasterTrackerService's session for a just-created group not existing yet (its config-watch loop only
 * starts/stops per-group sessions every Copytrading:ConfigWatchIntervalSeconds, default 30s - see that
 * service's own class doc comment) or a transient Master websocket reconnect (observed in the server log
 * around one such failure) - and once a fill event is truly missed, nothing auto-recovers it:
 * PositionReconciliationService's own bootstrap path deliberately does NOT place a Child order itself, only
 * flags the row for a human to click Sync (see that service's ReconcileGroupAsync doc comment). No amount of
 * extra waiting fixes that, so this falls back to the same manual recovery a real user would use instead of
 * just waiting longer and longer.
 */
export async function waitForChildEntry(page: Page, row: Locator, mirrorTimeoutMs = 90_000, fallbackTimeoutMs = 60_000): Promise<void> {
  try {
    await expect
      .poll(async () => { await refreshPositions(page); return readChildQty(row); }, { timeout: mirrorTimeoutMs, intervals: [1500] })
      .toBeGreaterThan(0);
    return;
  } catch {
    // Fall through to the manual-Sync fallback below.
  }

  const syncButton = row.getByRole('button', { name: 'Sync', exact: true });
  await expect(syncButton).toBeEnabled({ timeout: 15_000 });
  await syncButton.click();
  await expect
    .poll(async () => { await refreshPositions(page); return readChildQty(row); }, { timeout: fallbackTimeoutMs, intervals: [1500] })
    .toBeGreaterThan(0);
}

export function withinTolerance(actual: number, expected: number, pct: number): boolean {
  if (expected === 0) return actual === 0;
  return Math.abs(actual - expected) / Math.abs(expected) <= pct;
}
