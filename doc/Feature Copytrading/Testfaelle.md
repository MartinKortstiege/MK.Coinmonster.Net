# Copytrading — Testfälle

Deckt die gesamte im Rahmen dieses Features gebaute Funktionalität ab: Gruppen-/Link-Verwaltung,
Entry-/Exit-Kopie (Long & Short), TP/SL-Sync, Hedge-Mode, Positions-Dashboard, Reconciliation-Sicherheitsnetz,
Daily-Limit-Bremse, Copy-Regeln-Engine (Abschnitt 17) und Journal. Basis: `doc/Feature Copytrading/IMPROVEMENTS.md`
(Bug-/Feature-Historie) und Code-Review von `CopyController`, `CopyTradeExecutor`, `MasterOrderClassifier`,
`PositionReconciliationService`, `CopyLinkRuleValidator`, `CopyRoleValidator`, `VolumeCalculator`,
`RuleEvaluator`, `CopyRuleCalculator` (Stand: 2026-08-07).

**Zuletzt aktualisiert 2026-08-07**: Daily-Limit-Bremse (Abschnitt 13) pausiert die Gruppe nicht mehr
(Incident-Fix), neuer Abschnitt 17 für die Copy-Regeln-Engine + Force-Copy (bisher nur automatisiert, noch
nicht manuell/im Browser getestet).

## Legende

- **Prio**: H = Hoch (Kernfunktion / Geld-relevant), M = Mittel, N = Niedrig (Edge Case / kosmetisch)
- **Voraussetzung (Standard)**: zwei Bybit-Testnet-Konten (Master, Child), Trading-Mode `Futures`
  (PerpetualLinear) sofern nicht anders angegeben; Copy-Gruppe `Status = Active`, Link `Enabled = true`,
  `Factor = 1.0`, `RequiresManualSync = false`, sofern nicht anders angegeben.
- Sync-Toleranz (Abschnitt 11/12): **2 %**, faktor-normalisiert (`CopySyncCalculator.IsInSync`).
- Daily-Limit-Standard: **50** CopyTrade-Zeilen/24h/Link (`Copytrading:DailyLinkTradeLimit`).
- Reconciliation-Sweep-Intervall Standard: **15 s** (`Copytrading:ReconciliationIntervalSeconds`).

---

## 1. Copy-Gruppen verwalten (`CopytradingGroupsPage.razor`, `CopyController` Gruppen-Endpunkte)

| ID | Schritte | Erwartetes Ergebnis | Prio |
|---|---|---|---|
| TC-GRP-01 | Neue Gruppe anlegen: Name, Master-Account, Trading-Mode `Futures` wählen, speichern. | Gruppe wird mit `Status = Active` angelegt, erscheint in der Liste, Journal-Eintrag `GroupCreated`. | H |
| TC-GRP-02 | Neue Gruppe mit Trading-Mode `Spot` anlegen. | Gruppe wird angelegt (Spot ist unterstützt), erscheint in der Liste. | M |
| TC-GRP-03 | Gruppe ohne Namen oder ohne Master-Account speichern (UI). | Speichern-Button bleibt deaktiviert bzw. Validierungsfehler, keine Gruppe wird angelegt. | M |
| TC-GRP-04 | Master-Account wählen, der kein konfigurierter API-Key ist (z. B. simuliert per API-Call ohne gültige AccountId). | Fehler `NoApiKeyConfigured`, Gruppe wird nicht angelegt. | N |
| TC-GRP-05 | Bestehende Gruppe umbenennen. | Name wird gespeichert, `UpdatedAt` aktualisiert, Journal `GroupUpdated` mit altem/neuem Namen. | M |
| TC-GRP-06 | Master-Account einer bestehenden Gruppe ändern (neuer, unbenutzter Account). | Änderung wird übernommen, Rollen-Prüfung läuft erneut (siehe Abschnitt 3). | M |
| TC-GRP-07 | Trading-Mode einer bestehenden Gruppe ändern (Dialog im Edit-Modus). | Feld ist im UI nur lesbar (`MudField`) — keine Änderung möglich. | N |
| TC-GRP-08 | Gruppe pausieren (`Pause`-Button), während Status bereits `Active`. | `Status = Paused`, Journal `GroupPaused`. | H |
| TC-GRP-09 | Bereits pausierte Gruppe erneut pausieren. | No-Op: Status bleibt `Paused`, **kein** zusätzlicher Journal-Eintrag. | N |
| TC-GRP-10 | Pausierte Gruppe fortsetzen (`Resume`). | `Status = Active`, Journal `GroupResumed`, Entry-Kopie läuft wieder. | H |
| TC-GRP-11 | Aktive Gruppe erneut `Resume` aufrufen. | No-Op, kein zusätzlicher Journal-Eintrag. | N |
| TC-GRP-12 | Gruppe ohne offene `CopyTrade`s löschen. | Gruppe (inkl. Links) wird entfernt, Journal `GroupDeleted` **vor** dem Entfernen protokolliert. | H |
| TC-GRP-13 | Gruppe mit mindestens einem Trade im Status `Pending`/`Copied`/`Cancelled`/`AwaitingApproval` löschen. | Fehler `CopyGroupHasOpenTrades`, Gruppe bleibt bestehen (auch `Cancelled`-Trades blockieren!). | H |
| TC-GRP-14 | Nicht existierende/fremde Gruppe löschen (z. B. direkter API-Call mit falscher Id). | `ApiResult.Ok()` (stiller Erfolg, idempotent), keine Fehlermeldung. | N |
| TC-GRP-15 | Gruppenliste eines anderen Users abrufen. | Nur eigene Gruppen werden zurückgegeben (`UserId`-Filter). | M |
| TC-GRP-16 | Gruppenliste mit `page`/`pageSize` abrufen. | Server-seitige Pagination liefert korrekte Teilmenge + Gesamtanzahl. | N |

## 2. Copy-Links verwalten (`CopytradingGroupPage.razor`, `CopyLinkDialog`)

| ID | Schritte | Erwartetes Ergebnis | Prio |
|---|---|---|---|
| TC-LNK-01 | Neuen Link anlegen: Child-Account, Factor `1.0`, keine optionalen Regeln, speichern. | Link wird mit `Enabled = true` angelegt, Journal `LinkCreated` mit vollständigem Snapshot. | H |
| TC-LNK-02 | Link mit Factor `0` oder negativ anlegen. | Fehler `InvalidFactor` ("Factor must be greater than 0"), Link wird nicht angelegt. | H |
| TC-LNK-03 | Link mit `MinProfitRatePct = 0` (oder negativ) anlegen, andere Optionalfelder leer. | Fehler `InvalidRuleValue`, Link wird nicht angelegt. | M |
| TC-LNK-04 | Link mit allen vier Optionalfeldern (`MinProfitRatePct`, `MinProfitAmount`, `MaxSlPct`, `TrailingSlPct`) positiv befüllt anlegen. | Link wird angelegt, Werte werden gespeichert und in `RuleSummary()` auf der Gruppenseite angezeigt. | N |
| TC-LNK-05 | Factor eines bestehenden Links auf `2.0` ändern. | Änderung wird übernommen, Journal `LinkUpdated`; künftige Entry-Kopien verwenden den neuen Faktor. | H |
| TC-LNK-06 | Link deaktivieren (`Enabled = false`). | Künftige Master-Events werden für diesen Link nicht mehr kopiert (siehe TC-ENTRY, Link wird übersprungen). | H |
| TC-LNK-07 | Deaktivierten Link wieder aktivieren. | Entry-Kopie für diesen Link läuft ab dem nächsten Event wieder normal. | M |
| TC-LNK-08 | Versuch, den Child-Account eines bestehenden Links zu ändern (API-seitig, UI erlaubt es nicht). | Feld wird ignoriert/ist nicht im Request-DTO enthalten — Child-Account bleibt unverändert. | N |
| TC-LNK-09 | Link ohne offene Trades löschen. | Link wird entfernt, Journal `LinkDeleted` vor dem Entfernen. | H |
| TC-LNK-10 | Link mit offenem Trade (`Pending`/`Copied`) löschen. | Fehler `CopyLinkHasOpenTrades`, Link bleibt bestehen. | H |
| TC-LNK-11 | Nicht existierenden/fremden Link löschen. | Stiller Erfolg (idempotent), kein Fehler. | N |
| TC-LNK-12 | Zwei Links mit demselben Child-Account in derselben Gruppe versuchen anzulegen. | Zweiter Versuch wird bereits durch `CopyRoleValidator.ValidateChild` als "Child schon in dieser Gruppe" behandelt (idempotent/kein Duplikat) — kein doppelter Link. | N |

## 3. Rollen-Konflikte Master/Child (`CopyRoleValidator`)

| ID | Schritte | Erwartetes Ergebnis | Prio |
|---|---|---|---|
| TC-ROLE-01 | Account X ist bereits Child in Gruppe A; Account X als Master einer neuen Gruppe B anlegen. | Fehler `AccountAlreadyChild` (mit Gruppenname A), Gruppe B wird nicht angelegt. | H |
| TC-ROLE-02 | Account X ist bereits Master von Gruppe A; Account X erneut als Master beim (Um-)Speichern von Gruppe A wählen (unverändert). | Erfolgreich — Master der *eigenen* Gruppe zu bleiben ist erlaubt. | M |
| TC-ROLE-03 | Account X ist bereits Master von Gruppe A; Account X als Master einer neuen Gruppe B anlegen. | Fehler `AccountAlreadyMaster` (mit Gruppenname A). | H |
| TC-ROLE-04 | Master-Account einer Gruppe als Child-Link derselben Gruppe hinzufügen. | Fehler `MasterCannotBeChildOfOwnGroup`. | H |
| TC-ROLE-05 | Account X ist bereits Master irgendeiner Gruppe; Account X als Child-Link in einer anderen Gruppe hinzufügen. | Fehler `AccountAlreadyMaster`. | H |
| TC-ROLE-06 | Account X ist bereits Child in Gruppe A; Account X als Child-Link in Gruppe B hinzufügen. | Fehler `AccountAlreadyChild` (Gruppenname A). | H |
| TC-ROLE-07 | Account X ist bereits Child in Gruppe A; Account X erneut als Child-Link zu Gruppe A hinzufügen (z. B. nach Löschung und Neuanlage). | Erfolgreich — Child der *eigenen* Gruppe zu sein ist idempotent erlaubt. | N |
| TC-ROLE-08 | Master-Account einer Gruppe ändern auf einen Account, der bereits Child **derselben** Gruppe ist. | Fehler `MasterCannotBeChildOfOwnGroup` (Prüfung direkt in `UpdateGroupAsync`). | M |
| TC-ROLE-09 | API-Key löschen, der aktuell als Master oder Child in einer aktiven Copy-Gruppe verwendet wird. | Fehler `ApiKeyInUse` (mit Gruppenname), Löschung wird verhindert. | M |

## 4. Entry-Kopie — Long (`CopyTradeExecutor.HandleEntryFilledAsync`, Futures Market)

| ID | Schritte | Erwartetes Ergebnis | Prio |
|---|---|---|---|
| TC-ENTRY-01 | Master eröffnet Long-Position (Market-Buy, nicht reduce-only). | `MasterEntryFilled` klassifiziert, Child erhält Market-Buy in Höhe `MasterQty * Factor` (Rundung nach Symbolregeln), `CopyTrade.Status = Copied`, `CopyTrade.Side = Buy`. | H |
| TC-ENTRY-02 | Zwei Links (Factor `1.0` und `0.5`) am selben Master-Event. | Beide Links kopieren unabhängig mit korrekt gerundeter, jeweils faktor-skalierter Menge. | H |
| TC-ENTRY-03 | Ein Link hat zu kleinen Factor, sodass die resultierende Menge unter `MinTradeQuantity`/`MinNotionalValue` liegt; zweiter Link ist unauffällig. | Betroffener Link wird mit `Rejected`/`MinOrderSize` abgelehnt, der andere Link kopiert normal weiter. | H |
| TC-ENTRY-04 | Gleiches Master-Fill-Event wird (z. B. nach simuliertem Neustart) erneut zugestellt. | Erkannt via `(CopyLinkId, MasterOrderId)`, **keine** doppelte Order — Journal `Rejected`/`DuplicateEvent`. | H |
| TC-ENTRY-05 | Link ist `Enabled = false`. | Kein Entry für diesen Link, keine CopyTrade-Zeile. | M |
| TC-ENTRY-06 | Gruppe ist `Paused`. | Kein Event wird für irgendeinen Link der Gruppe verarbeitet. | H |
| TC-ENTRY-07 | Child-Symbol existiert nicht auf der Child-Börse für das Basis-Asset des Masters. | `Rejected`/`SymbolNotTradable`, keine Order. | M |
| TC-ENTRY-08 | Child-Symbol existiert, ist aber aktuell nicht handelbar (`Trading = false`). | `Rejected`/`SymbolNotTradable`. | N |
| TC-ENTRY-09 | Basis-Asset existiert beim Child nur gegen ein anderes Quote-Asset als beim Master. | `Rejected`/`QuoteMismatch`. | M |
| TC-ENTRY-10 | `link.RequiresManualSync = true` (z. B. nach Reconciliation geflaggt); Master eröffnet neue Position. | Entry wird **nicht** kopiert, Journal `Rejected`/`ManualSyncRequired`. | H |
| TC-ENTRY-11 | Fill-Bestätigung dauert länger als das Poll-Fenster (`Copytrading:FillPollAttempts`/`FillPollDelayMs`). | Trade bleibt `Copied`, aber mit Warning-Journal "Fill nicht bestätigt"; `ChildEntryPrice` ggf. `null`. | N |

## 5. Entry-Kopie — Short

| ID | Schritte | Erwartetes Ergebnis | Prio |
|---|---|---|---|
| TC-SHORT-01 | Master eröffnet Short-Position (Market-Sell, nicht reduce-only). | Klassifiziert mit `PositionSide = Short`; Child erhält **Sell**-Order (nicht Buy!), `CopyTrade.Side = Sell`. | H |
| TC-SHORT-02 | Master-Short-Position wird geschlossen (reduce-only Buy). | Klassifiziert als `ExitFilled`; Child schließt via reduce-only **Buy**. | H |
| TC-SHORT-03 | End-to-End: Short öffnen → Short schließen, komplette Journal-Kette prüfen. | `Copied` → `Closed`, Child war während der gesamten Laufzeit korrekt Short (nie fälschlich Long). | H |

## 6. Limit-Entry-Order-Spiegelung (offene Master-Limit-Order)

| ID | Schritte | Erwartetes Ergebnis | Prio |
|---|---|---|---|
| TC-LIMIT-01 | Master platziert offene Limit-Buy-Order (noch ungefüllt). | `EntryOrderPlaced` klassifiziert; Child erhält gespiegelte Limit-Order zum selben Preis/Menge, `CopyTrade.Status = Pending`, Journal `EntryOrderSynced`/`Action=Placed`. | H |
| TC-LIMIT-02 | Master ändert Preis/Menge der noch offenen Limit-Order. | `EntryOrderMoved` klassifiziert; Child-Order wird storniert und zum neuen Preis/Menge neu platziert (`EntryAmendCount` erhöht sich), Journal `EntryOrderSynced`/`Action=Moved`. | M |
| TC-LIMIT-03 | Master storniert die offene Limit-Order vor Füllung. | `EntryOrderCancelled` klassifiziert; Child-Order wird storniert, `CopyTrade.Status = Cancelled`, Journal `EntryOrderSynced`/`Action=Cancelled`. | M |
| TC-LIMIT-04 | Master-Limit-Order füllt, während die Child-Order noch offen ist und die reguläre Fill-Bestätigung das Poll-Fenster überschreitet. | Eskalation: offene Child-Limit-Order wird storniert und stattdessen sofort als Market-Order nachplatziert, um die Füllung zu garantieren. | M |
| TC-LIMIT-05 | Master storniert eine Order, die auf Child-Seite **nicht** (mehr) getrackt ist. | Wird stillschweigend ignoriert (kein Event, kein Fehler). | N |
| TC-LIMIT-06 | Cancel der Child-Order schlägt fehl, weil sie bereits gefüllt wurde (Race). | Erkannt via Nachprüfung — kein fälschliches Stornieren einer bereits gefüllten Position. | N |

## 7. Exit-Kopie — vollständig (`HandleExitFilledAsync`)

| ID | Schritte | Erwartetes Ergebnis | Prio |
|---|---|---|---|
| TC-EXIT-01 | Master schließt Long-Position vollständig (reduce-only Sell, volle Menge). | Child schließt via reduce-only Sell in voller `ChildQty`, `CopyTrade.Status = Closed`, Journal `Closed`. | H |
| TC-EXIT-02 | Reduce-only-Close-Order wird von der Börse abgelehnt, weil die Child-Position bereits (anderweitig) flach ist. | Nachprüfung der echten Child-Position: da flach, wird der Trade trotzdem `Closed` markiert (`Reason=AlreadyFlatOnChild`, Warning) statt endlos hängen zu bleiben. | H |
| TC-EXIT-03 | Zwei unabhängige Quellen (z. B. echtes Event + Reconciliation-Sweep) melden nahezu gleichzeitig denselben Exit. | Nur **eine** Close-Order wird tatsächlich platziert; der zweite Versuch erkennt den bereits geänderten Status und ist ein No-Op. | H |
| TC-EXIT-04 | Master schließt eine Position, deren Child-Gegenstück bereits über den Dashboard-Close-Button manuell geschlossen wurde. | Kein Fehler, Trade landet konsistent auf `Closed`. | M |
| TC-EXIT-05 | Vollständiger Close räumt zusätzlich gesetzte Child-TP/SL-Orders best-effort ab. | Nach dem Close sind keine verwaisten TP/SL-Trigger mehr auf dem Child aktiv. | M |

## 8. Exit-Kopie — teilweise (Partial Close)

| ID | Schritte | Erwartetes Ergebnis | Prio |
|---|---|---|---|
| TC-PARTIAL-01 | Master schließt 50 % einer Long-Position (reduce-only Sell mit halber Menge). | Child schließt proportional **nur** 50 % (nicht die gesamte Position); `MasterQty`/`ChildQty` werden reduziert, `Status` bleibt `Copied`, Journal `PartiallyClosed` statt `Closed`. | H |
| TC-PARTIAL-02 | Mehrere Teil-Closes nacheinander auf derselben Position. | Jeder Teil-Close bekommt eine eigene `ClientOrderId`-Revision (`ExitAttemptCount`), keine Kollision mit vorherigen IDs; Summe der Teilmengen ergibt am Ende die volle Schließung. | M |
| TC-PARTIAL-03 | Master schließt einen so kleinen Teil, dass die proportionale Child-Menge nach Rundung `0` ergibt. | Nur die Buchhaltung (`MasterQty`) wird reduziert, es wird **keine** Order mit Menge 0 platziert. | N |
| TC-PARTIAL-04 | Master schließt exakt den verbleibenden Rest nach mehreren Teil-Closes. | Letzter Teil-Close verwendet die real getrackte `ChildQty` (kein Rundungsrest übrig), Trade wird `Closed`. | M |
| TC-PARTIAL-05 | Mehrere offene `CopyTrade`-Zeilen für dasselbe Symbol/dieselbe Seite (Aggregations-Fenster); Master schließt teilweise. | Zuteilung erfolgt FIFO (älteste Zeile zuerst). | N |

## 9. TP/SL-Synchronisation (`HandleTpSlEventAsync`, `ReconcileTpSlAsync`)

| ID | Schritte | Erwartetes Ergebnis | Prio |
|---|---|---|---|
| TC-TPSL-01 | Master setzt TP+SL direkt bei/kurz nach Eröffnung der Position. | Child erhält TP/SL, umgerechnet als prozentualer Abstand vom jeweils eigenen (ggf. abweichenden) Einstiegspreis — nicht der rohe Master-Preis. Journal `TpSlSynced`. | H |
| TC-TPSL-02 | Master ändert TP (Moved) auf einer bereits laufenden Position. | Child-TP wird auf den neu umgerechneten Preis nachgezogen. | H |
| TC-TPSL-03 | Master ändert SL (Moved). | Analog TC-TPSL-02 für SL. | H |
| TC-TPSL-04 | Master storniert TP (Cancelled), SL bleibt bestehen. | Nur Child-TP wird entfernt, SL bleibt unverändert. | M |
| TC-TPSL-05 | Master hat TP/SL bereits gesetzt, **bevor** der Positions-Tracker die Position zum ersten Mal sieht (Race mit dem Order-Tracker, der die `CopyTrade`-Zeile erst später anlegt). | `HandleTpSlEventAsync` findet initial nichts und no-opt; der nächste `ReconcileTpSlAsync`-Sweep leitet den Soll-Wert **frisch aus der Live-Master-Position** ab (nicht aus `CopyTrade.TpPrice`) und setzt ihn nachträglich korrekt. | H |
| TC-TPSL-06 | Child-Einstiegspreis ist zum Zeitpunkt des TP/SL-Events noch nicht bestätigt. | TP/SL-Anwendung wird verschoben (kein falscher Wert), nächster Sweep holt es nach, sobald der Child-Fill bestätigt ist. | M |
| TC-TPSL-07 | Master ist für ein Symbol flach (keine Position mehr), Child hat aber noch eine eigene, unabhängig offene Position mit TP/SL. | Reconciliation fasst das Child-TP/SL **nicht** an (kein fälschliches Entfernen eines verwaisten Sicherheitsnetzes). | M |
| TC-TPSL-08 | Master-TP/SL driftet vom Child ab (z. B. manuell auf dem Child verändert oder ein vorheriger Set-Call schlug fehl). | Nächster Reconciliation-Sweep korrigiert das Child-TP/SL automatisch auf den aus der Live-Master-Position abgeleiteten Soll-Wert. | M |
| TC-TPSL-09 | TP/SL-Event für ein Spot-Symbol. | Wird ignoriert (TP/SL-Sync ist Futures-only; Spot hat einen eigenen Trigger-Order-Mechanismus). | N |
| TC-TPSL-10 | Bybit meldet TP/SL-Preis als `0` statt `null` bei der ersten, noch flachen Positions-Momentaufnahme. | Wird als "nicht gesetzt" normalisiert, **kein** fälschliches `TpSet`/`SlSet` mit Preis 0. | N |

## 10. Hedge-Mode (Master **und** Child im Hedge-Modus, gleichzeitig Long + Short)

| ID | Schritte | Erwartetes Ergebnis | Prio |
|---|---|---|---|
| TC-HEDGE-01 | Master eröffnet gleichzeitig Long **und** Short auf demselben Symbol (z. B. XRPUSDT). | Beide Seiten werden unabhängig als je eigene `CopyTrade`-Zeile (`Side=Buy` bzw. `Side=Sell`) erkannt und auf dem Child im jeweils korrekten Hedge-Slot (`PositionSide`) eröffnet — keine Seite geht verloren. | H |
| TC-HEDGE-02 | Nur die Short-Seite wird auf dem Master geschlossen, Long bleibt offen. | Nur die Short-`CopyTrade` wird geschlossen; die Long-Zeile bleibt unverändert `Copied` (kein Cross-Contamination zwischen den Seiten). | H |
| TC-HEDGE-03 | TP/SL wird nur auf der Long-Seite gesetzt, während gleichzeitig eine Short-Position offen ist. | Nur die Child-Long-Position erhält das TP/SL; die Short-Seite bleibt unberührt. | H |
| TC-HEDGE-04 | Positions-Dashboard aufrufen, während Long **und** Short gleichzeitig offen sind. | Zwei unabhängige Zeilen werden angezeigt (eine je Seite), nicht nur eine. | H |
| TC-HEDGE-05 | Neue Entry-Order platzieren, während der Child-Account im Hedge-Modus läuft. | Order wird mit explizitem `PositionSide` an die Börse gesendet (sonst Fehler "position idx not match position mode"). | H |
| TC-HEDGE-06 | Child-Account läuft im OneWay-Modus (Gegen-Test), Master im Hedge-Modus. | Order wird **ohne** `PositionSide` gesendet (OneWay-Regel bleibt für den Child weiter korrekt). | M |
| TC-HEDGE-07 | Manueller Close/Sync-Button auf dem Dashboard für die Short-Zeile eines Symbols, während gleichzeitig eine Long-Zeile desselben Symbols existiert. | Nur die Short-Seite wird geschlossen/synchronisiert (Parameter `side` steuert das eindeutig), Long bleibt unberührt. | H |
| TC-HEDGE-08 | Reconciliation-Bootstrap für einen Master, der eine bislang untrackte Short-Position **zusätzlich** zu einer bereits getrackten Long-Position hält. | Nur die fehlende Short-Seite wird als neue `CopyTrade`-Zeile bootstrapped; die bestehende Long-Zeile bleibt unverändert. | M |

## 11. Positions-Dashboard (`CopytradingPositionsPage.razor`, `GET/POST /copy/groups/{id}/positions...`)

| ID | Schritte | Erwartetes Ergebnis | Prio |
|---|---|---|---|
| TC-DASH-01 | Dashboard einer Gruppe mit offener, synchroner Position öffnen. | Zeile zeigt **grünen** Sync-Punkt in der ersten Spalte, Symbol/Seite/Hebel, Menge, Wert, TP/SL, PnL für Master und Child. | H |
| TC-DASH-02 | Dashboard bei einer Position, deren Child-Menge um mehr als 2 % (faktor-normalisiert) vom Soll abweicht. | Zeile zeigt **roten** Sync-Punkt mit Tooltip "Out of sync - manual Copy required". | H |
| TC-DASH-03 | Child-Konto in der Dropdown-Auswahl wechseln. | Tabelle lädt neu für den gewählten Child-Account; Ticker-Abos werden entsprechend um- bzw. abgemeldet. | M |
| TC-DASH-04 | Manuellen Refresh-Button klicken. | Tabelle wird per REST neu geladen (aktueller Live-Snapshot, kein Cache). | N |
| TC-DASH-05 | Ticker-Preis-Update für ein angezeigtes Symbol trifft ein. | Wert/PnL der betroffenen Zeile(n) aktualisieren sich sofort ohne vollständigen Reload; bei Hedge-Mode aktualisieren **beide** Zeilen (Long + Short) desselben Symbols gleichzeitig. | M |
| TC-DASH-06 | Close-Button bei einer Zeile klicken, bei der **nur** der Master eine Position hält (Child bereits flach). | Nur die Master-Seite wird per reduce-only Order geschlossen. | H |
| TC-DASH-07 | Close-Button bei einer Zeile, bei der **nur** der Child eine Position hält (Master bereits flach/verwaist). | Nur die Child-Seite wird geschlossen; nur der Close-Button ist aktiv, der Copy-Button ist deaktiviert (kann nicht "syncen", wenn der Master nichts hält). | H |
| TC-DASH-08 | Close-Button, wenn **beide** Seiten offen sind. | Beide Seiten werden unabhängig voneinander per je eigener reduce-only Order geschlossen. | H |
| TC-DASH-09 | Close-Button bei einer Zeile klicken, bei der beide Seiten bereits flach sind. | Button ist deaktiviert (kein Klick möglich). | N |
| TC-DASH-10 | Copy-Button bei einer bereits synchronen Zeile. | Button ist deaktiviert. | M |
| TC-DASH-11 | Copy-Button bei einer out-of-sync-Zeile klicken. | Delta-Order wird platziert, um die Child-Menge auf `Master * Factor` zu bringen; `RequiresManualSync` wird bei Erfolg gelöscht; Reconciliation wird angestoßen. | H |
| TC-DASH-12 | Copy-Button, wenn der Master gar keine Position hält. | Server lehnt mit `CannotSyncWithoutMasterPosition` ab (Sync darf nie ein "Öffnen von der Child-Seite aus" sein), Button ist zusätzlich clientseitig deaktiviert. | H |
| TC-DASH-13 | Copy-Button klicken, obwohl zwischenzeitlich (Race) bereits wieder synchron. | `AlreadyInSync`-Fehler, keine Order wird platziert. | N |
| TC-DASH-14 | Dashboard-Menüeintrag für eine pausierte/gelöschte Gruppe. | Nur **aktive** Gruppen erscheinen als Menüpunkt (`NavMenu.razor`). | N |
| TC-DASH-15 | `GET /copy/sync-status` beim Laden der App, während mindestens ein Link `RequiresManualSync = true` hat. | Warnender Snackbar erscheint pro betroffenem Link/Gruppe (`MainLayout.razor`). | M |

## 12. Reconciliation-Sicherheitsnetz (`PositionReconciliationService`)

| ID | Schritte | Erwartetes Ergebnis | Prio |
|---|---|---|---|
| TC-RECON-01 | Server neu starten, während eine reale Master-Position existiert, für die **keine** `CopyTrade`-Zeile existiert (z. B. Position entstand vor Tracking-Start). | Nach zwei Sweeps wird eine `CopyTrade`-Zeile (`Status=Copied`, reale Child-Ist-Menge, i. d. R. 0) angelegt ("Bootstrap") — **es wird dabei keine Order platziert**. | H |
| TC-RECON-02 | Direkt im Anschluss an TC-RECON-01: Dashboard öffnen. | Zeile ist jetzt sichtbar, roter Sync-Punkt, `RequiresManualSync = true`. | H |
| TC-RECON-03 | Zwischen zwei Sweeps trifft das **echte** `EntryFilled`-Event für dieselbe, gerade erst untrackte Position ein (Race). | Bootstrap erkennt beim zweiten Sweep, dass bereits eine Zeile existiert, und legt **keine** doppelte `CopyTrade`-Zeile an. | H |
| TC-RECON-04 | Child hält eine Position für ein Symbol, das der Master nicht mehr hält, und der **Child** ist ebenfalls bereits (anderweitig) flach. | Reine DB-Bereinigung: verwaiste `CopyTrade`-Zeile wird auf `Closed` gesetzt, **ohne** Order/Event. | M |
| TC-RECON-05 | Child hält eine Position für ein Symbol, das der Master nicht (mehr) hält, und die Child-Position ist **weiterhin real offen**. | Wird **nicht** automatisch geschlossen (bewusste Design-Entscheidung) — nur ein Warnlog; im Dashboard bleibt ausschließlich der Close-Button nutzbar, der Mensch muss bestätigen. | H |
| TC-RECON-06 | Child-Menge weicht mehr als 2 % (faktor-normalisiert) vom Master ab (z. B. Master direkt an der Börse manuell vergrößert/verkleinert, ohne über die App zu laufen). | `RequiresManualSync` wird gesetzt — **es wird zu keinem Zeitpunkt automatisch eine Korrekturorder platziert**, egal wie viele Sweeps vergehen. | H |
| TC-RECON-07 | Direkt im Anschluss an TC-RECON-06 mehrfach (≥ 5) weitersweepen lassen, ohne manuell einzugreifen. | Flag bleibt gesetzt, Child-Menge bleibt unverändert, **keine** Order wird jemals automatisch platziert (Regressionsschutz für Trade 84). | H |
| TC-RECON-08 | Nach TC-RECON-06: Nutzer klickt manuell "Copy". | Erst jetzt wird die Korrekturorder platziert, Flag wird gelöscht (siehe TC-DASH-11). | H |
| TC-RECON-09 | Child liegt fälschlich auf der **falschen Seite** (z. B. Long, obwohl Master Short hält) bei gleicher Betragsmenge. | Wird korrekt als **out of sync** erkannt (signed-quantity-Vergleich, nicht nur Betrag) — eine reine Betragsprüfung hätte das fälschlich als "synchron" gewertet. | H |
| TC-RECON-10 | Nach zuvor bestehender Divergenz: Child wird (manuell oder durch ein nachgeholtes Event) wieder synchron. | `RequiresManualSync` wird beim nächsten Sweep automatisch gelöscht. | M |
| TC-RECON-11 | Master hält eine offene Limit-Entry-Order, deren Child-Spiegel-Order aber laut lokaler DB längst geschlossen/storniert sein müsste (verpasstes Event). | Der Open-Orders-Sicherheitsnetz-Pass erkennt Preis-/Mengenabweichung bzw. Verschwinden der Order und synthetisiert das passende `EntryOrderMoved`/`EntryFilled`/`EntryOrderCancelled`-Event nach. | M |
| TC-RECON-12 | Reconciliation für eine `Spot`-Gruppe. | Wird komplett übersprungen (Reconciliation ist Futures-only, Spot hat kein abfragbares REST-Positions-Konzept). | N |
| TC-RECON-13 | Reconciliation für eine pausierte Gruppe. | Wird übersprungen — es passiert nichts, solange die Gruppe nicht `Active` ist. | N |
| TC-RECON-14 | Manueller Trigger (`IReconciliationTrigger.RequestReconciliation`, z. B. nach Master-Session-Reconnect oder nach einem manuellen Close/Sync). | Ein zusätzlicher Sweep wird sofort angestoßen, statt auf das reguläre Intervall zu warten; mehrere Trigger-Signale kurz hintereinander lösen nur **einen** zusätzlichen Sweep aus. | N |

## 13. Daily-Limit-Bremse (`CheckAndApplyDailyLimitBrakeAsync`)

**Geändert 2026-08-07** (Incident: "DailyLinkTradeLimit safety brake silently paused the whole group" —
siehe `IMPROVEMENTS.md`): die Bremse pausiert die Gruppe **nicht mehr**. TC-DAILY-02/03 unten spiegeln das
neue, korrigierte Verhalten — nicht mehr das alte, fehlerhafte.

| ID | Schritte | Erwartetes Ergebnis | Prio |
|---|---|---|---|
| TC-DAILY-01 | Innerhalb von 24 h werden für einen Link genau 50 `CopyTrade`-Zeilen erzeugt (egal ob erfolgreich oder abgelehnt), dann ein 51. Entry-Event. | Der 51. Trade wird abgelehnt (`Rejected`/`DailyLimit`), Journal `Rejected` + `DailyLimitExceeded` (per Telegram weitergeleitet, falls konfiguriert). | H |
| TC-DAILY-02 | Direkt im Anschluss an TC-DAILY-01. | Die Gruppe bleibt `Status = Active` — **wird nicht mehr pausiert.** Nur der eine auslösende Trade ist `Rejected`. | H |
| TC-DAILY-03 | Nach TC-DAILY-01: ein Master-**Exit** (Close) auf genau dem Link/Symbol, der gerade die Bremse ausgelöst hat. | Der Exit wird **normal gespiegelt** — `HandleExitFilledAsync` ist von der Bremse nie betroffen, unabhängig vom Gruppenstatus. Das ist der Kern-Regressionstest für den behobenen Incident (ein echter, profitabler Close ging vorher verloren). | H |
| TC-DAILY-04 | Nach TC-DAILY-01: ein weiteres Master-**Entry**-Event für einen **anderen**, unauffälligen Link derselben Gruppe. | Wird normal kopiert — die Bremse wirkt ausschließlich pro Link, nicht mehr gruppenweit. | H |
| TC-DAILY-05 | Nach TC-DAILY-01: ein 52., 53. Entry-Event für **denselben** betroffenen Link, ohne dass Zeit vergeht. | Wird ebenfalls jeweils `Rejected`/`DailyLimit` — die Bremse bleibt für diesen Link selbsttätig wirksam (rollierendes 24h-Fenster inkl. Rejected-Zeilen), ganz ohne den früheren `Paused`-Mechanismus. | M |
| TC-DAILY-06 | Limit über Konfiguration (`Copytrading:DailyLinkTradeLimit`) auf einen anderen Wert setzen (z. B. 5) und Szenario wiederholen. | Bremse greift beim konfigurierten Wert statt beim Default 50. | N |

## 14. Journal / Protokoll (`GET /copy/journal`)

| ID | Schritte | Erwartetes Ergebnis | Prio |
|---|---|---|---|
| TC-JOURNAL-01 | Vollständigen Lifecycle durchlaufen (Gruppe anlegen, Link anlegen, Entry, TP/SL, Exit) und Journal ohne Filter abrufen. | Alle erwarteten Event-Typen erscheinen chronologisch absteigend: `GroupCreated`, `LinkCreated`, `Copied`, `TpSlSynced`, `Closed`. | H |
| TC-JOURNAL-02 | Journal nach `groupId` filtern. | Nur Einträge der gewählten Gruppe werden zurückgegeben. | N |
| TC-JOURNAL-03 | Journal nach Zeitraum (`from`/`to`) filtern. | Nur Einträge im Zeitfenster erscheinen. | N |
| TC-JOURNAL-04 | Journal nach `eventType` (z. B. nur `Rejected`) filtern. | Nur Einträge dieses Typs erscheinen. | N |
| TC-JOURNAL-05 | Journal seitenweise abrufen (`page`, `pageSize`). | Korrekte Pagination, Standard-`pageSize` 20. | N |
| TC-JOURNAL-06 | Teil-Close durchführen und Journal prüfen. | `PartiallyClosed` erscheint statt `Closed`, solange die Position nicht vollständig geschlossen ist. | M |
| TC-JOURNAL-07 | Manuellen Close/Sync über das Dashboard auslösen. | Journal zeigt `ManualClose` bzw. `ManualSync` (mit `Trigger: "Manual"` im Payload, zur Unterscheidung von automatischen Reconciliation-Syncs). | M |
| TC-JOURNAL-08 | Order-Platzierung schlägt fehl (z. B. simulierter Balance-Fehler). | Journal-Eintrag `Error` mit Fehlercode/-nachricht der Börse ist **dauerhaft** einsehbar (nicht nur als kurzlebiger UI-Toast). | M |

## 15. Order-Sizing / Ablehnungsgründe (`VolumeCalculator`)

| ID | Schritte | Erwartetes Ergebnis | Prio |
|---|---|---|---|
| TC-VOL-01 | Master-Fill führt zu einer gerundeten Menge exakt auf `MinTradeQuantity`. | Wird akzeptiert (Grenze ist inklusiv). | N |
| TC-VOL-02 | Gerundete Menge liegt knapp **unter** `MinTradeQuantity`. | `Rejected`/`MinOrderSize`. | M |
| TC-VOL-03 | Menge über der Mindeststückzahl, aber `Menge * Referenzpreis` unter `MinNotionalValue`. | `Rejected`/`MinOrderSize` (gleicher Code wie TC-VOL-02, anderer Grund). | M |
| TC-VOL-04 | Symbolregeln werden innerhalb der Cache-TTL (Standard 10 min) zweimal angefragt. | Zweiter Aufruf nutzt den Cache, kein erneuter Live-Fetch. | N |
| TC-VOL-05 | Symbolregeln für zwei unterschiedliche Exchange/Trading-Mode-Kombinationen anfragen. | Werden unabhängig voneinander gecacht (unterschiedliche Cache-Keys). | N |
| TC-VOL-06 | Teil-Close-Rundung (`RoundToSymbolStepAsync`) für ein Symbol ohne bekannte Symbolregeln. | Fällt auf die ungerundete Rohmenge zurück, statt den Close abzulehnen (Reduzieren einer bestehenden Position darf nie an fehlenden Mindestgrößen scheitern). | N |

## 16. Fehler- und Race-Condition-Szenarien (übergreifend)

| ID | Schritte | Erwartetes Ergebnis | Prio |
|---|---|---|---|
| TC-ERR-01 | Server-Neustart simulieren, während Master eine offene, bereits vollständig synchron laufende Position hält. | Nach Neustart bleibt die Position korrekt getrackt und synchron (grüner Punkt) — kein unnötiges Re-Flaggen. | H |
| TC-ERR-02 | Server-Neustart, anschließend **neues, unabhängiges** Master-Event auf einem anderen Symbol. | Das neue Event darf **keine** automatische Korrektur einer zuvor als out-of-sync geflaggten, aber unbeteiligten Position auslösen (Regressionstest für Trade 84 — ein Sweep, der durch ein fremdes Event getriggert wird, korrigiert weiterhin nichts automatisch). | H |
| TC-ERR-03 | Master platziert und füllt zwei Orders innerhalb von < 1 Sekunde. | Beide Fills werden erkannt und kopiert (kein "nur der erste Fill wird verarbeitet"-Verlust). | H |
| TC-ERR-04 | Websocket-Verbindung zum Master-Tracking bricht kurz ab und verbindet sich neu. | Ein zusätzlicher Reconciliation-Sweep wird beim Reconnect angestoßen; während der Downtime verpasste Änderungen werden beim nächsten regulären/getriggerten Sweep nachgeholt. | M |
| TC-ERR-05 | Zwei API-Keys derselben Börse sind für denselben App-User konfiguriert (Master + Child); beide werden kurz hintereinander für REST-Calls verwendet. | Master- und Child-Client bleiben getrennte Instanzen (kein Cache-Kollisions-Mixup) — Aktionen wirken garantiert auf das jeweils richtige Konto. | H |
| TC-ERR-06 | Reduce-only-Close-Order würde durch Rundungsdrift minimal mehr verkaufen, als die Child-Position tatsächlich hält. | Wird von der Börse dank `reduceOnly` sicher geklemmt/abgelehnt statt die Position auf die Gegenseite zu drehen. | H |
| TC-ERR-07 | `SharedPosition.SharedSymbol` liefert `null` (Börsen-Adapter-Eigenheit) bei einem synthetisierten Exit-/Bootstrap-Event. | `BaseAsset`/`QuoteAsset` werden zuverlässig aus der `CopyTrade`-Zeile bzw. durch Aufsplitten des kombinierten Symbol-Strings ermittelt statt leer zu bleiben. | N |

## 17. Copy-Regeln-Engine (`RuleEvaluator`, `CopyRuleCalculator`) + Force-Copy — **neu, 2026-08-07, noch nicht manuell getestet**

Voraussetzung zusätzlich zum Standard: Link mit mindestens einer der drei Regeln (`MinProfitRatePct`,
`MinProfitAmount`, `MaxSlPct`) konfiguriert (`CopyLinkDialog`). Master braucht ein sichtbares TP bzw. SL
(`GetPositionsAsync`), damit die Regel überhaupt etwas zu prüfen hat. **Diese Sektion war zum Zeitpunkt der
Implementierung nur über die automatisierte Testsuite abgedeckt (459 Tests), noch nicht interaktiv im
Browser** - hat also Priorität für den nächsten manuellen Testdurchgang.

| ID | Schritte | Erwartetes Ergebnis | Prio |
|---|---|---|---|
| TC-RULE-01 | Link mit `MinProfitRatePct = 10`; Master eröffnet eine Position, deren eigenes TP nur ~3 % Gewinn verspricht. | Trade wird **nicht** kopiert, `CopyTrade.Status = Rejected`, `RejectReasonCode = MinProfitRateNotMet`, Journal-Eintrag sichtbar (Info-Level). | H |
| TC-RULE-02 | Link mit `MinProfitRatePct = 10`; Master-TP verspricht ≥ 10 % Gewinn. | Trade wird normal kopiert wie ohne Regel. | H |
| TC-RULE-03 | Link mit `MinProfitRatePct` gesetzt; Master hat **kein** TP gesetzt. | Wird ebenfalls abgelehnt (`MinProfitRateNotMet`) — eine nicht auswertbare Regel gilt als nicht erfüllt. | M |
| TC-RULE-04 | Link mit `MinProfitAmount = 50` (Quote-Währung); Master-TP × Child-Menge ergibt rechnerisch weniger als 50. | Trade wird abgelehnt, `RejectReasonCode = MinProfitAmountNotMet`. | H |
| TC-RULE-05 | Link mit `MaxSlPct = 5`; Master-SL impliziert > 5 % Risiko vom Entry. | Trade wird abgelehnt, `RejectReasonCode = MaxSlExceeded`. | H |
| TC-RULE-06 | Link mit `MaxSlPct` gesetzt; Master hat **kein** SL gesetzt. | Wird ebenfalls abgelehnt (`MaxSlExceeded`) — analog TC-RULE-03. | M |
| TC-RULE-07 | Link **ohne** irgendeine der drei Regeln (Standardfall). | Verhalten unverändert wie vor dieser Änderung — jeder Trade wird unbedingt kopiert (Regressionstest). | H |
| TC-RULE-08 | Wie TC-RULE-01/05, aber Symbol-Kurzform prüfen: Short-Position statt Long. | Formeln sind richtungsbewusst (Short: TP unterhalb, SL oberhalb Entry) — Ablehnung/Erfolg muss weiterhin korrekt sein, nicht spiegelverkehrt. | H |
| TC-RULE-09 | Nach TC-RULE-01 (abgelehnter Trade): Positions-Dashboard öffnen. | Zeile zeigt einen zusätzlichen Button **"Trotzdem kopieren"** (nur bei regelbedingter Ablehnung sichtbar, nicht z. B. bei `DailyLimit`). | H |
| TC-RULE-10 | "Trotzdem kopieren" klicken. | Spinner während der Anfrage, danach wird die Order tatsächlich platziert (Regel bewusst übersprungen), `CopyTrade.Status = Copied`, Button verschwindet (Reload). | H |
| TC-RULE-11 | "Trotzdem kopieren" für einen Trade versuchen, der **nicht** regelbedingt abgelehnt wurde (z. B. `DailyLimit`, direkt per API-Call mit dessen `CopyTradeId`). | Wird abgelehnt (`CopyTradeNotForceCopyable`), keine Order wird platziert. | M |
| TC-RULE-12 | Force-Copy-Aufruf mit einer `copyTradeId`, die zu einem **fremden** Link/User gehört (direkter API-Call). | Wird abgelehnt (`CopyTradeNotFound`) — Ownership-Check verhindert Zugriff auf fremde Trades. | M |
| TC-RULE-13 | Link mit `MaxSlPct = 10`; Position bereits offen und synchron; Master verschiebt sein SL nachträglich auf > 10 % Risiko. | Child-SL wird **nicht** auf den neuen Master-Wert nachgezogen, sondern bleibt bei genau 10 % Risiko stehen ("gedeckelt") — sichtbar am `SlPrice` in der DB bzw. im Detail-Journal (`TpSlSynced` mit `Capped: true` im Payload). | H |
| TC-RULE-14 | Wie TC-RULE-13, aber Master verschiebt SL nur auf z. B. 6 % Risiko (innerhalb des Caps). | Child-SL folgt normal, unverändert wie vor dieser Änderung (kein Capping, wenn nicht nötig). | M |
| TC-RULE-15 | Alle drei Regeln gleichzeitig auf einem Link konfigurieren, Master-Event so wählen, dass mehrere Regeln gleichzeitig verletzt wären. | Ablehnung erfolgt mit dem Grund der **zuerst geprüften** Regel (Reihenfolge: `MinProfitRatePct` → `MinProfitAmount` → `MaxSlPct`), nicht mehrfach/widersprüchlich. | N |

## 18. Bekannte Einschränkungen (bewusst **nicht** Teil dieser Testfälle)

Diese Punkte sind im UI sichtbar/konfigurierbar, aber aktuell **funktional nicht wirksam** — hier auf
"funktioniert wie beschrieben" zu testen, würde fehlschlagen und ist kein Produktfehler, sondern ein
offen dokumentierter Umsetzungsstand:

- **`TrailingSlPct` / `CopyTradeSlMode.EngineManaged`** (Link-Regel + Enum-Wert): werden gespeichert und
  angezeigt, aber **nirgends ausgewertet** — kein Trailing-SL wird nachgezogen, es gibt weiterhin nur den
  `Native`-Modus (1:1-Spiegelung des Master-SL, ggf. durch `MaxSlPct` gedeckelt). Bewusst zurückgestellt
  (eigene, deutlich komplexere Phase - siehe "Copy-rules evaluation engine (US-5)" in `IMPROVEMENTS.md`).
  **`MinProfitRatePct`/`MinProfitAmount`/`MaxSlPct`** sind seit 2026-08-07 dagegen wirksam — siehe Abschnitt
  18 unten.
- **Journal-Event-Typen `TrailingMoved`, `ApprovalSent`, `ApprovalAnswer`, `MasterFill`, `MasterEntryFilled`,
  `MasterExitFilled`, `MasterTpSet/Moved/Cancelled`, `MasterSlSet/Moved/Cancelled`,
  `MasterEntryOrderPlaced/Moved/Cancelled`**: im Enum vorhanden, aber aktuell von keinem Code-Pfad erreichbar.
  `ForceCopy` und `SlCapped` existieren ebenfalls im Enum, werden aber (Stand jetzt) **nicht** verwendet - ein
  Force-Copy wird über den ganz normalen `Copied`-Eintrag protokolliert (kein eigenes "das war ein manueller
  Override"-Signal im Journal), eine `MaxSlPct`-Deckelung über ein `Capped: true`-Feld im normalen
  `TpSlSynced`-Payload statt eines eigenen Event-Typs. Rein kosmetisch/beobachtbarkeits-relevant, kein
  funktionaler Fehler - beim Testen von Abschnitt 18 also nicht nach diesen Event-Typen suchen.
- **Automatische, aber sicher begrenzte Re-Synchronisation** (z. B. nur innerhalb einer Preisabweichung von
  x % oder bei gewahrtem Gewinnverhältnis y:1): als offene Verbesserungsidee in `IMPROVEMENTS.md`
  festgehalten, noch nicht implementiert. Heute gilt ausschließlich TC-RECON-06/07 (nur Flag, nie Auto-Order).
- **Spot-Positionen, die vor Tracking-Beginn bereits bestanden**: kein REST-Bootstrap für den Einstiegspreis,
  TP/SL-Trigger-Orders für so eine Position können nicht klassifiziert werden, bis der Master neu einsteigt.
