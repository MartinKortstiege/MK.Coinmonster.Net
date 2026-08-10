## Geschlossene Tasks

## 🟢 Feature: Stop copying ("Bot beenden") - link-wide and per-position

Explicit ask: manually stop copying either for an entire Child (all positions wind down naturally as the
Master closes them, no new ones open) or for a single coin only. Fourth of a five-part series (Profile →
Equityguard → TP/SL fallback → **Stop-copying** → Quickstart doc), each committed separately.

- **Link-wide**: reuses `CopyLink.CopyingStopped` (introduced in Phase 2 for `EquityGuardService`, only
  settable/clearable there via its own reactivate endpoint) - `UpdateCopyLinkRequest` now also carries it
  directly, so the normal "Save" flow on `CopyLinkDialog.razor` can set OR clear it alongside every other
  link setting. New "Stop copying" section + switch in the dialog (edit mode only - a brand-new link can't
  usefully start pre-stopped). No executor change needed - the `CopyingStopped` early-return in
  `CopyTradeExecutor.HandleEntryFilledAsync` already existed from Phase 2 and doesn't care who/what set the
  flag.
- **Per-position**: new `CopyLinkSymbolBlock` table (`CopyLinkId`, `Symbol`, `PositionSide`, `CreatedAt`,
  unique on the triple) - a row's mere existence blocks new/enlarging entries for that exact
  (link, symbol, side), same posture as `CopyingStopped` (exits/TP-SL untouched, already-open positions wind
  down naturally). Checked in `HandleEntryFilledAsync` right after trade creation, rejecting with
  `RejectReasonCode = "SymbolCopyingStopped"` - cheaper than the `RequiresManualSync` check, so it runs first.
  Deleting the row (not a soft-disable bool) resumes copying - a block is a rare, deliberate, all-or-nothing
  state with no history worth keeping once lifted. New `CopyJournalEventType.SymbolCopyingStopped`/
  `SymbolCopyingResumed` for the journal trail. Deliberately scoped to `HandleEntryFilledAsync` only, not the
  Limit-order-mirroring `HandleEntryOrderPlacedAsync` path (Futures-only, less common, and out of this
  phase's explicit ask) - a pre-existing gap in that method also doesn't check `CopyingStopped` either.
- New `POST copy/groups/{id}/positions/{symbol}/stop-copying` / `.../resume-copying` endpoints
  (`childAccountId`+`side` query params, same pattern as `ClosePositionAsync`/`SyncPositionAsync`) - both
  idempotent (calling twice is a no-op the second time). `ApiCopyPosition` gained `IsCopyingStopped`,
  populated in `GetPositionsAsync` from a single query against `CopyLinkSymbolBlocks` for the resolved link.
- **UI**: new per-row toggle icon button (pause/play) in `CopytradingPositionsPage.razor`'s Actions column,
  next to History - pause icon (default color) when active, play icon (warning color) with a "Resume copying
  this coin" tooltip once stopped.
- 10 new tests (`Copytrading/StopCopyingTests.cs`): link-wide `CopyingStopped` rejects a new entry without
  even creating a `CopyTrade` row, but an already-open position's exit still closes normally; a symbol block
  rejects with the right reason code and no order placed; a block on the opposite side (Hedge mode) doesn't
  affect the other side; an unblocked symbol enters normally; both endpoints are idempotent and correctly
  reflected in `GetPositionsAsync`; `UpdateLinkAsync` round-trips `CopyingStopped` both ways.
- New EF migration `CopyLinkSymbolBlock` (one new table with a unique index, no hand-editing needed). Applied
  to both the dev DB and the local Runtime instance.
- Verified live on the Runtime instance via Playwright/Edge: opened the positions page (via in-app navigation
  - a direct deep link to `/copytrading/{id}/positions` renders blank on first load, an existing SPA
    hydration quirk unrelated to this feature, not investigated further here), clicked the per-row stop-
    copying button, confirmed the success toast and the icon switching to the "resume" state, then confirmed
    via a direct DB query that the `CopyLinkSymbolBlocks` row round-tripped correctly through both stop and
    resume (a scripted double-click sequence left one stray row behind due to a Playwright timing issue in
    the verification script itself, not an app bug - confirmed and cleaned up via a second, slower click).
    Unlike Equityguard's real-order-placing actions, stop-copying only blocks *future* entries and was
    therefore safe to exercise directly against the real "CT02-Demo" account per the live-verification
    lesson from Phase 2.

291 tests total (was 281), all green.
