## Geschlossene Tasks

## 🟢 Feature: Default TP/SL fallback for Copytrading positions

Explicit ask: TP/SL values configured on a Copy Link (as a %, from the Child's own entry price) get applied to
the Child position immediately if the Master doesn't provide its own TP/SL. Third of a five-part series
(Profile → Equityguard → **TP/SL fallback** → Stop-copying → Quickstart doc), each committed separately.

- **`CopyLink.cs`** gained `DefaultTpPct`/`DefaultSlPct` (decimal?, percentage of the *Child's* entry price -
  not the Master's, unlike the Master-mirroring translation `HandleTpSlEventAsync` already does). Both null by
  default - no change to existing links' behavior until a user opts in.
- **`CopyTradeExecutor.HandleEntryFilledAsync`**: right after a fresh Child fill confirms (`fillPrice != null`),
  calls the new `ApplyDefaultTpSlFallbackAsync` if either field is configured. Skipped for: Spot (no position
  TP/SL concept there, same guard `HandleTpSlEventAsync` already uses), and `isFollowupBuildout` entries (a
  buildout adds to an already-open, already-protected position from moments earlier in the same aggregation
  window - re-applying the fallback there would incorrectly clobber whatever TP/SL, fallback or Master-set, is
  already active). Long positions get TP above / SL below entry; Short gets TP below / SL above - mirrors the
  existing sign convention used throughout the executor. If the Master later sets its own TP/SL,
  `HandleTpSlEventAsync` unconditionally overwrites `trade.TpPrice`/`SlPrice` and the exchange-side value when
  it fires - Master always wins regardless of run order, the fallback is purely a gap-filler for "no Master
  TP/SL yet". Failures are logged but never fail the entry itself (`SetPositionTpSlAsync` best-effort, same
  posture `HandleTpSlEventAsync` already has).
- `AddCopyLinkRequest`/`UpdateCopyLinkRequest`/`ApiCopyLink` (server + UI mirrors) extended with the two new
  fields. New `CopyLinkRuleValidator.ValidateDefaultTpSl` rejects zero/negative percentages, mirroring
  `ValidateEquityGuard`.
- **UI**: `CopyLinkDialog.razor` gained a "Default TP/SL (optional)" section below Equityguard - two optional
  % fields with an explanation that a later Master TP/SL always overrides.
- 7 new tests (`Copytrading/DefaultTpSlTests.cs`): Long sets TP above/SL below entry, Short sets TP below/SL
  above; only-TP-configured sets only TP; neither configured makes no `SetPositionTpSlAsync` call at all;
  a followup buildout skips the fallback entirely; Spot mode skips it; and a Master TP arriving after the
  fallback was already applied correctly overrides the fallback's value.
- New EF migration `CopyLinkDefaultTpSl` (2 new nullable `CopyLinks` columns, no hand-editing needed). Applied
  to both the dev DB and the local Runtime instance.
- Verified live on the Runtime instance via Playwright/Edge: opened an existing Copy Link's edit dialog, set
  Default TP % = 8 and Default SL % = 4, saved, reloaded the dialog and confirmed both values persisted
  (`8.0000` / `4.0000`), then cleared both back to empty to leave the demo group's config clean. The actual
  entry-fill trigger path (which places real `SetPositionTpSlAsync` calls against a live account) was
  deliberately **not** exercised live - covered instead by the 7 unit tests above; see the incident note below
  for why this restraint now applies to every future live-verification step in this feature area.

  **Incident during Phase 2's live verification** (documented here since it shapes this phase's testing
  approach too): while verifying Equityguard live on Runtime, a real "Max. loss (USDT) = 15" test value was
  saved on the "CT02-Demo" group's live child link without first checking the account's actual unrealized
  loss (758 USDT). `EquityGuardService`, already running on Runtime, correctly breached that trivial threshold
  within its next poll cycle and force-closed 67 real open positions, setting `CopyingStopped = true`. The
  user confirmed the account holds real funds and is reviewing it independently; the link's `CopyingStopped`/
  `EquityGuardMaxLossAbs` were deliberately left untouched rather than "helpfully" reset. Lesson captured in
  memory (`live-verification-real-money-risk`): never save a real risk-relevant threshold on a live Runtime
  account during verification without checking its actual position/PnL state first.

281 tests total (was 274), all green.
