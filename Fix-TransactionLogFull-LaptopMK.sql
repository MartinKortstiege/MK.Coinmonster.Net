-- Fix for "The transaction log for database 'Cryptomanager-Runtime' is full due to 'LOG_BACKUP'"
-- (confirmed live on LaptopMK, 2026-08-07 00:54 onward - every DB write since then failed, causing both
-- the login problem - AuthService.RefreshRefreshTokenAsync couldn't persist the refresh token - and the
-- Copytrading sync stoppage).
--
-- Run this in SSMS / sqlcmd against the LaptopMK SQL Server instance, connected to master (not the
-- Cryptomanager-Runtime database itself, since ALTER DATABASE requires being outside it).
--
-- Order matters here, and is deliberately NOT "backup first" - the log is full precisely because a log
-- backup can't complete (that's what LOG_BACKUP as the stall reason means), so attempting one first can
-- itself fail or hang if disk space is also tight. Switching to SIMPLE recovery is a pure metadata change
-- (needs no extra disk space) and immediately unblocks log truncation - do that first to get the server
-- healthy again, THEN take a full backup once there's actually free space to write one to.

USE master;
GO

-- 1. Switch recovery model to SIMPLE. This is a real, permanent change: point-in-time restore (restoring
--    to a specific moment via log backups) stops being possible - only restoring to the last full/diff
--    backup. Acceptable here: this is the LaptopMK Runtime instance (not a production system with an RPO
--    requirement), and this project doesn't currently run a scheduled log-backup job anyway (that's
--    exactly how the log filled up - LOG_BACKUP pending forever with nothing ever completing one). If
--    point-in-time recovery is wanted later, only reintroduce FULL recovery together with an actual
--    scheduled log-backup job (e.g. SQL Server Agent, or Ola Hallengren's maintenance scripts) - FULL
--    recovery with no log backups will just refill the log and reproduce this exact incident.
ALTER DATABASE [Cryptomanager-Runtime] SET RECOVERY SIMPLE;
GO

-- 2. Force a checkpoint - marks the now-inactive log records as reusable immediately rather than waiting
--    for the next automatic checkpoint.
USE [Cryptomanager-Runtime];
GO
CHECKPOINT;
GO

-- 3. Shrink the physical .ldf file - step 1/2 free space *inside* the log file for SQL Server to reuse,
--    but the file itself stays at its already-bloated size on disk until explicitly shrunk. This is what
--    actually gives the space back to the OS (i.e. what fixes "disk full").
--    Find the log file's logical name first - it's usually named "<db>_log", but confirm rather than assume:
SELECT name, physical_name, size / 128.0 AS size_MB, max_size
FROM sys.master_files
WHERE database_id = DB_ID('Cryptomanager-Runtime');
GO

-- Then shrink it (replace the name below if the query above shows something other than
-- "Cryptomanager-Runtime_log" - this is SQL Server's default naming, not guaranteed). Target size 512MB is
-- a reasonable steady-state ceiling for this app's write volume - adjust if it turns out too small and
-- keeps needing to autogrow again immediately.
DBCC SHRINKFILE (N'Cryptomanager-Runtime_log', 512);
GO

-- 4. Verify: recovery model should now read SIMPLE, and log_reuse_wait_desc should no longer say
--    LOG_BACKUP (NOTHING or CHECKPOINT is expected/healthy).
SELECT name, recovery_model_desc, log_reuse_wait_desc
FROM sys.databases
WHERE name = 'Cryptomanager-Runtime';
GO

-- 5. Once free disk space is confirmed (check the actual drive, not just this database), take a full
--    backup as a fresh safety baseline - the old log-backup chain is void now anyway (step 1 broke it),
--    so a full backup is the only kind of restore point available until the next one. Point this at a
--    path with confirmed free space - if C: is still tight, use a different drive.
-- BACKUP DATABASE [Cryptomanager-Runtime]
--     TO DISK = N'D:\Backups\Cryptomanager-Runtime_full.bak'
--     WITH INIT, COMPRESSION, STATS = 10;
-- GO
