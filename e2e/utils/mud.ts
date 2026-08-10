import { Page, Locator, expect } from '@playwright/test';

/** A scope to search within - either the whole Page, or a Locator (e.g. one specific open dialog) to disambiguate from an identically-labeled/named element elsewhere on the page (e.g. a table row's own "Validate"/"Edit" button behind an open dialog). */
type Scope = Page | Locator;

function pageOf(scope: Scope): Page {
  return 'page' in scope ? scope.page() : scope;
}

/**
 * Opens a MudSelect by its Label and clicks the option matching `optionText` in the popover it opens.
 * MudBlazor renders the popover's items with role="option" inside a role="listbox" - falls back to a plain
 * text match inside any visible popover if that ever changes, so a MudBlazor version bump doesn't silently
 * break every spec that selects an option. `scope` only applies to finding the *label* (the popover itself
 * always renders at the document root via a portal, outside any dialog's own DOM subtree).
 */
export async function selectMudOption(scope: Scope, label: string, optionText: string): Promise<void> {
  // Not scope.getByLabel(label).click(): some MudSelects (e.g. one bound to an enum, observed on
  // CopyGroupDialog's "Trading mode") render their actual <input> as type="hidden" once a value is set,
  // with the visible/clickable surface being a sibling <div> instead - a hidden input is correctly excluded
  // from the accessibility tree, so getByLabel resolves to zero elements for exactly those selects. Finding
  // the .mud-select container by its own <label> text and clicking its input-container surface works
  // regardless of which internal element MudBlazor happens to render as interactive.
  //
  // NOT scope.locator('.mud-select').filter({ has: scope.locator('label', { hasText: label }) }): confirmed
  // live (after a @playwright/test bump to 1.62.1 pulled in mid-session, well past the ^1.48.0 declared in
  // package.json) that this .filter({has}) combination now reliably returns zero matches even though a
  // direct node.querySelectorAll('label') from inside the page confirms the label really is a descendant of
  // two of the matched .mud-select candidates - every selectMudOption call hung for the full test timeout
  // waiting on a locator that could structurally never resolve. XPath ancestor traversal from the label
  // itself sidesteps whatever changed in that filter/has combination.
  const container = scope
    .locator('label', { hasText: label })
    .locator('xpath=ancestor::*[contains(concat(" ", normalize-space(@class), " "), " mud-select ")][1]');
  await container.locator('.mud-input-control-input-container').click();
  const page = pageOf(scope);
  const popover = page.locator('.mud-popover-open');
  const byRole = page.getByRole('option', { name: optionText, exact: true });
  if (await byRole.count() > 0) {
    await byRole.first().click();
  } else {
    // Falls back to a substring match - MudSelect option text can be a fuller display label than the raw
    // value (e.g. "Bybit - My Account Name" for a value whose own Name is just "My Account Name").
    await page.locator('.mud-popover-open .mud-list-item', { hasText: optionText }).first().click();
  }
  // The popover overlay can briefly linger (close transition) and intercept the very next click elsewhere
  // on the page - wait for it to actually detach before returning, rather than racing it.
  await popover.waitFor({ state: 'detached', timeout: 5_000 }).catch(() => {});
}

/** Blurs the currently focused input via Tab - MudBlazor's @bind-Value commits on blur/change, not every keystroke. */
export async function blur(page: Page): Promise<void> {
  await page.keyboard.press('Tab');
}

/** Sets a MudSwitch (identified by its visible Label text) to a specific checked state - idempotent, only clicks if the current state doesn't already match. */
export async function setMudSwitch(page: Page, labelText: string, checked: boolean): Promise<void> {
  await setMudSwitchIn(page.locator('.mud-switch', { hasText: labelText }).first(), checked);
}

/**
 * Same as setMudSwitch, but scoped to the first matching switch that appears *after* `precedingText` in the
 * DOM - needed because CopyLinkDialog has two switches both labeled "Enabled" (the link's own top-level
 * toggle, and the Equityguard section's own toggle further down) that plain text matching can't tell apart.
 */
export async function setMudSwitchAfter(page: Page, precedingText: string, labelText: string, checked: boolean): Promise<void> {
  // exact:true resolves to the single heading element itself (e.g. <MudText>Equityguard</MudText>), not
  // every ancestor whose combined text also happens to contain the word - those would have MORE text than
  // an exact match allows, so they're excluded automatically.
  const heading = page.getByText(precedingText, { exact: true });
  const container = heading.locator('xpath=following::*[contains(@class, "mud-switch")]').filter({ hasText: labelText }).first();
  await setMudSwitchIn(container, checked);
}

async function setMudSwitchIn(container: Locator, checked: boolean): Promise<void> {
  const checkbox = container.locator('input[type="checkbox"]');
  const isChecked = await checkbox.isChecked();
  if (isChecked !== checked) {
    await container.click();
  }
  await expect(checkbox).toBeChecked({ checked });
}

/** Waits for and returns the text of the next MudSnackbar toast that appears, then dismisses it. */
export async function waitForSnackbar(page: Page, timeoutMs = 10_000): Promise<string> {
  const snackbar = page.locator('.mud-snackbar').first();
  await expect(snackbar).toBeVisible({ timeout: timeoutMs });
  const text = (await snackbar.textContent()) ?? '';
  return text.trim();
}

/** Scrolls a MudDialog's content area to the bottom - used to reach fields further down in long dialogs (e.g. CopyLinkDialog's Equityguard/TP-SL sections). */
export async function scrollDialogToBottom(page: Page): Promise<void> {
  await page.locator('.mud-dialog-content').evaluate((el) => el.scrollTo(0, el.scrollHeight));
}

/**
 * Clicks the lone "+" add button next to a section heading - two different markup shapes exist in this
 * app for the exact same visual pattern: a MudTable's ToolBarContent (renders inside a real
 * role="toolbar" MudToolBar, e.g. ConfigPage's "API keys") vs. a plain MudText+MudIconButton pair with no
 * toolbar wrapper at all (e.g. CopytradingGroupsPage's "Copy groups"). Tries the toolbar-scoped locator
 * first, falls back to "next button after the heading" otherwise.
 */
export async function clickAddButtonNear(page: Page, headingText: string): Promise<void> {
  const toolbar = page.locator('div[role="toolbar"]', { hasText: headingText });
  if (await toolbar.count() > 0) {
    await toolbar.locator('button').last().click();
    return;
  }
  await page.locator('h6', { hasText: headingText }).locator('xpath=following-sibling::button[1]').click();
}
