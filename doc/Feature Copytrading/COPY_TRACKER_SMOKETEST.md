# Manueller Smoketest: MasterTrackerService (US-3)

Manuelle Verifikation gegen eine echte Börse (Testnet oder Kleinstbeträge auf Live), da
`MasterTrackerService` echte Websocket-/REST-Verbindungen aufbaut und dies nicht sinnvoll in
Unit-Tests abgedeckt werden kann (siehe `CryptoManager.Net.Server.Tests/Copytrading/MasterTrackerServiceTests.cs`
für die simulierte Abdeckung über `IMasterEventSource`-Fakes).

## Voraussetzungen

- Zwei API-Keys auf derselben (Testnet-)Börse: einer als Master, einer als Child (Child wird in
  diesem Test nicht aktiv genutzt, muss aber existieren, damit eine Copy-Gruppe angelegt werden kann).
- `Copytrading:ConfigWatchIntervalSeconds` optional in `appsettings.Development.json` auf einen
  kleinen Wert (z. B. 5) setzen, um nicht auf die Default-30s warten zu müssen.

## Ablauf

1. Server starten, in den Logs nach `MasterTrackerService` filtern.
2. Über die UI (`/copytrading`) eine Copy-Gruppe mit dem Master-Account anlegen (Trading-Modus
   "Spot" wählen für diesen ersten Durchlauf).
3. Innerhalb eines Konfigurations-Zyklus sollte im Log erscheinen:
   `Started master tracking session for group {GroupId} (...)`.
4. Auf der Börse (im Testnet-UI oder per API) mit dem Master-Account einen Market-Buy für ein
   liquides Symbol (z. B. BTCUSDT) ausführen.
5. Innerhalb weniger Sekunden sollte ein `CopyJournalEntry` mit `EventType = MasterEntryFilled`
   für die Gruppe erscheinen (per DB-Query, da die Journal-UI erst in US-7 gebaut wird):
   ```sql
   SELECT TOP 10 * FROM CopyJournalEntries WHERE CopyGroupId = <id> ORDER BY Timestamp DESC
   ```
6. Eine Take-Profit- oder Stop-Loss-Order für die offene Position auf dem Master platzieren.
   Erwartet: ein Journal-Eintrag `MasterTpSet` bzw. `MasterSlSet` mit dem korrekten Preis in
   `MessageJson`.
7. Die TP/SL-Order verschieben (Preis ändern). Erwartet: `MasterTpMoved`/`MasterSlMoved`.
8. Die TP/SL-Order stornieren. Erwartet: `MasterTpCancelled`/`MasterSlCancelled`.
9. Die Position mit einem Market-Sell schließen. Erwartet: `MasterExitFilled`.
10. Den Server neu starten, während die Gruppe aktiv ist. Nach dem Neustart sollte
    `MasterTrackerService` die Session wieder aufnehmen (Log-Zeile wie in Schritt 3), und ein
    erneut vom REST-Catch-up gemeldetes, bereits verarbeitetes Ereignis darf **keinen** doppelten
    Journal-Eintrag erzeugen (`ProcessedMasterEvents`-Tabelle prüfen).
11. Optional (Futures): Schritte 2–9 mit Trading-Modus "Futures" auf einem Futures-Testnet-Account
    wiederholen — TP/SL werden hier aus `SharedPosition.TakeProfitPrice`/`StopLossPrice` abgeleitet
    (Positions-Diffing), nicht aus Trigger-Orders.

## Bekannte v1-Einschränkung

Eine bereits **vor** dem Start des Trackings bestehende Spot-Position (gekauft, bevor die Gruppe
aktiviert wurde, oder über einen Service-Neustart hinweg) hat keinen bekannten Einstandspreis —
TP/SL-Trigger-Orders für dieses Symbol werden erst ab dem nächsten frischen Entry des Masters
klassifiziert. Für diesen Smoketest daher mit einer frischen Position beginnen (Schritt 4).
