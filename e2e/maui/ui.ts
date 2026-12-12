import { expect } from './fixtures';
import type { Page } from '@playwright/test';

const IS_LOADING = `[...document.querySelectorAll('[id^="tcp-chart-"] span')].some(s => /^Lade .*\\.\\.\\.$/.test(s.innerText.trim()))`;
const IS_READY = `!!document.querySelector('[id^="tcp-chart-"] canvas') && !(${IS_LOADING})`;
// The bridge keeps references of disposed charts; only panes still in the DOM count, the newest wins.
const CANDLE_COUNT = `(() => {
  const map = window.lightweightChartsBlazor?.storedReferencesMap;
  const panes = map ? [...map.values()].filter(o => o && typeof o.getSeries === 'function' && o.getHTMLElement?.()?.isConnected !== false) : [];
  let n = 0;
  for (const p of panes) for (const s of p.getSeries()) if (s.seriesType() === 'Candlestick') n = s.data().length;
  return n;
})()`;

export const symbolInput = (page: Page) => page.locator('input').first();

export async function expectChartWithCandles(page: Page) {
  await expect.poll(() => page.evaluate(IS_READY), { timeout: 60_000 }).toBe(true);
  await expect.poll(() => page.evaluate(CANDLE_COUNT), { timeout: 30_000 }).toBeGreaterThan(0);
}

export async function expectNoBlazorError(page: Page) {
  await expect(page.locator('#blazor-error-ui')).toBeHidden();
}

/** Clicks a symbol in the chart's watchlist - the visible element with exactly that text (the list loads after the page). */
export async function clickWatchlistSymbol(page: Page, symbol: string) {
  const click = `(() => {
    const el = [...document.querySelectorAll('*')].find(e => e.children.length === 0 && e.offsetParent !== null && e.textContent.trim() === ${JSON.stringify(symbol)});
    if (!el) return false;
    el.click();
    return true;
  })()`;
  await expect.poll(() => page.evaluate(click), { message: `${symbol} in der Watchlist`, timeout: 60_000 }).toBe(true);
}

export async function pickWatchlistSymbol(page: Page, symbol: string) {
  await clickWatchlistSymbol(page, symbol);
  await expect(symbolInput(page)).toHaveValue(symbol, { timeout: 30_000 });
  await expectChartWithCandles(page);
}

export async function navigate(page: Page, link: string, pathname: string) {
  await page.getByRole('link', { name: link, exact: true }).click();
  await expect.poll(() => new URL(page.url()).pathname).toBe(pathname);
}
