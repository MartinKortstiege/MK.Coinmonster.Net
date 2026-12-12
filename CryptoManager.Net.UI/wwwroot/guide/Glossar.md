# Glossar

Begriffe, die in den Benutzerhandbüchern verwendet werden – alphabetisch sortiert. Ein Begriff, der nur in
einem der drei Bereiche vorkommt, ist entsprechend markiert.

---

**Alterstoleranz** *(Copytrading)* — Je länger ein Link ununterbrochen „out of sync" bleibt, desto mehr wird im
automatischen Wiederherstellungs-Modus ein leicht schlechterer Preis toleriert (linear ansteigend bis zu einer
Obergrenze, Standard 2 % nach 24 Stunden). Verhindert, dass eine Position endlos auf einen Preis wartet, der
vielleicht nie wiederkommt.

**Breakeven** — Geschätzter Preis, ab dem eine Position unter Berücksichtigung der Round-Trip-Gebühr im Plus
ist. Eine grobe Näherung (Einstiegspreis ± ca. 0,11 %), keine exakte, auf tatsächlichen Kontogebühren
basierende Berechnung.

**Child-Account** *(Copytrading, Signal-Trading)* — Der Börsenaccount, auf den kopiert bzw. auf dem Signale
ausgeführt werden. Ein Account kann nicht gleichzeitig Master und Child sein.

**Cost** *(Futures)* — Die für eine Position eingesetzte Margin (Positionsgröße × Einstiegspreis ÷ Hebel) –
nicht der volle Positionswert.

**Duplikat-Erkennung** — Verhindert, dass dasselbe Ereignis (derselbe Master-Trade bei Copytrading, dieselbe
Signal-Referenz bei Signal-Trading) zweimal ausgeführt wird, z. B. nach einem Neustart oder einer erneut
zugestellten Nachricht.

**Equity Guard** *(Copytrading)* / **Signal-Guard** *(Signal-Trading)* — Optionaler, pro Link aktivierbarer
Verlustschutz: überwacht den gesamten unrealisierten Verlust über alle offenen Positionen des Child-Accounts.
Bei Auslösung werden alle Positionen sofort geschlossen und der Link gestoppt (kein automatisches
Fortsetzen).

**Factor** *(Copytrading)* — Der Hebel, mit dem die Positionsgröße beim Kopieren skaliert wird: Ziel-Menge
auf dem Child = Menge auf dem Master × Factor. Bezieht sich immer auf die Stückzahl (Coins), nicht auf
Kapitaleinsatz oder Margin.

**Force Copy** *(Copytrading)* — Übersteuert eine Ablehnung, die ausschließlich wegen einer der drei
Copy-Regeln (Mindest-Gewinnrate, Mindest-Gewinnbetrag, maximales SL-Risiko) erfolgte, für genau diesen einen
Trade. Andere Ablehnungsgründe (Tageslimit, blockiertes Symbol, „out of sync") lassen sich damit nicht
umgehen. Bei Signal-Trading gibt es kein entsprechendes Feature.

**Freigabe-Modus (Approval)** *(Signal-Trading)* — Pro Link aktivierbare Einstellung: Öffnungen werden
angehalten und müssen manuell bestätigt werden, bevor sie ausgeführt werden. Schaltet zusätzlich die
Möglichkeit frei, mehrdeutige Signal-Korrelationen manuell aufzulösen.

**Gruppe** — Copytrading: verbindet genau einen Master-Account mit einem festen Handelsmodus (Spot/Futures).
Signal-Trading: verbindet genau eine Signalquelle mit einem oder mehreren Child-Accounts. In beiden Fällen
hängen an einer Gruppe ein oder mehrere **Links**.

**Hedge-Modus** — Long- und Short-Positionen desselben Symbols können gleichzeitig offen sein (Gegensatz:
**One-Way-Modus**). Bei Copytrading und Signal-Trading eine echte Börsen-Einstellung, die bei Bedarf
automatisch umgeschaltet wird; bei Signal-Trading zusätzlich eine reine Korrelations-Einstellung auf
Gruppenebene, die bestimmt, wie mehrdeutige Close-Signale zugeordnet werden (siehe **Korrelation**).

**Journal** — Chronologische Liste aller Ereignisse (Kopierversuche, Ablehnungen, Schließungen, Fehler) zu
einer Position, einer Gruppe oder einem Link, jeweils mit Zeitstempel und Begründung.

**Korrelation** *(Signal-Trading)* — Der Vorgang, ein eingehendes Close-, PartialClose- oder
ModifyTpSl-Signal der richtigen offenen Position zuzuordnen: zuerst über einen expliziten Bezug (Telegram-
Reply oder `{ref}`), sonst über Symbol (und in einer Hedge-Gruppe zusätzlich die Seite). Mehrere passende
Positionen ohne expliziten Bezug gelten als **mehrdeutig** und werden nie automatisch geraten.

**Link** — Copytrading: verbindet eine Gruppe mit genau einem Child-Account, mit eigenen Einstellungen
(Factor, Copy-Regeln, Equity Guard, …). Signal-Trading: dasselbe Prinzip, ohne Factor (siehe
**Positionsgröße**).

**Liquidationspreis** *(Futures)* — Der von der Börse berechnete Preis, bei dessen Erreichen die Position
zwangsweise geschlossen wird, da die Margin nicht mehr ausreicht.

**Manuelle / Automatische Wiederherstellung (Recovery-Modus)** *(Copytrading)* — Pro Link einstellbar, wie mit
einer „out of sync"-Position umgegangen wird: **Manuell** wartet auf einen Klick auf „Sync", **Automatisch**
zieht selbstständig nach, sobald der Preis nicht schlechter ist als der Einstieg (siehe
**Alterstoleranz**).

**Margin-Modus (Cross/Isolated)** *(Futures, Copytrading)* — Wird von der Anwendung nur angezeigt, nie
gesetzt oder vom Master übernommen – bei Bedarf manuell auf der Börse selbst einstellen.

**Master-Account** *(Copytrading)* — Der Börsenaccount, dessen Trades live beobachtet und auf die
Child-Accounts kopiert werden. Signal-Trading hat kein Äquivalent – dort liefert stattdessen eine
**Signalquelle** einzelne Handelsanweisungen.

**One-Way-Modus** — Siehe **Hedge-Modus**.

**Out of sync** *(Copytrading)* — Zustand eines Links, bei dem die tatsächliche Child-Menge um mehr als 2 %
vom Soll-Wert (Master-Menge × Factor) abweicht. Blockiert neue/vergrößernde Trades für diesen Link, bis
wieder synchron ist; Schließungen und TP/SL-Pflege laufen unabhängig davon weiter.

**Panic-Button (Not-Aus)** *(Signal-Trading)* — Schließt sofort alle offenen Positionen einer Gruppe,
pausiert die Gruppe und deaktiviert jeden ihrer Links. Muss danach manuell wieder aktiviert werden – kein
automatisches Fortsetzen.

**PnL (Profit and Loss)** — **Unrealisiert**: laufender, noch nicht realisierter Gewinn/Verlust einer offenen
Position. **Realisiert**: bereits tatsächlich erzielter Gewinn/Verlust, entweder auf einer bereits
geschlossenen Position oder auf dem bereits geschlossenen Teil einer noch offenen Position.

**Retracement** *(Futures, Trailing Take-Profit)* — Der prozentuale Abstand, um den sich der Preis vom
bisher besten erreichten Stand entfernen darf, bevor der Trailing Take-Profit auslöst.

**Signal** *(Signal-Trading)* — Eine einzelne Handelsanweisung (Open, Close, PartialClose oder ModifyTpSl),
entweder aus einer geparsten Telegram-Nachricht oder von Hand eingegeben.

**Signalquelle** *(Signal-Trading)* — Die Herkunft von Signalen: entweder ein Telegram-Chat (Nachrichten
werden per Vorlage geparst) oder eine „Manual"-Quelle (Signale werden per Dialog von Hand eingegeben). Das
Äquivalent zum Master-Account bei Copytrading, allerdings ohne eigene beobachtbare Positionsgröße.

**Soft-Stop / Pause (Hardstop)** *(Copytrading)* — Zwei Stufen, um das Kopieren für ein einzelnes Symbol
(und Seite) gezielt einzuschränken. **Soft-Stop**: neue/vergrößernde Trades werden blockiert, eine
Schließung durch den Master wird aber weiterhin kopiert. **Pause**: das Symbol wird komplett eingefroren,
auch Schließungen werden nicht mehr übernommen.

**Symbol-Mapping** *(Copytrading)* — Verknüpft einen auf der Master-Börse verwendeten Coin-Namen mit dem
abweichenden Namen desselben Coins auf einer Child-Börse (z. B. „1000BONK" ↔ „BONKUSDT"), damit Sync, Close
und TP/SL trotz unterschiedlicher Bezeichnung funktionieren. Gilt pro Nutzer und Child-Börse, für alle
Gruppen und Accounts dort.

**Take-Profit / Stop-Loss (TP/SL)** — Preisschwellen, bei deren Erreichen eine Position automatisch
geschlossen wird (im Gewinn bzw. im Verlust). Direkt an die Position angehängt, kein separates Order-Ticket.

**Trailing Stop-Loss** *(Copytrading)* — Zieht das Stop-Loss laufend nach, sobald sich der Kurs zugunsten der
Position bewegt, um einen Teil des bereits erreichten Gewinns abzusichern. Kann ein bestehendes SL nur enger
ziehen, nie lockern. Bei Futures und Signal-Trading nicht vorhanden.

**Trailing Take-Profit** *(Futures)* — Sichert einen Teil eines laufenden Gewinns, sobald der Preis den
Aktivierungspreis erreicht hat, und zieht danach mit dem eingestellten Abstand (**Retracement**) nach. Bei
Bybit ein natives Börsenfeature, bei anderen Börsen per App-Hintergrunddienst emuliert.

**Verwaiste Position** *(Copytrading)* — Eine Position, die auf dem Child noch offen ist, obwohl der Master
sie bereits geschlossen hat. Wird automatisch geschlossen, sobald sie im Gewinn steht; im Verlust bleibt sie
offen und wird weiter beobachtet.

**Unabhängig geschlossene Position** *(Copytrading)* — Das Gegenstück zur verwaisten Position: Die
Child-Position wurde direkt an der Börse geschlossen (z. B. per dort gesetztem TP/SL), während der Master aus
Sicht der App noch offen ist. Wird als gelber Kreis mit X markiert; es wird nichts automatisch nachgeholt, da
die Child-Position bereits geschlossen ist.
