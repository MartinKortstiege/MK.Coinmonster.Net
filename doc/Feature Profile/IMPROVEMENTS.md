## Geschlossene Tasks

## 🟢 Feature: Profile page (Username, Avatar, Password reset, Telegram, Notification preferences)

Explicit ask: a dedicated user-profile page covering Username, Avatar, Email, password reset, Telegram
account linking, and notification preferences (Email/Telegram × Info/Alert). First of a five-part series
(Profile → Equityguard → TP/SL fallback → Stop-copying → Quickstart doc), each committed separately.

- **`User.cs`** gained `Username`, `AvatarUrl` (both nullable strings), and four notification-preference
  bools: `NotifyInfoEmail`, `NotifyInfoTelegram`, `NotifyAlertEmail`, `NotifyAlertTelegram`. Avatar is a
  plain URL field, not an upload - confirmed decision, since there is no file/blob storage anywhere in this
  project and building one from scratch for a cosmetic feature wasn't worth it. `NotifyAlertTelegram`
  defaults `true` at the migration level (`defaultValue: true`, not just the C# property initializer, which
  only affects newly-constructed objects, not already-migrated rows) - Telegram alerts already fire
  unconditionally today (admin-chat Copytrading journal alerts, per-user password-reset links), so this
  preserves existing behavior for existing users instead of silently opting them out until they visit the
  new page. The other three default `false` - nothing else was ever sent before this feature.
- New `PUT users/profile` and `PUT users/notification-preferences` endpoints, same pattern as the existing
  `PUT users/telegram-chat-id`. `ApiUser`/`GetUserAsync` extended with the new fields.
- New `Pages/ProfilePage.razor` (`/profile`) - four cards: Account (Username, read-only Email, Avatar URL +
  live preview), Password (button re-sends the *existing* forgot-password email flow to the user's own
  address - no new reset mechanism), Telegram (the chat-id field moved here from `ConfigPage.razor`'s old
  "Account" card, which is now removed there - `/config` is exclusively API-key management again),
  Notifications (2×2 switch grid).
- `MainLayout.razor`'s app-bar account icon now shows the `AvatarUrl` image (`MudAvatar`) when set, falling
  back to the plain `AccountCircle` icon otherwise; shows `Username` instead of the email when set. New
  "Profile" menu entry next to "Configuration".
- 4 new tests (`Users/ProfileTests.cs`): profile update persists/clears, notification-preferences persist
  all four flags independently, `GetUserAsync` returns the new fields.
- Verified live on the Runtime instance via Playwright/Edge: filled and saved all four cards, reloaded to
  confirm persistence, confirmed the app-bar shows the username + avatar image. One thing learned debugging
  the verification script itself (not an app bug): `MudTextField`'s `@bind-Value` commits on blur/change,
  not on every keystroke - a Playwright `fill()` immediately followed by a button `click()` without an
  intervening blur/Tab can read a stale value. Worth remembering for any future scripted UI verification in
  this repo.

265 tests total (was 261), all green.
