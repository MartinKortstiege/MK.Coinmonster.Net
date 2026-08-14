-- Setzt die CryptoManager-Runtime-Datenbank auf einen "leeren Trading-Zustand" zurueck:
-- Copytrading- und Signal-Trading-Konfiguration+Historie, allgemeine Order-/Trade-/Balance-
-- Historie und Sessions werden komplett geloescht. NUR Users und UserApiKeys bleiben bestehen
-- (so wie besprochen: "alle Tradedaten loeschen, nur die API-Keys bestehen lassen").
--
-- Reihenfolge basiert auf den tatsaechlichen Foreign-Key-Constraints der DB (per
-- sys.foreign_keys ausgelesen, nicht nur aus dem C#-Modell abgeleitet) - referenzierende
-- Tabellen werden immer vor der referenzierten Tabelle geloescht.
--
-- __EFMigrationsHistory wird nie angefasst. Ein optionaler, standardmaessig auskommentierter
-- zweiter Block ganz unten loescht zusaetzlich reine Referenz-/Cache- und UI-Konfigurationsdaten,
-- die keine "Tradedaten" im engeren Sinn sind (siehe Kommentar dort).

SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRANSACTION;

PRINT 'Vor dem Loeschen:';
SELECT 'CopyGroups' AS TableName, COUNT(*) AS RowCount FROM CopyGroups
UNION ALL SELECT 'CopyLinks', COUNT(*) FROM CopyLinks
UNION ALL SELECT 'CopyTrades', COUNT(*) FROM CopyTrades
UNION ALL SELECT 'CopyJournalEntries', COUNT(*) FROM CopyJournalEntries
UNION ALL SELECT 'CopyLinkSymbolBlocks', COUNT(*) FROM CopyLinkSymbolBlocks
UNION ALL SELECT 'MasterTrades', COUNT(*) FROM MasterTrades
UNION ALL SELECT 'ProcessedMasterEvents', COUNT(*) FROM ProcessedMasterEvents
UNION ALL SELECT 'FuturesTrades', COUNT(*) FROM FuturesTrades
UNION ALL SELECT 'SignalGroups', COUNT(*) FROM SignalGroups
UNION ALL SELECT 'SignalLinks', COUNT(*) FROM SignalLinks
UNION ALL SELECT 'SignalTrades', COUNT(*) FROM SignalTrades
UNION ALL SELECT 'SignalPositions', COUNT(*) FROM SignalPositions
UNION ALL SELECT 'SignalJournalEntries', COUNT(*) FROM SignalJournalEntries
UNION ALL SELECT 'SignalLinkSymbolBlocks', COUNT(*) FROM SignalLinkSymbolBlocks
UNION ALL SELECT 'SignalPendingApprovals', COUNT(*) FROM SignalPendingApprovals
UNION ALL SELECT 'SignalCorrelationPendingApprovals', COUNT(*) FROM SignalCorrelationPendingApprovals
UNION ALL SELECT 'ProcessedSignalEvents', COUNT(*) FROM ProcessedSignalEvents
UNION ALL SELECT 'SignalSources', COUNT(*) FROM SignalSources
UNION ALL SELECT 'TelegramParseTemplates', COUNT(*) FROM TelegramParseTemplates
UNION ALL SELECT 'TelegramParserTestCases', COUNT(*) FROM TelegramParserTestCases
UNION ALL SELECT 'TelegramPollStates', COUNT(*) FROM TelegramPollStates
UNION ALL SELECT 'SimulatorPlans', COUNT(*) FROM SimulatorPlans
UNION ALL SELECT 'SimulatorPlanEntries', COUNT(*) FROM SimulatorPlanEntries
UNION ALL SELECT 'SimulatorPositions', COUNT(*) FROM SimulatorPositions
UNION ALL SELECT 'SimulatorBalances', COUNT(*) FROM SimulatorBalances
UNION ALL SELECT 'SimulatorOrders', COUNT(*) FROM SimulatorOrders
UNION ALL SELECT 'UserBalances', COUNT(*) FROM UserBalances
UNION ALL SELECT 'UserExternalBalances', COUNT(*) FROM UserExternalBalances
UNION ALL SELECT 'UserOrders', COUNT(*) FROM UserOrders
UNION ALL SELECT 'UserTrade', COUNT(*) FROM UserTrade
UNION ALL SELECT 'UserUpdates', COUNT(*) FROM UserUpdates
UNION ALL SELECT 'UserValuations', COUNT(*) FROM UserValuations
UNION ALL SELECT 'RefreshTokens', COUNT(*) FROM RefreshTokens
UNION ALL SELECT 'UserTokens', COUNT(*) FROM UserTokens
UNION ALL SELECT 'Users (bleibt bestehen)', COUNT(*) FROM Users
UNION ALL SELECT 'UserApiKeys (bleibt bestehen)', COUNT(*) FROM UserApiKeys;

-- ---------------------------------------------------------------------------
-- Copytrading (Journal/Blocks/Trades vor Links/MasterTrades/ProcessedEvents,
-- diese wiederum vor CopyGroups)
-- ---------------------------------------------------------------------------
DELETE FROM CopyJournalEntries;
DELETE FROM CopyLinkSymbolBlocks;
DELETE FROM CopyTrades;
DELETE FROM MasterTrades;
DELETE FROM ProcessedMasterEvents;
DELETE FROM CopyLinks;
DELETE FROM CopyGroups;

-- ---------------------------------------------------------------------------
-- Signal-Trading (gleiches Prinzip: abhaengige Tabellen zuerst)
-- ---------------------------------------------------------------------------
DELETE FROM SignalJournalEntries;
DELETE FROM SignalPendingApprovals;
DELETE FROM SignalLinkSymbolBlocks;
DELETE FROM SignalTrades;
DELETE FROM SignalCorrelationPendingApprovals;
DELETE FROM SignalLinks;
DELETE FROM SignalPositions;
DELETE FROM TelegramParserTestCases;
DELETE FROM TelegramParseTemplates;
DELETE FROM ProcessedSignalEvents;
DELETE FROM SignalGroups;
DELETE FROM SignalSources;
DELETE FROM TelegramPollStates;

-- ---------------------------------------------------------------------------
-- Signal-Trading-Simulator (Backtesting/Replay-Historie)
-- ---------------------------------------------------------------------------
DELETE FROM SimulatorPlanEntries;
DELETE FROM SimulatorPlans;
DELETE FROM SimulatorPositions;
DELETE FROM SimulatorBalances;
DELETE FROM SimulatorOrders;

-- ---------------------------------------------------------------------------
-- Allgemeine Order-/Trade-/Balance-Historie je Account (nur an UserApiKeys/
-- Users gekoppelt, keine Abhaengigkeiten untereinander)
-- ---------------------------------------------------------------------------
DELETE FROM FuturesTrades;
DELETE FROM UserBalances;
DELETE FROM UserExternalBalances;
DELETE FROM UserOrders;
DELETE FROM UserTrade;
DELETE FROM UserUpdates;
DELETE FROM UserValuations;

-- ---------------------------------------------------------------------------
-- Sessions/Tokens - Achtung: loescht das hier, wird jede aktuell eingeloggte
-- Session abgemeldet (neuer Login noetig) und jeder offene Email-Bestaetigungs-/
-- Passwort-Reset-Link ungueltig.
-- ---------------------------------------------------------------------------
DELETE FROM RefreshTokens;
DELETE FROM UserTokens;

PRINT 'Nach dem Loeschen:';
SELECT 'CopyGroups' AS TableName, COUNT(*) AS RowCount FROM CopyGroups
UNION ALL SELECT 'CopyLinks', COUNT(*) FROM CopyLinks
UNION ALL SELECT 'CopyTrades', COUNT(*) FROM CopyTrades
UNION ALL SELECT 'SignalGroups', COUNT(*) FROM SignalGroups
UNION ALL SELECT 'SignalSources', COUNT(*) FROM SignalSources
UNION ALL SELECT 'SimulatorPlans', COUNT(*) FROM SimulatorPlans
UNION ALL SELECT 'UserOrders', COUNT(*) FROM UserOrders
UNION ALL SELECT 'RefreshTokens', COUNT(*) FROM RefreshTokens
UNION ALL SELECT 'Users (unveraendert)', COUNT(*) FROM Users
UNION ALL SELECT 'UserApiKeys (unveraendert)', COUNT(*) FROM UserApiKeys;

COMMIT TRANSACTION;

-- =============================================================================
-- OPTIONAL - standardmaessig NICHT ausgefuehrt (siehe GO-Trenner + Kommentar
-- unten). Das hier sind reine Referenz-/Cache-Tabellen (werden von den
-- Processor.*-Hintergrunddiensten sowieso automatisch neu befuellt, keine
-- Foreign-Key-Verbindung zu irgendeiner der obigen Tabellen) und eine
-- persoenliche UI-Einstellung (angepinnte Coins im Dashboard-Quick-View) -
-- keine "Tradedaten" im eigentlichen Sinn. Nur ausfuehren, wenn das ebenfalls
-- gewuenscht ist - dazu den Kommentarblock manuell entfernen.
-- =============================================================================
/*
BEGIN TRANSACTION;
DELETE FROM UserQuickViewConfigurations;
DELETE FROM Symbols;
DELETE FROM FiatPrices;
DELETE FROM ExchangeAssets;
DELETE FROM Assets;
COMMIT TRANSACTION;
*/
