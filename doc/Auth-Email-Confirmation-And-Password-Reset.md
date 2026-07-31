# Email confirmation on registration + password reset (Email / Telegram)

## Status: email confirmation is currently OFF (`RequireEmailConfirmation: false`)

The SendGrid account was still under manual review at rollout time (see "Sender identity requirement"
below) - with confirmation required but no way to deliver the confirmation email, nobody could actually
finish registering. `RequireEmailConfirmation` (base `appsettings.json`) is a toggle, not a removal:
`UsersController.RegisterAsync` branches on it at account-creation time only -
- `true` (the full feature): new user created with `EmailConfirmed = false`, confirmation email sent, no
  auto-login until the link is opened.
- `false` (current state): new user created with `EmailConfirmed = true` directly, logged in immediately -
  the exact pre-feature behavior.

Everything else (the `UserTokens` table, `confirm-email`/`resend-confirmation`/`forgot-password`/
`reset-password` endpoints, the UI pages, Telegram delivery) stays fully in place either way - flipping
the flag back to `true` once SendGrid is confirmed working is the only change needed to re-enable it.
Password reset is unaffected by this flag either way - it's a separate flow from registration.

## What changed

- **Registration** no longer logs the caller in immediately. A new account is created with
  `EmailConfirmed = false`, a confirmation email is sent (`{UI}/confirm-email?token=...`), and login is
  blocked (`ApiErrors.EmailNotConfirmed`, code `-10022`) until that link is opened.
- **Forgot password** (`POST users/forgot-password`, new page `/forgot-password`): always returns the same
  generic "if that email exists, a link was sent" response, regardless of whether the account exists or the
  email actually sent - this endpoint is the classic account-enumeration vector. If the user has a Telegram
  chat id linked (see below), the same link is *also* sent there as a redundant extra channel.
- **Reset password** (`POST users/reset-password`, new page `/reset-password`): validates the token, updates
  the password, and invalidates every existing refresh token for that user (forces re-login everywhere -
  the point of a reset is that old sessions shouldn't silently continue).
- **Telegram delivery is opt-in per user**, not automatic: a logged-in user pastes their own Telegram chat
  id into a new "Account" card on the Config page (`/config`). There's no bot-listener/deep-link flow - the
  existing bot (`Copytrading/TelegramNotifier.cs`) only ever sent to one fixed admin chat before this; it
  now has a second `NotifyAsync(message, chatId)` overload for sending to an arbitrary chat (still the same
  bot token, just a different destination) used specifically for this per-user delivery.

## New config keys (all environments currently have these empty/default - safe no-ops)

```json
"Email": { "SendGridApiKey": "", "FromAddress": "noreply@martin-kortstiege.de", "FromName": "CryptoManager.Net" },
"PasswordResetTokenLifeTimeMinutes": 60,
"EmailConfirmationTokenLifeTimeMinutes": 1440
```

`Email:SendGridApiKey` empty means `SendGridEmailSender` doesn't actually send anything - it logs the fully
rendered email (including the confirm/reset link) at Warning level instead, so registration and password
reset can still be completed manually (copy the link out of the log file) without real SendGrid credentials.
This mirrors how `Telegram:BotToken`/`ChatId` already behave when unset.

**Env-var fallback for local machines**: `SendGridEmailSender`/`TelegramNotifier` also check the plain env
vars `SENDGRID_APIKEY`/`CRYPTOMANAGER_TELEGRAM_DEV_APIKEY` when the corresponding config key is empty - lets
a real key live in a per-machine environment variable instead of an appsettings file. Config always wins
when explicitly set (that's also how Azure's Key-Vault-backed value arrives, via the standard
`Section__Key` env var naming ASP.NET Core binds automatically) - the plain-named env var is only consulted
as a fallback, never an override, so it can't silently outrank a value a test or a real config file set.

**Sender identity requirement**: SendGrid rejects sends with HTTP 403 ("The from address does not match a
verified Sender Identity") unless `Email:FromAddress` is on a domain SendGrid has verified. Two rollout
attempts hit real deliverability problems here, in order:
1. The initial placeholder `noreply@cryptomanager.net` was never verified at all → hard HTTP 403.
2. `Info.AsbestFrei@Gmail.com` via **Single Sender Verification** got past the 403 (SendGrid accepted and
   reported "processed") but never actually arrived - consumer providers like Gmail/web.de enforce strict
   DMARC policies that cause receiving servers to silently drop or spam-filter mail relayed "from" their
   domain by a third party. Single Sender Verification only proves mailbox ownership; it does not set up
   SPF/DKIM alignment, so it's fundamentally unreliable for a consumer-email sender address.

Fixed properly via **Domain Authentication**: `martin-kortstiege.de` (owned domain, DNS at IONOS) is now
SendGrid-authenticated - 3 CNAME records (`emXXXX`, `s1._domainkey`, `s2._domainkey`) plus a `_dmarc` TXT
record (`v=DMARC1; p=none;`) added at IONOS and verified in SendGrid. `FromAddress` now uses
`noreply@martin-kortstiege.de` - any address on an authenticated domain works, no per-address verification
needed.

**Before this works for real in any deployed environment** (`dev`, `prod`, or the local
`CryptoManager-Runtime`), a real SendGrid API key needs to be set in that environment's config (or the
`SENDGRID_APIKEY` env var, locally) - none of them have one wired via config yet, same rollout stage
Telegram alerting was at when it was first added (see `doc/Production-Readiness.md`).

The link embedded in emails reuses the existing `CorsOrigins` config value (its first entry) as the UI's
base URL rather than a new dedicated key - it's already set correctly per environment.

## Telegram chat id linking (end-user flow)

1. Message any "get my chat id" bot on Telegram (e.g. `@userinfobot`) to find your own numeric chat id.
2. Log in, go to Config (`/config`), paste it into the "Telegram chat id" field under "Account", Save.
3. Future password-reset requests for that account also get sent to that chat, in addition to email.

## Data model

- `User.EmailConfirmed` (bool) - migration backfills existing users to `true` so nobody already registered
  gets locked out; new registrations explicitly set it `false`.
- `User.TelegramChatId` (nullable string).
- New `UserTokens` table (`UserId`, `Token`, `Type` [`EmailConfirmation`/`PasswordReset`], `ExpireTime`,
  `UsedTime`) - same shape as the existing `RefreshToken` entity, single-use via the `UsedTime` check.

Migration: `20260730151337_PasswordResetAndEmailConfirmation`.
