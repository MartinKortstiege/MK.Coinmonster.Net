# Reliability Monitoring - planned, not yet implemented

Motivated by a live incident on LaptopMK (real-money accounts, CoinTech02→Copy02 and CoinTech03→Copy03),
2026-08-07: `CopyEngineService` silently stopped processing Master events for 90+ minutes with **zero log
trace** - no crash, no error, nothing. `PositionReconciliationService` kept running fine the whole time,
repeatedly identifying favorable auto-recovery opportunities and "publishing" synthetic entry events every
sweep (logged, looked completely normal) - but `CopyEngineService` never consumed any of them, so nothing
actually got copied. Confirmed via log analysis (`CopyEngineService started` at 08:41:42, then absolute
silence from that logger through 10:23; reproduced again after a fresh restart at 10:31:41, first stall
symptom within ~30s). Root cause not fully pinned down yet - see the code-level gaps below, which are
either the direct cause or at minimum make this exact class of failure structurally invisible.

The user's explicit ask coming out of this: **"Ich brauche 100% Verlässlichkeit dass die Services alle
richtig laufen. Wenn nicht, dann sollte ich per Telegram benachrichtigt werden."** ("I need 100% confidence
the services are all actually running. If not, I should be notified via Telegram.")

## Immediate/already-applied (see git history, not part of this planned feature)

- Defensive logging added to `CopyEngineService.ExecuteAsync`'s previously-100%-silent exit paths (null
  return from `_input.ReadAsync`, the dead-code `OperationCanceledException` catch) and
  `ChannelMasterEventProcessInput.ReadAsync`'s silent cancellation-to-null conversion - so the *next*
  occurrence of this exact failure mode leaves a trace instead of nothing. This is a diagnostic aid, not a
  fix for whatever is actually causing the stall.

## Planned: active heartbeat + Telegram alerting (not started)

The logging fix above only helps if someone happens to go looking at the log file - it doesn't notify
anyone. What's actually needed is active monitoring that pages the user the moment something goes stale,
without requiring them to check logs manually.

**Design sketch** (to be refined into a real plan before implementation):

1. Each critical background service (`CopyEngineService`, `PositionReconciliationService`,
   `MasterTrackerService`, `EquityGuardService` - the full `IBackgroundService` roster in
   `BackgroundServiceManager`) records a "last successful activity" timestamp on every iteration/sweep -
   likely an in-memory `ConcurrentDictionary<string, DateTime>` behind a small shared service (a DB table is
   probably unnecessary/adds its own failure mode - see the very SQL-log-full incident that started this
   whole investigation) into which watching for something isn't itself dependent on).
2. A new lightweight watchdog (itself a `BackgroundService` with its own simple timer loop, deliberately not
   reusing the same infra it's meant to watch) periodically checks every tracked service's last-heartbeat
   age against an expected threshold (per-service, since sweep intervals differ - e.g.
   `Copytrading:ReconciliationIntervalSeconds` vs the event-driven `CopyEngineService`, which needs its own
   "still alive" signal even with no events to process, e.g. a periodic no-op heartbeat rather than only
   updating on real event processing).
3. On staleness, send a Telegram alert to the admin chat (`ITelegramNotifier.NotifyAsync`, the existing
   fixed-admin-chat overload) - and consider *also* the affected group's own user
   (`ITelegramNotifier.NotifyAsync(message, chatId)`) if these services are ever run multi-tenant rather than
   effectively single-operator today.
4. **De-duplication is important**: don't re-alert every watchdog tick for the same ongoing outage - track
   "already alerted for this staleness episode" per service, same pattern `CopyLink.EquityGuardLastWarnedTier`
   already uses for a conceptually similar "don't spam the same warning repeatedly" problem
   (`EquityGuardService.cs`).
5. Stretch/optional: surface current heartbeat state on an admin-only page/endpoint too, for at-a-glance
   verification beyond just "no alert fired yet" - useful for confirming the watchdog itself is trustworthy.

**Open questions to resolve before implementation:**
- What's a sane staleness threshold for `CopyEngineService` specifically, given it's event-driven (no fixed
  sweep interval to compare against) - probably needs its own synthetic periodic heartbeat independent of
  whether real Master events are arriving, so silence-because-no-events and silence-because-stuck are
  distinguishable.
- Whether the watchdog itself needs a "who watches the watchdog" fallback (e.g. an external uptime check
  hitting a `/health` endpoint from outside the process) for the case where the whole process/host is down,
  not just one internal service - that failure mode isn't covered by an in-process watchdog at all.
