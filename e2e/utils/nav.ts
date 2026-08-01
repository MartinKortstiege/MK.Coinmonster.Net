import { Page, expect } from '@playwright/test';

/**
 * Navigates to a Copy Group's detail or positions page by clicking through the /copytrading grid, never via
 * a direct page.goto() to the target URL. A direct hard-navigation straight to `/copytrading/{id}/positions`
 * intermittently renders a blank content area on this app (a pre-existing Blazor WASM SPA hydration quirk,
 * unrelated to any feature built in this repo) - clicking through from the grid overview reliably avoids it.
 */
export async function gotoGroupDetail(page: Page, groupName: string): Promise<void> {
  await page.goto('/copytrading');
  const groupCard = page.locator('.mud-paper', { hasText: groupName }).first();
  await expect(groupCard).toBeVisible();
  await groupCard.click();
  await expect(page).toHaveURL(/\/copytrading\/\d+$/);
}

export async function gotoGroupPositions(page: Page, groupName: string): Promise<void> {
  await page.goto('/copytrading');
  const positionsButton = page
    .locator('.mud-paper', { hasText: groupName })
    .first()
    .locator('xpath=..')
    .getByRole('button', { name: 'Positions' });
  await expect(positionsButton).toBeVisible();
  await positionsButton.click();
  await expect(page).toHaveURL(/\/copytrading\/\d+\/positions$/);
}
