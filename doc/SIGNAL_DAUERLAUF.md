# Signal-Trading Dauerlauf (1-Woche-Soak-Test)

Anleitung für einen mehrtägigen Testlauf des Signal-Trading-Pipelines (ST-6/ST-7) gegen einen echten
Bybit-Testnet-Child, mit `CryptoManager.Net.Signals.SignalSimulator` als Signalquelle. Ziel: über einen
längeren Zeitraum echte Betriebslast erzeugen (Opens, Modifies, PartialCloses, Closes, kaputte Referenzen,
Duplikate, stale Signale) und prüfen, dass die Ausführungs-, Schutz- und Reconciliation-Schicht dabei stabil
bleiben, ohne dass jemand manuell eingreifen muss.

> Nicht auf einem produktiven Server mit echten Nutzerkonten durchführen - immer eine eigene, separate
> Signal-Gruppe mit einem dedizierten Bybit-Testnet-Child verwenden. Der Simulator verweigert den Start gegen
> einen Live-Child, sofern nicht explizit `--confirm-live` übergeben wird - das sollte für einen Dauerlauf nie
> nötig sein.

## Voraussetzungen

1. Ein Benutzerkonto in der App mit:
   - Einer Signal-Gruppe, deren `SignalSource` vom Typ **Manual** ist.
   - Genau einem aktivierten `SignalLink` auf einen **Bybit-Testnet**-Child-API-Key (Environment `testnet`).
2. Die App läuft erreichbar (lokal oder auf einer Testinstanz) - `--base-url` des Simulators zeigt darauf.
3. `dotnet` SDK zum Bauen/Ausführen des Simulator-Projekts.

## Simulator starten

```
dotnet run --project CryptoManager.Net.Server/CryptoManager.Net.Signals.SignalSimulator -- \
  --group <SignalGroup Id oder Name> \
  --email <login-email> \
  --password <login-passwort> \
  --base-url https://localhost:7301 \
  --coins 5 \
  --interval 30 \
  --chaos-rate 15 \
  --csv signal-dauerlauf.csv
```

Details zu allen Optionen: `CryptoManager.Net.Server/CryptoManager.Net.Signals.SignalSimulator/README.md`.

Für einen echten Dauerlauf über mehrere Tage empfiehlt sich `--interval 60` bis `120` (nicht zu aggressiv -
das Ziel ist realistische Dauerlast, kein Stresstest) und `--coins 3-5`. Den Prozess in einer Session laufen
lassen, die einen Rechner-Neustart übersteht (z. B. `tmux`/`screen` unter Linux, ein Windows-Dienst, oder
schlicht ein Server, der durchläuft) - der Simulator selbst hat keine eigene Persistenz/Fortsetzung nach
einem Abbruch, ein Neustart beginnt einfach mit leeren Slots neu.

## Was während des Dauerlaufs zu beobachten ist

- **`GET /system/reliability`** (oder die entsprechende UI-Seite, falls vorhanden) - `SignalReconciliationService`
  muss durchgehend heartbeaten (`ServiceHeartbeatNames.SignalReconciliation`). Ein Ausbleiben des Heartbeats
  über die konfigurierte Schwelle hinaus deutet auf einen Absturz/Deadlock in der Reconciliation-Sweep-Schleife
  hin.
- **Die Signal-Gruppen-Seite** (`/signals/{id}`) - der Signal-Feed sollte durchgehend neue `Received`-Einträge
  zeigen (mindestens alle `--interval` Sekunden), keine langen Lücken.
- **Die Positions-Seite** (`/signals/{id}/positions`) - der Reconciliation-Status-Dot pro Zeile sollte
  überwiegend grün (`InSync`) sein. Anhaltendes Rot (`Diverged`) über mehrere Sweep-Intervalle hinweg ohne
  erkennbaren Grund ist ein Abbruchkriterium (siehe unten).
- **Die Simulator-CSV** - `Result`-Spalte nach `FAIL` filtern. Ein `FAIL` bei einer normalen Aktion (Open/
  ModifyTpSl/PartialClose/Close) ist ein echter Fehler und wert, sofort untersucht zu werden. Ein `FAIL`/`OK`
  bei einer `Chaos-*`-Zeile ist informativ, kein automatischer Fehlschlag (siehe die README des Simulators für
  die erwarteten Ergebnisse dieser Zeilen).
- **Server-Logs** - `SignalReconciliationService`/`SignalTradeExecutor`/`SignalGuardService` loggen auf
  `Error`/`Critical` bei unerwarteten Zuständen; ein sauberer Dauerlauf sollte über die volle Laufzeit keine
  `Critical`-Logzeile produzieren.

## Abbruchkriterien

Den Dauerlauf sofort stoppen und untersuchen, wenn eines der folgenden Kriterien eintritt:

1. **`SignalReconciliationService` heartbeated nicht mehr** (Reliability-Watchdog-Alarm oder manuell geprüft)
   - deutet auf eine unbehandelte Exception in der Sweep-Schleife hin, die die eigentliche
     `catch (Exception ex)`-Absicherung in `ExecuteAsync` umgangen hat.
2. **Eine `SignalTrade`-Zeile bleibt dauerhaft `Diverged`**, obwohl auf dem Kind-Account manuell keine
   TP/SL-Abweichung erkennbar ist - deutet auf einen Bug in `SignalReconciliationCalculator`/der
   Toleranzberechnung hin.
3. **Der Simulator meldet wiederholt `FAIL` bei einer normalen (nicht Chaos-) Aktion**, obwohl `PostSuccess`
   `true` war - die Signal-Ausführung selbst funktioniert, aber das Ergebnis kommt nie auf dem Kind-Account an
   (oder zu spät über den `--verify-timeout` hinaus).
4. **Eine reale Kind-Position bleibt offen, obwohl der zugehörige `SignalTrade` als `Closed` markiert ist** (
   oder umgekehrt) - eine echte Divergenz zwischen App-Zustand und Exchange-Realität, die der
   Reconciliation-Service eigentlich hätte einfangen müssen.
5. **Speicher-/Verbindungswachstum** auf dem Server (viele offene DB-Verbindungen, wachsender Arbeitsspeicher
   über Tage) - deutet auf ein Leak in der Sweep- oder Executor-Schleife hin.
6. **Der Simulator-Prozess selbst stürzt ab** (nicht nur eine einzelne Aktion schlägt fehl, sondern der
   gesamte Prozess beendet sich) - als Bug im Simulator selbst behandeln, nicht in der App.

Bei jedem Abbruch: den Zeitpunkt notieren, die letzten CSV-Zeilen und Server-Logs um diesen Zeitpunkt herum
sichern, bevor weitere Aktionen (Neustart, Aufräumen) den Zustand verändern.

## Nach dem Lauf

- Offene Positionen werden vom Simulator beim Beenden **nicht** automatisch geschlossen - manuell über die
  Positions-Seite oder direkt auf Bybit Testnet schließen.
- Die CSV-Datei als Audit-Trail des Laufs aufbewahren, insbesondere bei einem Abbruch.
