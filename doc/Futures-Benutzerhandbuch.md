# Futures – Benutzerhandbuch

Dieses Dokument beschreibt den **Futures-Bereich** – das Dashboard für einen eigenen, direkten Futures-Account
(kein Copytrading, kein Signal-Trading: hier gibt es weder einen Master noch eine Signalquelle, nur den
eigenen Account und dessen tatsächliche Positionen/Trades auf der Börse). Es richtet sich an Nutzer der
Anwendung, nicht an Entwickler, und beschreibt ausschließlich den **aktuellen** Stand – vergangene Änderungen
stehen in der [Versionshistorie](/guide/Versionshistorie), Begriffe im [Glossar](/guide/Glossar).

## Inhalt

1. [Konten & Navigation](#1-konten--navigation)
2. [Positionstabelle](#2-positionstabelle)
3. [Aktionen je Position](#3-aktionen-je-position)
4. [Detailansicht per Doppelklick](#4-detailansicht-per-doppelklick)
5. [P&L- und Orderhistory-Tabelle](#5-pl--und-orderhistory-tabelle)
6. [Dashboard: Equity, Performance, Kalender, Coins](#6-dashboard-equity-performance-kalender-coins)
7. [Bekannte Einschränkungen](#7-bekannte-einschränkungen)

---

## 1. Konten & Navigation

Jeder konfigurierte Futures-API-Key erscheint als eigene Kachel auf der Futures-Übersicht. Live- und
Demo-/Testnet-Accounts werden getrennt gruppiert – die „Gesamt"-Ansicht (Kachel bzw. eigene Seite) fasst alle
Accounts **einer** dieser beiden Gruppen zusammen, mischt Live und Demo aber nie. Auf der Detailseite eines
einzelnen Accounts wechselt ein Pfeil-Paar bzw. ein Dropdown zwischen allen Accounts derselben Gruppe, ohne
zurück zur Übersicht zu müssen.

Jede Account-Detailseite hat drei Tabs: **Positionen**, **P&L** und **Orderhistory** (siehe unten), sowie einen
Dashboard-Bereich mit Kontokennzahlen, Performance-Chart, Handelskalender und einer Pro-Coin-Auswertung (siehe
Abschnitt 6).

![Futures-Übersicht mit mehreren Accounts](Futures-Benutzerhandbuch-images/accounts-overview.png)

---

## 2. Positionstabelle

Zeigt alle aktuell offenen Positionen dieses Accounts (bzw. aller Accounts der Gruppe in der
„Gesamt"-Ansicht). Der Symbolname steht zusammen mit Richtung, Hebel und Margin-Modus (Cross/Isolated) in
einer zweiten Zeile darunter – z. B. „Long 25x Cross Margin".

| Spalte | Bedeutung |
|---|---|
| Entry | Durchschnittlicher Einstiegspreis |
| Cost | Eingesetzte Margin (Positionsgröße × Einstiegspreis ÷ Hebel) – **nicht** der volle Positionswert |
| Breakeven | Geschätzter Preis, ab dem die Position unter Berücksichtigung der Round-Trip-Gebühr im Plus ist (grobe Schätzung, siehe Abschnitt 7) |
| Liq. Price | Liquidationspreis der Börse |
| Price | Aktueller Marktpreis, ca. jede Sekunde live aktualisiert (siehe Hinweis unten) |
| Unrealized P&L | Laufender, noch nicht realisierter Gewinn/Verlust |
| Realized P&L | Bereits realisierter Gewinn/Verlust auf dieser noch offenen Position (z. B. durch eine frühere Teilschließung) – nicht jede Börse liefert diesen Wert, dann erscheint „-" |
| TP/SL | Aktuell auf der Börse gesetztes Take-Profit/Stop-Loss, falls vorhanden |
| Trailing TP | Zweizeilig: **Active** (Aktivierungspreis) und **Retracement** (Abstand in %), falls ein Trailing Stop gerade aktiv ist, sonst „-" – siehe Abschnitt 3. Zeigt auch einen Trailing Stop an, der direkt auf der Börse gesetzt wurde (bei Bybit) |

![Positionstabelle mit allen Spalten](Futures-Benutzerhandbuch-images/positions-table.png)

In der **„Gesamt"-Ansicht** (mehrere Accounts gleichzeitig) erscheint zusätzlich eine **Account**-Spalte, die
angibt, zu welchem der zusammengefassten Accounts die jeweilige Zeile gehört.

**Hinweis zur „Price"-Spalte**: alle Zeilen werden gemeinsam in einem Rutsch aktualisiert (ein gebündelter
Preis-Abruf pro Sekunde, nicht einer pro Zeile), damit die Tabelle bei vielen offenen Positionen responsiv
bleibt.

---

## 3. Aktionen je Position

Am Ende jeder Zeile stehen vier Icon-Buttons:

- **Close** – schließt die gesamte Position sofort per Market-Order (reduce-only, kann die Position nie
  versehentlich auf die Gegenseite drehen).
- **TP/SL setzen** – öffnet einen Dialog zum direkten Setzen von Take-Profit und/oder Stop-Loss auf der
  Börse. Beide Werte sind unabhängig voneinander – ein leeres Feld lässt den jeweils bestehenden Wert
  unverändert.

  ![TP/SL setzen-Dialog](Futures-Benutzerhandbuch-images/tp-sl-dialog.png)
- **Trailing TP** – öffnet einen Dialog mit **Aktivierungspreis** und dem Abstand, wahlweise als **Prozent**
  oder **absoluter Preis** eingebbar (beide Felder rechnen sich anhand des aktuellen Live-Preises gegenseitig
  um - z. B. bei Bitcoin 300 USDT ≈ 0,37 %). Beide Felder leer lassen deaktiviert Trailing TP für diese
  Position (falls zuvor aktiviert).

  ![Trailing TP-Dialog](Futures-Benutzerhandbuch-images/trailing-tp-dialog.png)
  - **Bybit**: echtes, von der Börse selbst verwaltetes Trailing Stop (dasselbe Feature wie direkt auf
    Bybit) – wird sofort beim Speichern gesetzt, die Börse zieht danach kontinuierlich selbst nach, kein
    Warten auf einen Sweep. Ein direkt auf Bybit (nicht über diese App) gesetzter Trailing Stop wird ebenso
    live in der Tabelle angezeigt (Retracement-Wert) – der Aktivierungspreis bleibt dabei allerdings „-",
    da Bybit ihn beim Auslesen nicht zurückgibt, nur beim Setzen.
    - Bybit verlangt dabei, dass der Aktivierungspreis **bereits jetzt** über (Long) bzw. unter (Short) dem
      aktuellen Einstiegs- **und** Live-Preis liegt – ein bereits „eingeholter" Aktivierungspreis wird sonst
      mit einem Börsenfehler abgelehnt. Der Dialog prüft das direkt beim Eingeben und markiert das Feld rot,
      falls das nicht der Fall ist.
  - **Andere Börsen (Bitget, Bitunix)**: kein natives Trailing-Stop-Attribut auf Positionsebene vorhanden -
    hier zieht stattdessen ein Hintergrunddienst nach: Trailing TP wird erst **aktiv**, sobald der Live-Preis
    den Aktivierungspreis in günstiger Richtung erreicht (Long: Preis ≥ Aktivierung; Short: Preis ≤
    Aktivierung) – vorher passiert nichts. Ab der Aktivierung merkt sich der Dienst den bisher günstigsten
    erreichten Preis und zieht den Take-Profit um den konfigurierten Abstand nach – aber **nie lockerer** als
    der zuletzt gültige Take-Profit.
  - Trailing TP wird für einen Account automatisch **nicht** angewendet, solange dieser Account gleichzeitig
    als aktiver Child-Account in einem Copytrading-Link verwendet wird – dort übernimmt Copytradings eigene
    TP/SL-Verwaltung bereits die Kontrolle, um Konflikte zu vermeiden.
- **History** – öffnet eine Liste der bereits geschlossenen Trades für genau dieses Symbol auf diesem
  Account (dieselbe Tabelle wie der P&L-Tab, hier auf ein Symbol gefiltert).

---

## 4. Detailansicht per Doppelklick

Ein Doppelklick auf eine beliebige Datenzelle einer Positionszeile (außer Symbol und Aktionen-Spalte) öffnet
ein Popup (ca. 90 % der Bildschirmgröße) mit einem eingebetteten TradingView-Chart (Candles + MACD/RSI) und
einer Info-Leiste daneben: Entry, Live, Gewinn, Breakeven, TP, SL, Trailing TP (zweizeilig Active/Retracement
wie in der Tabelle, falls aktiv, sonst „-"), sowie dieselben Aktions-Buttons wie in der Tabelle
(Close/TP-SL/Trailing TP/History) – ein Klick dort wirkt sich exakt genauso aus wie der gleichnamige Button
in der Tabelle selbst.

**Hinweis zur „Live"-Zeile**: zeigt denselben live aktualisierten Preis wie die „Price"-Spalte der Tabelle
(ca. jede Sekunde, siehe Abschnitt 2) – ein echter, von der Börse abgefragter Marktpreis, keine Näherung.

Symbol-Spalte in der Tabelle selbst: **Linksklick** öffnet das Symbol in einem TradingView-Tab, **Rechtsklick**
öffnet es direkt auf der Börse – beide nutzen denselben wiederverwendeten Browser-Tab bei wiederholtem Klick,
damit eine bestehende Login-Sitzung dort nicht verloren geht.

---

## 5. P&L- und Orderhistory-Tabelle

**P&L**: nur bereits geschlossene Trades, neueste zuerst. **Orderhistory**: dieselben geschlossenen Trades,
zusätzlich auf der ersten Seite die aktuell offenen Positionen mit eingeblendet (erkennbar am gelben statt
grün/rot gefärbten Punkt am Zeilenanfang – offen ist weder Gewinn noch Verlust, bis die Position schließt).

Der Punkt vor einer **geschlossenen** Zeile ist grün, wenn der Trade im Gewinn geschlossen wurde, rot bei
Verlust. Neben Richtung und Hebel (zweite Zeile unter dem Symbol, wie in der Positionstabelle) zeigt die
Gewinn-Spalte den absoluten und prozentualen Wert, die Fees-Spalte die addierten Open+Close-Gebühren. Ein
Doppelklick auf eine Datenzelle öffnet denselben eingebetteten Chart wie in der Positionstabelle (ohne
Info-Leiste/Aktionen – ein bereits geschlossener Trade hat keine Aktionen mehr, für die es sich lohnt, sie
extra einzublenden).

Es gibt **keine „Open Time"-Spalte** – die Börsen-Endpunkte, aus denen diese Tabelle gespeist wird, liefern
für einen geschlossenen Trade nachweislich keinen echten Eröffnungszeitpunkt, nur den Zeitpunkt der
schließenden Order.

---

## 6. Dashboard: Equity, Performance, Kalender, Coins

Neben der Tabelle zeigt jede Account-Detailseite (und die „Gesamt"-Seite, dort über alle Accounts der Gruppe
summiert):

- **Kontokennzahlen**: Equity, Wallet Balance, Unrealized P&L, heutiges Ergebnis (absolut/%), verfügbare
  Margin, Anzahl aktiver Coins, sowie zwei Verhältniszahlen (heutiges Ergebnis vs. Ø-Tagesgewinn, offenes
  Risiko vs. Ø-Tagesgewinn).
- **Performance-Chart**: kumulierter geschlossener Gewinn/Verlust über 7/30/90 Tage.
- **Handelskalender**: Tagesübersicht mit Gewinn/Verlust pro Tag.
- **Pro-Coin-Auswertung**: realisierter Gewinn/Verlust gruppiert nach Symbol.

---

## 7. Bekannte Einschränkungen

- **Breakeven** ist eine grobe Schätzung (Einstiegspreis ± 0,11 % geschätzte Round-Trip-Gebühr), keine exakte,
  auf den tatsächlichen Kontogebühren basierende Berechnung – dieselbe vereinfachte Konvention wird auch in
  Copytradings Detailansicht verwendet.
- **TP/SL-Anzeige** in der Positionstabelle ist best effort: nicht jede Börse liefert ein gesetztes TP/SL in
  ihren offenen Positionsdaten zuverlässig zurück (z. B. bei Bitget fehlt es grundsätzlich) – ein leeres Feld
  bedeutet dort nicht zwingend, dass kein TP/SL gesetzt ist, sondern kann auch heißen, dass die Börse es nicht
  meldet.
- **Realized P&L** auf einer noch offenen Position ist ebenfalls best effort, aus denselben Gründen (bei
  Bybit zuverlässig verfügbar, bei anderen Börsen ggf. „-").
- **Trailing SL** ist für normale Futures-Positionen bewusst nicht vorgesehen (anders als bei Copytrading) –
  dort gibt es stattdessen **Trailing TP** (siehe Abschnitt 3).
