# CryptoManager.Net E2E suite

Playwright end-to-end tests that drive the real application UI against a locally-running **Runtime** instance
(`https://localhost:7301`), covering the full user journey - registration through the four Copytrading safety
features built in this repo (Equityguard, TP/SL fallback, Stop-copying) plus the core copy mechanism itself.

## Prerequisites

- The Runtime instance must already be running (`Start-Runtime.ps1`, or it's already up as a background
  process - see the repo root's `Install-Runtime.ps1`/`Stop-Runtime.ps1`). The suite does not start it and
  fails immediately if `https://localhost:7301` isn't reachable.
- `sqlcmd` must be on `PATH` and able to reach the `CryptoManager-Runtime` database with Windows/trusted
  auth (`sqlcmd -S . -d CryptoManager-Runtime -E -C`) - used only to read a password-reset token out of the
  database directly (see `utils/db.ts`'s doc comment for why: SendGrid is live on this Runtime instance, so
  the reset link is really emailed, not logged, and this suite has no mailbox access).
- Four environment variables with **Bybit Demo Trading** (virtual funds, not live-money) API keys, read-write:
  `Bybit_API_KEY_TEST01_DEMO`, `Bybit_API_SECRET_TEST01_DEMO` (Master), `Bybit_API_KEY_TEST02_DEMO`,
  `Bybit_API_SECRET_TEST02_DEMO` (Child). See `.env.example` - either set these as real Windows User
  environment variables (recommended, and how this suite was originally set up) or copy `.env.example` to
  `.env` and fill them in there.
- For the Bybit→Bitget scenario (see "Running a specific scenario" below), also
  `BITGET_API_KEY_TEST01_DEMO`, `BITGET_API_SECRET_TEST01_DEMO`, `BITGET_API_PASSPHRASE_TEST01_DEMO` - a
  **Bitget Demo Trading** account, played as the Child (Bitget has no Master role in any scenario yet, see
  `utils/scenario.ts`).
- Both Demo Trading accounts need virtual USDT balance - a fresh Bybit Demo Trading account starts
  unfunded, and every order placement fails with `[110007] ab not enough for new order` until it has some.
  Run `node fund-demo-accounts.js` once (safe to re-run any time - it only ever adds funds, never removes).
  Bybit-only today - a fresh Bitget Demo Trading account is pre-funded by Bitget itself, no equivalent
  script needed there.

## Running

```powershell
cd e2e
npm install
npx playwright install chromium
npx playwright test
```

### Running a specific scenario

Which exchange plays Master/Child is controlled by `E2E_MASTER_EXCHANGE`/`E2E_CHILD_EXCHANGE` (both default
to `Bybit`, i.e. the original Bybit→Bybit behavior - no scenario env vars needed to run that one):

```powershell
# Bybit -> Bitget
$env:E2E_CHILD_EXCHANGE = 'Bitget'
npx playwright test
Remove-Item Env:\E2E_CHILD_EXCHANGE
```

Every spec picks the scenario up via `utils/scenario.ts`'s `loadScenario()` - `02-apikeys.spec.ts` adds
whichever exchange/credentials each role resolves to, and `04-07` drive the Master through
`utils/master-client.ts`'s `createMasterClient()` instead of a hardcoded Bybit client. The Child side never
needs its own driver for any exchange - see that file's own doc comment for why. Only Bybit is implemented
as a Master today (both current scenarios use it); `createMasterClient` throws a clear error if
`E2E_MASTER_EXCHANGE` names an exchange with no driver yet.

Specs are numbered and run **sequentially, single worker, no retries** - they share state (one registered
test user, one Copy Group, real Bybit Demo Trading positions) and must not run in parallel. Running a single
file on its own (`npx playwright test tests/04-copy-execution.spec.ts`) only works if the earlier specs have
already run at least once in this environment (the registered user + Copy Group must already exist -
`utils/state.ts` persists what each spec created to `e2e/.auth/state.json`).

View the HTML report after a run (especially on failure - includes trace/screenshot/video):

```powershell
npx playwright show-report
```

## What each spec covers

| Spec | Covers |
|---|---|
| `01-auth` | Registration (auto-login, no email confirmation on this instance), logout, login, password reset (token read from the DB - see Prerequisites), old password rejected / new password works |
| `02-apikeys` | Add + Validate the Master and Child Demo Trading API keys for the current scenario (`utils/scenario.ts` - Bybit/Bybit by default) |
| `03-copytrading-config` | Create a Futures Copy Group (Master account), add a Copy Link (Child account), configure a default TP/SL fallback and confirm it persists |
| `04-copy-execution` | Core mechanism: Master opens a position → Child mirrors it and gets the default TP/SL fallback; Master sets its own TP → overrides the fallback; Master partially closes → proportional Child reduce; Master fully closes → Child goes flat |
| `05-stop-copying` | Per-position stop-copying (blocks only that symbol, unrelated symbols still copy) and link-wide "Copying stopped" (blocks every new entry on the Child) |
| `06-equityguard` | Enables Equityguard with a trivial threshold, confirms it force-closes the Child position and sets `CopyingStopped`, confirms the journal entry, reactivates |
| `07-cleanup` | Closes any leftover Master positions, deletes the Copy Link/Group, confirms both API keys correctly refuse deletion (see Safety notes) |

## Deliberately out of scope

Not covered by this suite (documented here rather than silently missing):

- **Hedge mode** - the whole suite runs One-Way position mode only, for simplicity/predictability.
- **Spot Copytrading** - Equityguard and the TP/SL fallback are mostly no-ops for Spot (no position-level
  TP/SL concept there), so only Futures is exercised.
- **Actual Email/Telegram delivery** - this suite has no access to a real inbox or Telegram chat, so
  notification *triggering* is verified (via the DB journal) but not delivery itself.
- **Automatic out-of-sync recovery** - hard to force deterministically without either a slow real price
  movement or faking exchange data, so not exercised here.

## Safety notes

- `utils/bybit-client.ts` only ever targets Bybit's **Demo Trading** host (`api-demo.bybit.com`) and, via
  `utils/master-client.ts`'s `createMasterClient()`, only ever acts on the Master side - Child-side state
  (whichever exchange it's on) is verified entirely through the app's own UI, never through a second direct
  exchange call.
- The Equityguard spec (`06-equityguard.spec.ts`) deliberately sets an unrealistically small loss threshold
  (0.01 USDT) to force a fast, deterministic trigger - this is safe here specifically because every account
  used is Demo Trading (virtual funds), on any exchange. **Never repurpose this pattern against a real-funds
  account** - see this project's own `live-verification-real-money-risk` lesson (a real account was
  accidentally affected this way during manual testing before this suite existed).

## Known limitation: the Master/Child API keys are never actually deleted

`07-cleanup.spec.ts` intentionally does **not** expect the two API keys to disappear. Confirmed live: any key
that's ever had a balance snapshot recorded by the app's own routine background balance polling (which
happens for every connected account, independent of Copytrading) trips `FK_UserBalances_UserApiKeys_ApiKeyId`
and the server permanently refuses the delete (`ApiErrors.ApiKeyHasHistory` in `ApiKeysController.DeleteAsync`
- it used to be an unhandled 500 with a raw EF exception message before this suite surfaced it; that part is
now fixed, but the underlying "can't delete a key with balance history" behavior is unchanged and out of this
suite's scope to work around). Since `01-auth.spec.ts` registers a brand-new random user every full run, these
orphaned keys are scoped to that abandoned test user and harmless to leave behind.
