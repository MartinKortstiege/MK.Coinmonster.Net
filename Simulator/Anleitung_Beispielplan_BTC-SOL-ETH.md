# Börsensimulator: Beispiel-Ablaufplan manuell ausführen (BTC/SOL/ETH Demo)

Diese Anleitung beschreibt, wie der mitgelieferte Beispiel-Ablaufplan
[`Ablaufplan_BTC-SOL-ETH_Demo.csv`](Ablaufplan_BTC-SOL-ETH_Demo.csv) über die UI
(`https://localhost:7088`, Debug-Session in Visual Studio) manuell importiert und abgespielt wird.

## Was der Plan enthält

Drei Symbole, je: Entry mit 10 $, Erhöhung um weitere 10 $ (Position danach 20 $), Exit mit Gewinn.
Die "Laufzeit" ist rein über die Zeitstempel im Plan simuliert (fake) - im schnellen Replay-Modus
(Child ebenfalls "Simulator") läuft zwischen den 9 Zeilen jeweils eine kurze, feste Pause von 2 Sekunden
(`Simulator:FastModeStepDelaySeconds`, per appsettings änderbar), damit die einzelnen Trades im Dashboard
live mitverfolgt werden können statt alle im selben Augenblick zu erscheinen - unabhängig von den echten,
im Plan hinterlegten Zeitdifferenzen.

| Symbol  | Entry-Preis | Entry 1 + 2 (je 10 $) | Exit-Preis | Gewinn | "Laufzeit" lt. Zeitstempel |
|---------|------------:|-----------------------|-----------:|-------:|------------------------------|
| BTCUSDT | 60 000      | 09:00:00 / 09:01:00    | 63 000     | +5 %   | 5 Minuten (09:00:00 → 09:05:00) |
| SOLUSDT | 150         | 09:00:10 / 09:01:10    | 161,25     | +7,5 % | 10 Minuten (09:00:10 → 09:10:10) |
| ETHUSDT | 3 000       | 09:00:20 / 09:01:20    | 3 300      | +10 %  | 20 Minuten (09:00:20 → 09:20:20) |

Erwarteter PnL je Symbol (Positionsgröße 20 $ zum jeweiligen Entry-Preis): BTC ≈ +1,00 $,
SOL ≈ +1,50 $, ETH ≈ +2,00 $ - nützlich, um nach dem Replay im Dashboard zu prüfen, ob alles korrekt
durchgelaufen ist.

## Voraussetzung: Datenbank-Migration

Die neuen Simulator-Tabellen (`SimulatorPlans`, `SimulatorPlanEntries`, `SimulatorPositions`,
`SimulatorBalances`, `SimulatorOrders`) existieren noch **nicht** in der lokalen Dev-Datenbank
(`Cryptomanager`). Solange die Debug-Session in Visual Studio läuft, sind die Projekt-DLLs gesperrt und
weder ein Rebuild noch `dotnet ef database update` sind möglich.

1. Debug-Session in Visual Studio stoppen (Shift+F5).
2. Migration anwenden (einmalig):
   ```powershell
   dotnet ef database update --project CryptoManager.Net.Server/CryptoManager.Net.Database/CryptoManager.Net.Database.csproj --startup-project CryptoManager.Net.Server/CryptoManager.Net/CryptoManager.Net.csproj
   ```
3. Debug-Session in Visual Studio neu starten (F5), damit Server und UI mit dem neuen Simulator-Code laufen.

## Schritt-für-Schritt

1. **Login** auf `https://localhost:7088`.
2. **API Configuration** öffnen (User-Menü oben rechts) → **API Key hinzufügen**:
   - Master-Account: Exchange = `Simulator`, beliebiger Name (z. B. "Sim Master"), Key/Secret beliebig
     (werden nicht geprüft).
   - Child-Account: Exchange = `Simulator` (für den schnellen Replay-Modus) **oder** ein echter
     Demo/Testnet-Account (z. B. Bybit Demo) für einen Test mit echter Orderausführung. **Niemals** ein
     Live-Environment als Child verwenden - der Simulator lehnt den Start sonst hart ab (siehe unten).
3. In der API-Key-Tabelle bei der **Master**-Zeile auf **"Ablaufplan"** klicken → die Datei
   `Ablaufplan_BTC-SOL-ETH_Demo.csv` hochladen. Die 9 Zeilen (3× Entry-Entry-Exit) sollten ohne Fehler
   importiert werden.
4. **Copytrading** → neue Copy-Gruppe anlegen:
   - Master = der eben angelegte Simulator-Account.
   - Child verlinken (Factor 1, Enabled).
5. Gruppe auf **Active** setzen. `MasterTrackerService` startet daraufhin automatisch (nächster 30s-Sweep)
   den Replay im Hintergrund.
6. Ergebnis prüfen:
   - **Positions / P&L Tab** der Copy-Gruppe: Master- und Child-Trades für BTCUSDT/SOLUSDT/ETHUSDT.
   - **Futures Dashboard**: offene/geschlossene Positionen des Simulator-Accounts.
   - Nach Abspielen aller 9 Zeilen springt die Gruppe automatisch auf **Paused** (Replay fertig) - das
     ist das Signal, dass der Durchlauf abgeschlossen ist, kein Fehlerzustand.

## Sicherheitshinweis

Es gibt in diesem Feature **keinen Bypass**: Ist bei der aktiven Gruppe irgendein enabled Child-Account
auf ein `live`-Environment konfiguriert, verweigert der Simulator den Start komplett (kein Trade wird
ausgeführt) und schreibt einen Error-Eintrag ins Copy-Journal. Es kann also nichts über dieses Feature auf
einem echten Live-Account landen.

## CSV-Format (zum eigenen Anpassen)

```
SequenceNumber,Timestamp,EventType,Symbol,BaseAsset,QuoteAsset,PositionSide,Qty,Price,ExchangeOrderId
```

- `Timestamp`: ISO-8601 UTC, z. B. `2026-08-04T09:00:00Z`.
- `EventType`: `Entry` oder `Exit`.
- `PositionSide`: `Long` oder `Short`.
- Keine eigene `Side`-Spalte - die Kauf-/Verkaufsrichtung wird beim Replay immer aus
  `EventType`+`PositionSide` abgeleitet, damit eine Handbearbeitung nicht zu Widersprüchen führen kann.
- `ExchangeOrderId` muss innerhalb der Datei eindeutig sein.
- Eine `Entry` ohne späteren `Exit` ist kein Fehler (bewusst offen gelassene Position).
