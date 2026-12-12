# Production Readiness: Going live with real money (Pilot phase)

## Context

Pilot rollout plan (user's own schedule):
- **Week 1**: 1 Master, 1 Child.
- **Week 2**: 2 more Masters, 1 Child each.
- **Week 3**: additional Childs on the existing Masters.

> **Current status (2026-10-31):** Beta go-live happened on **2026-09-01** on the home laptop **LaptopMK**,
> not on Azure. The live system mainly serves **Copytrading**. The Azure production setup described below
> (sections 2 and "Remaining") is prepared but not deployed - it is a possible later step, not a
> precondition for the current beta operation. Section 3 describes the risks of this laptop setup.

Original target go-live date: 2026-08-01 (superseded by the laptop beta go-live above).

This document captures the production-readiness assessment done on 2026-07-30, after a single day of heavy
live testing against the `dev` environment surfaced three real "blind window" incidents (MASK, NEAR,
SUSHIUSDT - see `doc/Feature Copytrading/IMPROVEMENTS.md`) all caused by the app being restarted/unavailable
while the Master kept trading. That pattern is the throughline for most of what's below.

## 1. Critical points before trading with real money

### Must-fix before Week 1

- **Azure infra as currently provisioned (`infra/main.bicep`) is not suitable for 24/7 real-money
  operation.** Verified: App Service Plan is `F1` (Free) with `alwaysOn: false` (not available on Free), and
  the SQL Database is Serverless with `autoPauseDelay: 60` (minutes). Both can silently go idle/cold-start -
  structurally the same failure mode that caused all three incidents today. See section 2 for the fix.
- ~~**No alerting exists today.**~~ **Done (2026-07-30).** Telegram alerting implemented: every
  `CopyJournalEntry` at Warning/Error level (covers `RequiresManualSync` flipping true - newly journaled
  for this, see below - the DailyLimit brake tripping, rejected/failed orders, TP/SL set failures) is
  best-effort forwarded to a Telegram chat via `CopyJournalTelegramDecorator`/`TelegramNotifier`
  (`CryptoManager.Net/Copytrading/`). A startup notification also closes the "was the app down and nobody
  noticed" blind spot. No-op until `Telegram:BotToken`/`Telegram:ChatId` are actually configured (empty by
  default in every `appsettings*.json`; wired as optional secure params in `infra/main.bicep` for Azure -
  see `infra/README.md` for how to create a bot via @BotFather).
- **`Copytrading:DailyLinkTradeLimit` must be set deliberately for production** - never copy the `dev`
  environment's value (raised to `10000`, i.e. effectively disabled, explicitly for heavy manual testing).
  At 50-100 trades/bot/day, a value around **300-500** gives headroom for a busy day plus a few manual
  resyncs while keeping the brake meaningful.
- **"Child open, Master flat" is never auto-closed** (deliberate reversal after the "Trade 84" incident -
  see IMPROVEMENTS.md) - it's left flagged for manual review on the dashboard. For unattended operation,
  someone needs to actually look at the dashboard regularly, or (once built) get an alert for it.
- **API keys have no application-level encryption** - only Azure SQL's automatic Transparent Data
  Encryption (platform-level, "at rest") protects the `Key`/`Secret`/`Pass` columns. No extra encryption
  layer in the app itself. Worth a defense-in-depth pass before scaling to more accounts, though TDE does
  cover the most likely real-world exposure (a leaked/misplaced backup).

### Should-fix before scaling (Week 2-3)

- Bybit REST rate limits have not been load-tested with multiple concurrent bots. Reconciliation now makes
  more calls per sweep than before (pagination fix, live-price favorability checks). Likely fine at the
  planned scale (up to ~6 bots by week 3, sweeping every 15s) but unverified.

### Already solid (verified this session, no action needed)

Manual/Automatic out-of-sync recovery with a price-improvement safety gate, the daily-trade-limit brake,
Hedge-mode support, Market-order splitting for oversized deltas, slippage-tolerance handling, and
position/TP-SL reconciliation as a background safety net. The trading logic itself is in good shape - the
gaps are all in the *operating environment* around it, not the logic.

## 2. Azure resource sizing (cost vs. reliability)

| Resource | Current (`dev`) | Recommended (`prod`) | Why |
|---|---|---|---|
| App Service Plan | F1 Free, no Always On | **B1 Basic**, Always On enabled | Directly fixes the cold-start/blind-window risk - the single highest-leverage change |
| SQL Database | Serverless Free, 60min auto-pause | **Serverless without auto-pause**, or a small provisioned tier (Basic/S0) | The Free tier is capped at one per subscription anyway (a new subscription resets that, but `prod` should get its own predictable tier regardless) |
| Key Vault | as-is | unchanged | Cost negligible at this volume |
| Application Insights | as-is | unchanged + **alert rules** | Cost negligible at this volume; alert rules are the missing piece, not the ingestion cost |

Rough estimate: **~€25-45/month** instead of €0 - not verified against current live Azure pricing, check the
Azure Pricing Calculator before committing. At 50-100 trades/bot/day the workload is I/O-bound (waiting on
exchange REST/WS calls), not CPU-heavy - B1 should comfortably handle the full 3-week pilot ramp-up (up to
~6 bots) without needing autoscaling.

## 3. Running on a home laptop instead of Azure

Technically possible (no Azure-specific runtime dependency - the app is a plain .NET server + SQL Server +
Blazor WASM client), but **not recommended for the actual real-money pilot**, for the same reason section 1
opens with: a home laptop is *more* exposed to exactly the "blind window" failure mode than even the current
Free-tier Azure setup - Windows Update forcing a reboot, the laptop sleeping when the lid closes, a home
power or ISP outage (lower SLA than any cloud region), a router reboot. A UPS covers power loss but not an
ISP outage. The cost saved (~€30/month) is small relative to the risk of a missed/delayed order with real
money behind it. Local/laptop execution remains ideal for what it's already used for this session -
development and the `MasterSimulator` test tool - just not the pilot itself.

## Implementation plan (this document tracks status - update after each step)

Executed step by step per explicit request, documentation + a commit after every step:

1. [x] This document.
2. [x] Azure production infrastructure template ready: `infra/main.bicep` parameterized
   (`appServicePlanSkuName`/`Tier`, `alwaysOn`, `sqlAutoPauseDelay`, `sqlUseFreeLimit`), new
   `infra/main.parameters.prod.json` (B1 Basic, Always On, SQL without auto-pause/free-limit), targeting
   the separate Prod subscription `8f76793e-56ad-4e01-ae9b-819be7464c38` - see `infra/README.md` section
   "Prod-Umgebung". **Not yet actually deployed** - `az deployment group create` against the real
   subscription is a deliberate, user-run step (real cost, real infrastructure), not run automatically.
3. [x] Telegram alerting - `CopyJournalTelegramDecorator`/`TelegramNotifier` forward every Warning/Error
   journal entry, plus an app-startup notification. `RequiresManualSync` flips are now journaled too
   (previously only `ILogger`, not `ICopyJournal` - a real gap, since only the journal reaches Telegram).
   Still needs a **real Bot Token + Chat ID** from the user before it actually alerts anywhere (currently a
   safe no-op everywhere - local, `dev`, and the not-yet-deployed `prod`).
4. [x] `Copytrading:DailyLinkTradeLimit` set for the `prod` environment. New
   `appsettings.Production.json` sets it to **400** (not the code default of 50, which would trip under
   the pilot's expected 50-100 trades/bot/day - see `doc/Feature Copytrading/Deployment-Tasks.md`).
5. [x] Production deployment scripts: `DeployServer.Prod.ps1`/`DeployUi.Prod.ps1`/`UpdateDatabase.Prod.ps1`
   (repo root), fixed to the Prod subscription/resource names (`*-prod-chc`) so there's no parameter to
   get wrong and accidentally deploy to `dev` or vice versa.
6. [x] `EnabledExchanges` decision for `prod`: **`"Bybit"`**, moved into the base `appsettings.json` so it
   applies everywhere (local, `dev`, `prod`) without a per-environment override - see
   `doc/Feature Copytrading/Deployment-Tasks.md`.

### Remaining for an Azure production move (planned, not done) - all real-world actions, none of them run automatically

Not required for the current laptop beta (see status note at the top). Only relevant if the live system moves
from LaptopMK to Azure.

- Create the Prod resource group and run the actual `az deployment group create` against the Prod
  subscription (`infra/README.md`, "Prod-Umgebung").
- Get a Telegram Bot Token + Chat ID (via @BotFather) and pass them into that deployment.
- Run `UpdateDatabase.Prod.ps1` / `DeployServer.Prod.ps1` / `DeployUi.Prod.ps1` (needs
  `CryptoManager.Net.UI/wwwroot/appsettings.json` updated with the Prod deployment's outputs first).
- Generate a fresh `jwtSecret` for Prod - **do not reuse the dev value**.
