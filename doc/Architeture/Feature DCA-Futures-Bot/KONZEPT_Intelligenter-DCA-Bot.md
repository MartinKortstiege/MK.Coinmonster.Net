# Konzept: Intelligenter DCA-Bot (Stufe 3, Teil 3)

> Stand: 2026-12-12 · Status: **Entwurf zur Prüfung**, nichts davon ist umgesetzt.
> Nach der Freigabe wandert das Konzept in ARCHITEKTUR §9.9, die Stories in FEATURE_DCA-Futures-Bot_Userstories.md
> (ab DCA-25) und die Prompts in eine eigene Datei `CLAUDE_CODE_PROMPTS_Intelligenter-DCA-Bot.md` (Z0–Z5).

## 1. Kurzfassung

Die Bausteine Y1–Y9 haben den Bot nicht intelligenter gemacht, sondern **seltener aktiv**. Die meisten Verbesserungen
entstehen, weil der Bot in einem fallenden Jahr kaum noch startet (9–75 statt 459 Zyklen). Ab Y6 haben wir zudem eine
Einzel-Trade-Strategie (Levels, RR 2, Einstand) in den DCA-Bot eingebaut und dafür einen SL von 3 % eingeführt, der den
DCA-Gedanken aufhebt.

**Neues Ziel:** Der Bot bleibt aktiv und passt an, **wie** er handelt (Abstände, TP, Größe, Umgang mit einer
ausgeschöpften Leiter), statt zu entscheiden, **ob** er handelt. Jeder neue Baustein muss gegen eine ehrliche Referenz,
über mehrere Paare und Marktphasen und gegen einen Zufallsfilter bestehen.

## 2. Diagnose: Was die Abnahmen Y2–Y9 zeigen

| Befund | Beleg (ARCHITEKTUR §7.4) |
|---|---|
| Die Referenz „Statisch“ ist seit Y6 kein DCA mehr. Mit 1,2 % TP und 3 % SL vom Durchschnitt ist sie ein Scalper mit schlechtem Verhältnis. | BTC Long 1 Jahr: 364 TP, 95 SL, −51,9 % |
| Ohne SL bleibt die Leiter hängen: Die mittelfristige Leiter deckt nur 6 % ab, danach sitzt der Bot monatelang im Minus. | „Statisch ohne SL“: 2 Zyklen im Jahr, −49,2 % |
| Die Verbesserungen kommen aus Startsperren. | Y7: „Kein SL-Level“ 254 Tage → +18,7 %; Y9: „Kein Retest“ 358 Tage → 9 Zyklen, +6 % |
| Im fallenden Jahr verbessert jede Long-Sperre das Ergebnis, auch ohne Intelligenz. | BTC −28 %, ETH −40 %, SOL −47 %, XRP −53 % im Testjahr |
| Wo der Markt steigt oder Short handelt, nehmen die Sperren Gewinne weg. | SUI Y3: +355 % → +121 %; BTC Short Y9: +12 % → −7,5 % |
| Der Optimierer überpasst: hohe Werte in der Suche, die im Prüfviertel nicht halten. Keine Einstellung trägt über Paare. | Y8-Studie: +38 % bis +186 % in der Suche; Mindestabdeckung 1–4 %, Einstand RR 0,8–1,5 je Paar |
| Die Untergrenze für Aktivität ist zu niedrig. | Optimierer: mindestens 4 Zyklen im Jahr (Y8-Studie), Vorgabe 10 |
| Viele statische Konfigurationen werden liquidiert. Das ist ein Problem der Größe und Tiefe, nicht des Einstiegs. | Y8-Studie: SOL, XRP, NEAR, LINK Long statisch liquidiert |

**Folgerung:** Die größten Verluste kommen aus zwei Stellen: dem Moment, in dem die Leiter ausgeschöpft ist (SL
realisiert den Verlust oder der Bot hängt fest), und Leitern, deren Abstände nicht zur Schwankungsbreite des Paars
passen. Beides lösen Startfilter nicht.

## 3. Leitsätze

1. **Aktiv bleiben.** Ein Baustein darf die Zahl der Zyklen um höchstens 25 % senken. Sperren sind die Ausnahme, nicht
   das Werkzeug.
2. **Das Wie anpassen, nicht das Ob.** Abstände, TP, Größe und Tiefe folgen dem Markt.
3. **Einheitenlose Parameter.** Werte relativ zur Schwankungsbreite (Vielfache der ATR) statt fester Prozent, damit
   dieselbe Einstellung über Paare trägt.
4. **Ehrliche Referenz.** Verglichen wird mit einem echten DCA ohne engen SL, der einen Rückgang von 30 % ohne
   Liquidation übersteht (§4.1).
5. **Besser als Zufall.** Wenn ein Baustein Starts oder Nachkäufe sperrt, muss er einen Zufallsfilter mit gleicher
   Sperrquote schlagen.
6. **Parität bleibt.** Alles entscheidet die Engine beim Kerzenschluss aus bekannten Daten (E1). Backtest und Live
   rechnen gleich.

## 4. Messlatte (Z0)

Bevor ein neuer Baustein gebaut wird, legen wir fest, wie „besser“ gemessen wird, und rechnen die Referenz einmal durch.

### 4.1 Referenz-DCA

- Leiter „Mittelfristig“, aber mit **Abdeckung so gewählt, dass der Bot einen Rückgang von 30 % (Short: Anstieg) bis
  zur Liquidation übersteht**. Prüfung mit V04 und dem Liquidationsschätzer, Hebel entsprechend kleiner.
- **Kein SL.** Nach dem TP startet der nächste Zyklus nach der Wartezeit wie bisher.
- 1000 USDT, Cross, Funding historisch, Liquidation am Mark-Preis (wie Y6–Y9).
- Zusätzlich zum Vergleich: dieselbe Leiter mit weitem SL (z. B. 10 % hinter der letzten Order), damit sichtbar wird,
  was ein SL kostet oder bringt.

### 4.2 Testfeld

| Was | Vorschlag |
|---|---|
| Paare | BTC, ETH, SOL, XRP, LINK, NEAR, HYPE (HYPE kürzer, ab Archivbeginn) |
| Zeitraum | 3 Jahre (11.2023–11.2026), Binance-Archiv (D1). Enthält Anstieg 2023–24, Seitwärts- und Abwärtsphasen 2025–26 |
| Richtungen | Long und Short getrennt |
| Phasen | Auswertung zusätzlich je Marktphase (Aufwärts, Abwärts, Seitwärts) über `MarketSegment` (Trend, Volatilität) |
| Walk-Forward | Wie O4: Suche auf drei Vierteln, Prüfung auf dem letzten Viertel, plus versetzte Starts |

### 4.3 Kennzahlen

Netto in %, maximaler Drawdown, Zyklen pro Jahr, Ertrag je Zyklus, **Ertrag je Tag im Markt**, **Zeit mit
ausgeschöpfter Leiter** (neu), Liquidationen, kleinster Liquidationsabstand. Netto, Drawdown, Zyklen, Zeit im Markt und
Liquidationsabstand stehen schon in `BacktestMetrics`; Zyklen pro Jahr, Ertrag je Zyklus und je Tag im Markt werden
daraus abgeleitet (Studien-Auswertung, kein neues Feld). Neu in `BacktestMetrics` kommt nur die Zeit mit ausgeschöpfter
Leiter.

### 4.4 Abnahmeregel für jeden Baustein

Ein Baustein gilt als Verbesserung, wenn er gegen die Referenz im **Prüfabschnitt** alle Punkte erfüllt:

1. **Aktivität:** mindestens 75 % der Zyklen der Referenz.
2. **Ergebnis:** besseres Verhältnis Netto zu Drawdown in mindestens 2 von 3 Zellen (Paar × Richtung × Phase), ohne
   zusätzliche Liquidation.
3. **Eine Einstellung:** Dieselben Parameter für alle Paare. Unterschiedliche Werte je Paar zählen nicht als Erfolg.
4. **Zufallstest** (nur bei sperrenden Bausteinen): besser als der Median von 20 Zufallsfiltern mit gleicher
   Sperrquote.

### 4.5 Zufallsfilter

Ein Gate nur für Tests und Studien: Es sperrt Starts (oder Nachkäufe) zufällig mit einer Quote, die der des geprüften
Bausteins entspricht, deterministisch über den Seed (`DeterministicRandom`). Er erscheint nicht im Panel.

### 4.6 Optimierer

- Neue harte Grenze: **Mindestaktivität relativ zur Referenz** (75 %) statt einer festen Zyklenzahl.
- Neues Ziel „Über Paare“: Ein Kandidat wird auf allen Paaren des Testfelds gerechnet, bewertet wird der Median. Das
  ersetzt nicht das bisherige Ziel, sondern kommt dazu.

**Abbruchkriterium:** Hat die Referenz selbst über das Testfeld in beiden Richtungen ein negatives Ergebnis, halten wir
nach Z0 an und besprechen, ob DCA in dieser Form überhaupt trägt, bevor Bausteine gebaut werden.

## 5. Bausteine

Alle Bausteine hängen wie Y1–Y9 unter `dynamics` und sind einzeln schaltbar. Sie werden beim Zyklusstart (Anker)
berechnet und bleiben für den Zyklus fest, wenn nicht anders gesagt. Das hält Backtest und Live einfach und gleich.

### Z1 — Leiter und TP nach Volatilität

**Idee:** Abstand der Nachkäufe, Abdeckung und TP werden als Vielfache der ATR berechnet. In ruhigen Phasen wird die
Leiter eng und der TP klein (mehr Zyklen), in wilden Phasen weit (weniger festgefahrene Leitern).

- Neuer Indikator **ATR** im `IndicatorCatalog` (Periode, Zeitrahmen), als Prozent vom Kurs.
- Parameter: `stepAtr` (erster Abstand), `coverageAtr` (Abdeckung), `tpAtr` (TP), jeweils mit Unter- und Obergrenze in
  Prozent. Die Multiplikatoren für Abstand und Menge der Leiter bleiben.
- Der Validator prüft V04 für die **weiteste** mögliche Leiter (Obergrenze), damit keine ATR-Spitze in die
  Liquidation führt.
- Erwartung: Dieselben ATR-Faktoren passen auf BTC und auf NEAR. Genau das misst Regel 3 der Abnahme.

### Z2 — Umgang mit der ausgeschöpften Leiter

Heute gibt es zwei Ausgänge: der SL realisiert den Verlust, oder der Bot hängt fest. Z2 bietet Wege dazwischen. Jeder
ist einzeln schaltbar.

- **Z2a Teil-TP je Nachkauf:** Jede gefüllte Nachkauf-Order bekommt einen eigenen kleinen TP (ab ihrem Füllpreis).
  Wird er erreicht, verkauft der Bot genau diese Menge mit Gewinn und legt die Nachkauf-Order wieder ein. Der Bot
  verdient so auch in einem fallenden oder seitwärts laufenden Markt, und die Position wird bei jeder Erholung kleiner.
  Der Haupt-TP auf den Durchschnitt bleibt.
- **Z2b Reserve-Leiter:** Ein Teil der Marge (z. B. 20 %) wird erst eingesetzt, wenn die Leiter ausgeschöpft ist, mit
  Abständen nach ATR (Z1). Nur wenn der Liquidationsabstand danach noch reicht.
- **Z2c Trendbruch statt fester SL:** Statt eines festen Prozent-SL reduziert der Bot die Position (ganz oder zur
  Hälfte), wenn bei ausgeschöpfter Leiter die Marktphase klar gegen ihn läuft (Regel aus Z3). Ein weiter Notfall-SL
  bleibt.

Z2a ist der wichtigste Baustein dieses Konzepts: Er erhöht die Aktivität, statt sie zu senken.

### Z3 — Marktphase steuert Größe und Tiefe

**Idee:** Die Marktphase entscheidet nicht über den Start, sondern über die Form des Zyklus.

- Phase beim Zyklusstart aus bekannten Daten, z. B. Kurs gegen EMA(200) auf 4h und deren Steigung, dazu die
  Volatilität aus Z1. Drei Phasen: mit dem Trend, gegen den Trend, seitwärts.
- Je Phase ein Faktor für **Basisorder-Anteil**, **Abdeckung** und **TP**. Gegen den Trend: kleinere Basis, tiefere
  Leiter. Mit dem Trend: normale Basis, kleinerer TP für schnellere Zyklen.
- Die Werte sind Faktoren auf die Grundkonfiguration, damit der Validator die schärfste Variante vorab prüfen kann.
- **Offene Option Z3b:** Bei klarem Gegentrend wechselt der Bot die Richtung (Long ↔ Short) an der Zyklusgrenze. Das
  ändert, was ein Bot ist (Positionsmodus, Exklusivität, Anzeige), deshalb als eigene Entscheidung (Frage 1).

### Z4 — Levels als Kaufpunkte

**Idee:** Die Levels aus Y5 (VWAP, POC, Anchored VWAP) sperren nichts mehr, sondern verbessern die Kaufpreise.

- Liegt ein Level in der Nähe einer geplanten Nachkauf-Order (innerhalb eines Bruchteils des Abstands), wird die
  Order knapp vor das Level gelegt (Long: knapp darüber).
- Start, TP und SL bleiben unberührt. Die Zahl der Zyklen ändert sich kaum, nur die Füllpreise.
- Nutzt `LevelModel` und die Level-Familien aus Y5.

### Z5 — Optimierer für die neuen Bausteine

- Suchdimensionen über die Registry: ATR-Faktoren (Z1), Teil-TP und Reserve (Z2), Phasenfaktoren (Z3), Toleranz (Z4).
- Ziel „Über Paare“ und Mindestaktivität aus §4.6 als Vorgabe für diese Bausteine.

## 6. Umgang mit Y1–Y9

- **Nichts wird gelöscht.** Die Bausteine bleiben schaltbar, die Vorgaben bleiben aus.
- **Y6–Y9** (TP/SL am Level, Leiter bis zum Level, Retest) werden in Hilfe und Panel als **„Setup-Filter“**
  gekennzeichnet: geeignet, wenn man wenige, ausgewählte Trades will, nicht für den normalen DCA-Betrieb. Sie sind ein
  möglicher Kern für einen späteren eigenen „Level-Trader“-Bot.
- **Y2 Impuls-Trailing und Y3 Wiedereinstieg** bleiben normale Bausteine und werden in Z0 nach der neuen Messlatte
  nachgemessen.
- Die Referenz „SL 3 % vom aktuellen Durchschnitt“ aus Y6 wird nicht mehr verwendet.

## 7. Reihenfolge

| Schritt | Inhalt | Warum an dieser Stelle |
|---|---|---|
| **Z0** | Messlatte: Referenz-DCA, Testfeld, Kennzahl „ausgeschöpfte Leiter“, Zufallsfilter, Mindestaktivität im Optimierer, erster Lauf über das Testfeld, Y2/Y3 nachgemessen | Ohne ehrliche Messung wiederholt sich das Problem |
| **Z1** | Leiter und TP nach ATR | Macht die Parameter über Paare übertragbar; Grundlage für Z2b und Z3 |
| **Z2** | Teil-TP je Nachkauf, Reserve-Leiter, Trendbruch | Greift die größte Verlustquelle an und erhöht die Aktivität |
| **Z3** | Marktphase steuert Größe und Tiefe | Braucht die ATR aus Z1 und die Messung je Phase aus Z0 |
| **Z4** | Levels als Kaufpunkte | Verfeinerung, wenn Z1–Z3 tragen |
| **Z5** | Optimierer für die neuen Bausteine | Je Baustein mitgezogen, abschließend über alle |

Nach jedem Schritt steht eine Abnahme nach §4.4 in ARCHITEKTUR §7.4, wie bisher. Besteht ein Baustein nicht, bleibt er
schaltbar und aus, und wir gehen trotzdem weiter.

## 8. Risiken

| Risiko | Umgang |
|---|---|
| Überanpassung | Einheitenlose Parameter, eine Einstellung über Paare, Walk-Forward, Zufallstest |
| Teil-TP (Z2a) erzeugt viele kleine Orders: Gebühren und Mindestmengen | Teil-TP nur ab Mindestnotional der Börse; Maker-Gebühren im Backtest; im Abnahmelauf die Gebühren ausweisen |
| ATR-Spitzen machen die Leiter zu weit oder zu eng | Unter- und Obergrenze in Prozent; V04 gegen die Obergrenze |
| Marktphase erkennt den Trend zu spät | Phase nur als Faktor, nie als harte Sperre; Notfall-SL bleibt |
| Live verhält sich anders (Stufe 2) | Alle Entscheidungen beim Kerzenschluss in der Engine (E1); Teil-TP-Orders bekommen deterministische ClientOrderIds wie die Leiter |

## 9. Offene Fragen an dich

1. **Richtungswechsel (Z3b):** Soll der Bot bei klarem Gegentrend die Richtung wechseln dürfen, oder bleibt ein Bot
   immer Long oder Short?
2. **Teil-TP je Nachkauf (Z2a):** Passt das zu deinem Bild von DCA? Es macht den Bot in fallenden Märkten zu einer Art
   Grid innerhalb der Leiter.
3. **Testfeld:** Passen die sieben Paare und drei Jahre? Kapital 1000 USDT, Hebel nach V04 für 30 % Rückgang?
4. **Schwellen der Abnahme:** 75 % Aktivität und 2 von 3 Zellen – zu streng, zu locker?
5. **Y6–Y9:** Als „Setup-Filter“ kennzeichnen und behalten, oder aus Panel und Optimierer ausblenden?
