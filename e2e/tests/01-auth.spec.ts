import { test, expect, Browser, Page } from '@playwright/test';
import { openSharedPage, closeSharedPage } from '../utils/browser';
import { getLatestPasswordResetToken } from '../utils/db';
import { saveState, clearState } from '../utils/state';

test.describe.configure({ mode: 'serial' });

test.describe('01 - Registration, logout, login, password reset', () => {
  let browser: Browser;
  let page: Page;

  const email = `e2e-${Date.now()}@example.com`;
  const password = `E2eTest-${Date.now()}!`;
  const newPassword = `E2eTest-Reset-${Date.now()}!`;

  test.beforeAll(async () => {
    clearState();
    ({ browser, page } = await openSharedPage(false));
  });

  test.afterAll(async () => {
    await closeSharedPage(browser);
  });

  test('registers a new user and is logged in automatically', async () => {
    await page.goto('/register');
    const inputs = page.locator('input');
    await inputs.nth(0).fill(email); // HelperText="email" - no <label>, plain MudTextField
    await inputs.nth(1).fill(password); // HelperText="password"
    await inputs.nth(2).fill(password); // HelperText="password again"
    await page.getByRole('button', { name: 'Register' }).click();

    // RequireEmailConfirmation=false on this instance - Register returns a Jwt directly and the app
    // navigates straight to "/" (Register.razor:91-96), no confirmation step to wait for.
    // Home.razor redirects "/" -> "/futures/dashboard" client-side (NavigateTo(..., replace: true)) - every
    // post-login/register/reset NavigateTo("/") call site lands here, not on a literal "/".
    await expect(page).toHaveURL('/futures/dashboard');
    saveState({ email, password });
  });

  test('logs out', async () => {
    await page.goto('/logout');
    await expect(page.getByText("You've been logged out")).toBeVisible();

    // A protected route must now redirect back to /login.
    await page.goto('/config');
    await expect(page).toHaveURL(/\/login/);
  });

  test('logs back in with the registered credentials', async () => {
    await page.goto('/login');
    await page.locator('input[type="text"]').fill(email);
    await page.locator('input[type="password"]').fill(password);
    await page.getByRole('button', { name: 'Login' }).click();
    await expect(page).toHaveURL('/futures/dashboard');
  });

  test('requests a password reset and reads the token from the database (no email access in this suite)', async () => {
    await page.goto('/forgot-password');
    await page.locator('input[type="text"]').fill(email);
    await page.getByRole('button', { name: 'Send reset link' }).click();
    await expect(page.getByText('If that email address exists')).toBeVisible();

    // SendGrid is live on this Runtime instance and would really deliver this link to an inbox this suite
    // has no access to - the DB is the local-only substitute (see utils/db.ts's doc comment).
    const token = getLatestPasswordResetToken(email);
    expect(token.length).toBeGreaterThan(10);
    saveState({ email, password: newPassword });

    await page.goto(`/reset-password?token=${encodeURIComponent(token)}`);
    const passwordInputs = page.locator('input[type="password"]');
    await passwordInputs.nth(0).fill(newPassword);
    await passwordInputs.nth(1).fill(newPassword);
    await page.getByRole('button', { name: 'Reset password' }).click();

    // ResetPasswordPage navigates to "/" on success and the reset call itself logs the user back in with a
    // fresh Jwt (UsersController.cs's ResetPasswordAsync) - no separate login step needed here.
    await expect(page).toHaveURL('/futures/dashboard');
  });

  test('old password no longer works, new password does', async () => {
    await page.goto('/logout');
    await expect(page.getByText("You've been logged out")).toBeVisible();

    await page.goto('/login');
    await page.locator('input[type="text"]').fill(email);
    await page.locator('input[type="password"]').fill(password); // the ORIGINAL password
    await page.getByRole('button', { name: 'Login' }).click();
    // LoginPage.razor maps error code -10004 to "Invalid credentials" and anything else to the generic
    // "Login failed" - either is an acceptable "rejected" outcome for this assertion, the important part is
    // that it did NOT navigate to "/".
    await expect(page.getByText(/Invalid credentials|Login failed/)).toBeVisible();
    await expect(page).toHaveURL(/\/login/);

    await page.locator('input[type="password"]').fill(newPassword);
    await page.getByRole('button', { name: 'Login' }).click();
    await expect(page).toHaveURL('/futures/dashboard');

    // email/password (the final, post-reset password) are already saved in state.ts from the earlier steps
    // in this file - every later spec file logs in fresh with them via utils/browser.ts's
    // openSharedPage(authenticated: true), rather than reusing a persisted browser session/JWT (this app's
    // JWTs are short-lived, ~15 minutes - a storageState captured here would go stale mid-suite).
  });
});
