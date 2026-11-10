import { Browser, BrowserContext, Page, chromium } from '@playwright/test';
import * as path from 'path';
import { loadState } from './state';

/**
 * Every spec file drives a single shared Page across its whole serial test.describe block (the recommended
 * Playwright pattern for a stateful, ordered flow like this one - see each spec's own beforeAll/afterAll).
 * `authenticated=true` logs in fresh via the real login form, using the credentials 01-auth.spec.ts saved to
 * state.ts - a login takes ~1s, so re-driving it once per spec *file* is cheap and avoids a real failure
 * mode a storageState/localStorage-JWT-reuse approach had: this app's JWT lifetime is only ~15 minutes
 * (confirmed via a captured token's exp-nbf during this suite's own development), so a storageState
 * captured once by 01-auth would silently go stale by the time later specs ran, especially while
 * iterating/debugging. Fresh-logging-in per file sidesteps that entirely.
 */
export async function openSharedPage(authenticated: boolean): Promise<{ browser: Browser; context: BrowserContext; page: Page }> {
  // Docker run: the UI is served as http://web:7401, which Chromium wouldn't treat as a secure context.
  const secureOrigins = process.env.E2E_SECURE_ORIGINS;
  // Own launch, so playwright.config's headless/trace/video settings don't apply here - E2E_* env vars do.
  const reportDir = process.env.E2E_REPORT_DIR;
  const browser = await chromium.launch({
    headless: !process.env.E2E_HEADED,
    slowMo: Number(process.env.E2E_SLOWMO ?? 0),
    args: secureOrigins ? [`--unsafely-treat-insecure-origin-as-secure=${secureOrigins}`] : [],
  });
  const context = await browser.newContext({
    baseURL: process.env.E2E_BASE_URL ?? 'https://localhost:7301',
    ignoreHTTPSErrors: true,
    viewport: { width: 1600, height: 900 },
    recordVideo: reportDir ? { dir: path.join(reportDir, 'videos'), size: { width: 1600, height: 900 } } : undefined,
  });
  const page = await context.newPage();

  if (authenticated) {
    const { email, password } = loadState();
    if (!email || !password) {
      throw new Error('No saved credentials in .auth/state.json - run 01-auth.spec.ts at least once first.');
    }
    await page.goto('/login');
    await page.locator('input[type="text"]').fill(email);
    await page.locator('input[type="password"]').fill(password);
    await page.getByRole('button', { name: 'Login' }).click();
    await page.waitForURL('/', { timeout: 15_000 });
  }

  return { browser, context, page };
}

export async function closeSharedPage(browser: Browser): Promise<void> {
  await browser.close();
}
