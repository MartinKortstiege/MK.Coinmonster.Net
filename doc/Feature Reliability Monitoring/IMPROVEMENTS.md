## Geschlossene Tasks

## 🟢 Feature: heartbeat tracking + Telegram watchdog for critical background services

Motivated by a live incident on LaptopMK (real-money accounts, CoinTech02→Copy02 and CoinTech03→Copy03),
2026-08-07: `CopyEngineService` silently stopped processing Master events for 90+ minutes with **zero log
trace** - no crash, no error, nothing. `PositionReconciliationService` kept running fine the whole time,
repeatedly identifying favorable auto-recovery opportunities and "publishing" synthetic entry events every
sweep (logged, looked completely normal) - but `CopyEngineService` never consumed any of them, so nothing
actually got copied. The user's explicit ask coming out of this: **"Ich brauche 100% Verlässlichkeit dass
die Services alle richtig laufen. Wenn nicht, dann sollte ich per Telegram benachrichtigt werden."**

A defensive-logging-only fix shipped first (git history: `CopyEngineService.cs`/
`ChannelMasterEventProcessInput.cs`) - it only helps if someone manually greps the log file. This entry
covers the actual watchdog built on top of it.

**Shipped**:
- `IServiceHeartbeatTracker`/`ServiceHeartbeatTracker` (`Services/`) - in-memory `ConcurrentDictionary<string,
  DateTime>` "I'm alive" board, deliberately not DB-backed (a DB table would add its own failure mode into
  the very thing meant to detect failures - same reasoning as the SQL-log-full incident that started this
  investigation). `CopyEngineService`, `PositionReconciliationService`, `MasterTrackerService`, and
  `EquityGuardService` each record a heartbeat once per loop iteration, regardless of whether that
  iteration's own work succeeded or threw - `CopyEngineService` reuses its existing independent 10s
  heartbeat `Task.Run` (decoupled from the event-read path, proven live to keep firing even when the
  channel-read path itself was fully stalled) rather than adding a second one.
- `ReliabilityMonitoringOptions` (`Services/`) - single source of truth for per-service staleness thresholds
  (`CopyEngineService` 60s, `PositionReconciliationService` 120s, `EquityGuardService`/`MasterTrackerService`
  150s - justified against each service's own loop interval and its lack of a per-call REST/websocket
  timeout, which is a real, separate follow-up, not fixed here) and the shared `IsStale` rule, so the
  watchdog's alert and the health endpoint's JSON can never disagree. A service with no heartbeat yet is
  judged against the watchdog's own process-start time, so it only trips once it's genuinely been silent
  that long - no false positive in the first seconds of boot, no permanent invisibility either.
- `ReliabilityWatchdogService` (`Services/`, new `IBackgroundService`) - its own 30s timer loop, calls
  `ITelegramNotifier.NotifyAsync` (fixed admin chat) directly on a fresh stale→OK or OK→stale transition
  only (de-duplicated via an in-memory `HashSet<string>` - no re-alert every tick for an ongoing outage).
  Deliberately does **not** go through `ICopyJournal`: every journal entry is already auto-forwarded to the
  same Telegram chat by `CopyJournalTelegramDecorator`, so going through both would double-send, and a
  system-wide "service X is stale" event has no natural `userId`/`copyGroupId` to log it under anyway.
- `GET /System/reliability` (`SystemController.cs`) - unauthenticated, no DB calls, returns HTTP 503 (not
  200) when anything is stale so a plain "is this URL returning 200" external uptime monitor reflects real
  health, alongside a detailed per-service JSON body either way. Explicitly opts out of the controller's
  class-level response cache so a real outage can never hide behind a cached "still healthy" response. This
  is the "who watches the watchdog" answer for a whole-process/host-down scenario - wiring an actual external
  monitor (UptimeRobot/healthchecks.io/etc.) to this URL is the user's own follow-up step, not built here.
- 11 new tests (`Services/ServiceHeartbeatTrackerTests.cs`, `Services/ReliabilityWatchdogServiceTests.cs`)
  plus one heartbeat-wiring regression test added to each of the 4 existing service test fixtures - fresh/
  stale/recovered transitions, de-dup, never-heartbeated handling, one-service-stale-doesn't-affect-another.
  421 tests passing (406 + 15 new).

**Deliberately out of scope for this pass** (not built): a new Blazor admin page (the JSON endpoint is the
full deliverable), per-call timeouts inside the 3 sweep-based services' REST/websocket calls (the loop-level
heartbeat still correctly reads as stale if one hangs, just without pinpointing which call), and a deeper
per-group-session heartbeat inside `MasterTrackerService` (its heartbeat only proves the session-management
loop itself is alive, not that every individual session is still processing).
