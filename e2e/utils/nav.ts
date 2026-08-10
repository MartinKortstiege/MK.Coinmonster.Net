import { Page, expect } from '@playwright/test';

/**
 * Navigates to a Copy Group's detail or positions page by clicking through the /copytrading grid, never via
 * a direct page.goto() to the target URL. A direct hard-navigation straight to `/copytrading/{id}/positions`
 * intermittently renders a blank content area on this app (a pre-existing Blazor WASM SPA hydration quirk,
 * unrelated to any feature built in this repo) - clicking through from the grid overview reliably avoids it.
 *
 * CopytradingGroupsPage.razor: clicking the group's card body itself opens Positions directly
 * (`@onclick="() => OpenPositions(group)"` on the MudPaper) - there is no separate "Positions" button. A
 * sibling "Edit" button below the card (same MudItem, not nested inside the card) opens the group's
 * Detail/config page instead (`OpenGroup(group)`). The two click targets are easy to mix up since both live
 * in the same grid tile - confirmed by reading the component directly, not assumed.
 */
export async function gotoGroupDetail(page: Page, groupName: string): Promise<void> {
  await page.goto('/copytrading');
  const groupCard = page.locator('.mud-paper', { hasText: groupName }).first();
  await expect(groupCard).toBeVisible();
  const editButton = groupCard.locator('xpath=..').getByRole('button', { name: 'Edit' });
  await editButton.click();
  await expect(page).toHaveURL(/\/copytrading\/\d+$/);
}

export async function gotoGroupPositions(page: Page, groupName: string): Promise<void> {
  await page.goto('/copytrading');
  const groupCard = page.locator('.mud-paper', { hasText: groupName }).first();
  await expect(groupCard).toBeVisible();
  await groupCard.click();
  await expect(page).toHaveURL(/\/copytrading\/\d+\/positions$/);
}
