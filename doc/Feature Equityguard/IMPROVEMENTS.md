## Geschlossene Tasks

## 🟢 Feature: Equityguard (automatic loss circuit breaker)

Explicit ask: once a Child's unrealized loss across all of its open positions for a link exceeds either a %-of-equity
or an absolute-USDT threshold, force-close every open position on that Child and permanently stop copying for that
link (no auto-resume) - plus 10%/5%-before-threshold warning notifications via Email/Telegram. Second of a
five-part series (Profile → **Equityguard** → TP/SL fallback → Stop-copying → Quickstart doc), each committed
separately.

- **`CopyLink.cs`** gained `CopyingStopped` (bool), `EquityGuardEnabled` (bool), `EquityGuardMaxLossPct`/
  `EquityGuardMaxLossAbs` (decimal?, whichever is set AND breached first triggers), `EquityGuardLastWarnedTier`
  (int?, `10`/`5`, prevents re-sending the same warning every poll cycle). `CopyingStopped` is a new,
  finer-grained sibling to `Enabled`: unlike `Enabled=false` (blocks everything), it's checked only in
  `CopyTradeExecutor.HandleEntryFilledAsync` next to `Enabled` and blocks only new/enlarging entries - exits and
  TP/SL keep running normally, so an already-open Child position still winds down naturally via the Master's own
  future exits instead of being left unmanaged. Deliberately reused as-is (not a new flag) by the later
  Stop-copying phase - both features toggle the same field, just from different triggers (automatic vs. manual).
- **`IChildTradingClient.GetTotalEquityAsync`** (+ `SdkChildTradingClient` impl) - Bybit Unified Trading Account
  wallet balance via `Bybit.V5Api.Account.GetBalancesAsync(AccountType.Unified, ...).Data.List.FirstOrDefault()
  ?.TotalEquity` (the `.List` indirection matches the existing `GetPositionMarginModesAsync` pattern in the same
  file - `BybitResponse<BybitBalance>` isn't itself enumerable). Returns null for any non-Bybit account or on
  failure - `EquityGuardService` then simply can't evaluate the %-of-equity trigger for that link (the absolute
  trigger, if configured, is unaffected).
- **New `EquityGuardService`** (`Copytrading/EquityGuardService.cs`, registered like `PositionReconciliationService`
  via `AddAsSingletonAndBackgroundService<T>()`, poll interval `Copytrading:EquityGuardIntervalSeconds`, default
  30s): sweeps every `Active` group's `Enabled` + `EquityGuardEnabled` + not-yet-`CopyingStopped` links, sums each
  link's open Child positions' `UnrealizedPnl`. On breach: places reduce-only Market close orders for every open
  position (`CopyOrderIds.BuildManual(link.Id, CopyOrderTag.EquityGuardClose)` - new `"EG"` tag, same one-shot
  shape as the existing manual-close/-sync tags), sets `CopyingStopped = true`, journals
  `CopyJournalEventType.EquityGuardTriggered` (Error level), and notifies the user. Never touches the Master side
  - this is a pure Child-side risk cutoff, not a "stop copying and unwind the Master too" feature. Within 10%/5%
  of a configured threshold (whichever of the two triggers is closer): journals `EquityGuardWarning` (Warning
  level) and notifies once per tier, tracked via `EquityGuardLastWarnedTier` and reset back to null once the loss
  ratio recovers away from the threshold, so a future approach warns again. As a singleton background service it
  can't constructor-inject the Scoped `ICopyJournal` directly (mirrors `CopyEngineService`'s pattern) - resolves
  it via a fresh `IServiceScopeFactory.CreateScope()` per journal write instead.
- Notifications go through the just-added Profile-page preferences (`User.NotifyAlertEmail`/`NotifyAlertTelegram`)
  - a user who opted out of Email or Telegram alerts simply doesn't get that channel, silently.
- New `POST copy/groups/{id}/links/{linkId}/reactivate` endpoint - the *only* way `CopyingStopped` is ever cleared
  once set, per the explicit "kein Auto-Resume" requirement. Does not touch `EquityGuardEnabled`/the thresholds
  themselves, since an immediately-re-triggered breach right after reactivating would otherwise be silent.
  `AddCopyLinkRequest`/`UpdateCopyLinkRequest`/`ApiCopyLink` (server + UI mirrors) extended with the three
  configurable fields plus `CopyingStopped` (response-only). New `CopyLinkRuleValidator.ValidateEquityGuard`
  rejects zero/negative thresholds, mirroring `ValidateOptionalRules`.
- **UI**: `CopyLinkDialog.razor` gained an Equityguard section (enable switch + two optional %/$ threshold
  fields, disabled while the switch is off) plus a "Copying gestoppt" alert + Reactivate button shown inline
  when editing an already-stopped link. `CopytradingPositionsPage.razor` shows the same stopped/reactivate alert
  for the currently-selected link, right below the existing Paused-group alert.
- 9 new tests (`Copytrading/EquityGuardServiceTests.cs`): %-breach and absolute-breach both trigger and close
  positions correctly (Long closes via Sell, Short via Buy); below-threshold does nothing; the 10%/5% warning
  band fires exactly once per tier and doesn't resend; recovering away from the threshold clears the warned tier;
  `EquityGuardEnabled=false` and an already-`CopyingStopped` link are both skipped entirely; a user who opted out
  of both alert channels gets neither.
- New EF migration `CopyLinkEquityGuard` (5 new nullable/defaulted `CopyLinks` columns, no hand-editing needed -
  every default already matched the C# side). Applied to both the dev DB and the local Runtime instance.
- Verified live on the Runtime instance via Playwright/Edge: opened an existing Copy Link's edit dialog, confirmed
  the Equityguard section renders with the threshold fields disabled while off, enabled it, set a threshold,
  saved, reloaded the dialog and confirmed the value persisted (`15.00000000` on `Max. loss (USDT)`), then
  disabled it again and saved to leave the demo group's config clean.

274 tests total (was 265), all green.
