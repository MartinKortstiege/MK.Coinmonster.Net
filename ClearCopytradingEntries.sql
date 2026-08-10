-- Loescht alle Copytrading-"Eintraege" (Trade-Historie, Journal, Dedup-Tracking),
-- laesst die Konfiguration (CopyGroups, CopyLinks) unangetastet.
--
-- Reihenfolge ist wegen Foreign Keys wichtig:
--   CopyJournalEntries -> CopyTrades (Restrict) muss vor CopyTrades geloescht werden.
--   ProcessedMasterEvents ist unabhaengig.
--   CopyGroups/CopyLinks werden NICHT angefasst.

SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRANSACTION;

PRINT 'Vor dem Loeschen:';
SELECT 'CopyJournalEntries' AS TableName, COUNT(*) AS RowCount FROM CopyJournalEntries
UNION ALL
SELECT 'CopyTrades', COUNT(*) FROM CopyTrades
UNION ALL
SELECT 'ProcessedMasterEvents', COUNT(*) FROM ProcessedMasterEvents
UNION ALL
SELECT 'CopyGroups (bleibt bestehen)', COUNT(*) FROM CopyGroups
UNION ALL
SELECT 'CopyLinks (bleibt bestehen)', COUNT(*) FROM CopyLinks;

DELETE FROM CopyJournalEntries;
DELETE FROM CopyTrades;
DELETE FROM ProcessedMasterEvents;

PRINT 'Nach dem Loeschen:';
SELECT 'CopyJournalEntries' AS TableName, COUNT(*) AS RowCount FROM CopyJournalEntries
UNION ALL
SELECT 'CopyTrades', COUNT(*) FROM CopyTrades
UNION ALL
SELECT 'ProcessedMasterEvents', COUNT(*) FROM ProcessedMasterEvents
UNION ALL
SELECT 'CopyGroups (unveraendert)', COUNT(*) FROM CopyGroups
UNION ALL
SELECT 'CopyLinks (unveraendert)', COUNT(*) FROM CopyLinks;

COMMIT TRANSACTION;
