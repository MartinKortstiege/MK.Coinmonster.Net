# Feature: Session Volume Profile (SVP) – User Stories

> Stand: 2026-12-12 · Status: **Entwurf, alle Fragen beantwortet (12.12.)**, nichts davon ist umgesetzt.
> Vorbild: der eingebaute TradingView-Indikator „Session Volume Profile“ mit den Einstellungen des Benutzers (§2).

## 1. Ziel und Abgrenzung

Der Benutzer arbeitet in TradingView mit dem SVP. Er will denselben Indikator im Chart sehen, mit denselben Werten: ein
Volumenprofil je Session mit POC, Value Area High und Value Area Low.

- **Jetzt:** Rechenkern, Laden der Daten, Darstellung, Einstellungen und Abgleich mit TradingView im Chart von
  CoinMonsterMaui.Net (`CryptoManager.Net.Charts`). Sessions „Tag“ und „New York“. Volumen „Total“.
- **Nach erfolgreicher Abnahme:** derselbe Indikator in ChartV4 (CryptoSeeker), SVP-6.
- **Später, eigene Stories (§6):** Volumen „Up/Down“ und „Delta“, Visible Range Volume Profile (das Profil rechts im
  Screenshot), SVP-Levels für den DCA-Bot.

## 2. Einstellungen

Vorgaben unseres Indikators. Wo sie von der TradingView-Einstellung des Benutzers abweichen, steht das dabei.

| Einstellung | Vorgabe | TradingView des Benutzers | Bedeutung |
|---|---|---|---|
| Sessions | Tag bzw. New York | All | Zwei Menüeinträge, „SVP Tag“ und „SVP New York“, gleichzeitig nutzbar (§4.1, SVP-4) |
| Volume | Total | Up/Down | Ein Balken je Zeile. Up/Down kommt später |
| Value Area Volume | 50 | 50 | Die Value Area enthält 50 % des Volumens (Vorgabe von TradingView: 70) |
| Rows Layout | Number of Rows | Number of Rows | „Row Size“ ist die Zahl der Zeilen je Profil |
| Row Size | **400** | 800 | Zeilen zwischen Hoch und Tief der Session (gerundet auf ganze Ticks). 400 reicht für den Start |
| Extend POC/VAH/VAL Right | an | an | Linien laufen nach rechts weiter |
| Volume profile | an, Values aus | gleich | Histogramm ohne Zahlen |
| Width (% of the box) | 30 | 30 | Die längste Zeile ist 30 % so breit wie die Box |
| Placement | Left | Left | Histogramm am linken Rand der Session-Box |
| Farben | Volumen, Value Area, Histogram Box | gleich | Value Area heller als der Rest, Box mit leichtem Hintergrund |
| VAH, VAL | an, grau gepunktet | gleich | |
| POC | an, weiß gepunktet | gleich | |
| Developing POC / VA | aus | aus | |
| Labels on price scale, Values in status line | aus | aus | |

**Wichtig für den Abgleich (SVP-5):** Mit 400 statt 800 Zeilen und „Total“ statt „Up/Down“ sieht das Histogramm in
TradingView anders aus. Für den Vergleich wird TradingView auf dieselben Werte gestellt (400 Zeilen); POC, VAH und VAL
hängen von der Volumen-Art nicht ab.

## 3. Prüfung: Lässt sich die Logik aus dem Pine-Skript übernehmen?

**Nein.** Der SVP ist kein Pine-Skript, sondern ein fest eingebauter Indikator von TradingView.

- Die Liste der eingebauten Pine-Skripte (`pine-facade/list?filter=standard`, 143 Einträge, abgefragt am 12.12.2026)
  enthält kein Volumenprofil.
- Auch bei den eingebauten Pine-Skripten gibt die Schnittstelle keinen Quelltext heraus (`scriptSource` leer, nur
  kompilierte Metadaten). Ein Quelltext wäre also selbst dann nicht verfügbar.

**Stattdessen:** TradingView beschreibt die Rechenregeln in seiner Hilfe ausführlich. Darauf baut der Rechenkern auf:

- [Volume profile indicators: basic concepts](https://www.tradingview.com/support/solutions/43000502040-volume-profile-indicators-basic-concepts/)
- [Session Volume Profile](https://www.tradingview.com/support/solutions/43000703072-session-volume-profile/)
- [Session volume profile charts explained](https://www.tradingview.com/support/solutions/43000745275-session-volume-profile-charts-explained/)

**Nicht dokumentiert** ist, wie das Volumen einer Kerze auf die Zeilen verteilt wird. Annahme: gleichmäßig über die
Spanne Tief bis Hoch, wie im bestehenden `VolumeProfile.cs`. Entschieden wird das im Abgleich (SVP-5).

**Schon vorhanden:** `CryptoManager.Net.Indicators/VolumeProfile.cs` (aus Y5) rechnet ein Profil mit 200 Zeilen, 70 %
Value Area und einer etwas anderen Value-Area-Regel. Daraus kommen die Linien „POC Vortag/Vorwoche“ im Chart und die
POC-Levels des DCA-Bots. SVP-1 erweitert diesen Kern, statt einen zweiten zu bauen.

## 4. Rechenregeln

### 4.1 Sessions

| Session | Zeitraum | Hinweis |
|---|---|---|
| **Tag** | Wie die Tageskerze der Börse: 00:00–24:00 UTC | Das ist 01:00 MEZ im Winter und 02:00 MESZ im Sommer |
| **New York** | 09:30–16:00 in der Zeitzone `America/New_York` (Handelszeit der NYSE, entschieden 12.12.) | Mit Sommerzeit der USA, also 15:30–22:00 Schweizer Zeit (MEZ bzw. MESZ), in den Wochen mit verschobener Umstellung (März, Ende Oktober) 14:30–21:00. Die Uhrzeiten bleiben einstellbar. Außerhalb der Session-Zeit gehören Kerzen zu keinem Profil |

Die Zeitzone wird über die Zeitzonen-Datenbank gerechnet, nicht über einen festen Versatz. In den Wochen, in denen die
USA schon oder noch Sommerzeit haben und Europa nicht, verschiebt sich die New-York-Session gegenüber MEZ um eine Stunde.
Genau so macht es TradingView.

### 4.2 Profil

| Thema | Regel (TradingView-Hilfe) |
|---|---|
| Datenbasis | Kerzen eines kleineren Zeitrahmens (§4.3), nicht die Chart-Kerzen |
| Zeilen, „Number of Rows“ | Ticks je Zeile = (Hoch − Tief) / Zeilen / Tickgröße, gerundet, mindestens 1. Die tatsächliche Zahl der Zeilen kann daher von „Row Size“ abweichen (Beispiel TradingView: 100 Ticks, 30 Zeilen → 3 Ticks je Zeile → 34 Zeilen) |
| Zeilen, „Ticks Per Row“ | „Row Size“ ist die Zahl der Ticks je Zeile, die Zeilenzahl ergibt sich |
| POC | Zeile mit dem höchsten Volumen |
| Value Area | Start am POC. Verglichen werden die nächste Zeile darüber und die nächste darunter; die mit mehr Volumen kommt dazu, solange sie das Restziel nicht überschreitet, sonst endet die Value Area. Gleichstand: die Zeile näher am POC, bei gleichem Abstand die obere |
| VAH, VAL | Höchste und tiefste Zeile der Value Area |
| Grenze | TradingView zeichnet insgesamt höchstens 6000 Zeilen. Bei 400 Zeilen je Profil sind das 15 Sessions |
| Linien nach rechts | „Verlängert die Linie, bis sie eine Kerze kreuzt“. Eine POC-Linie endet also dort, wo der Kurs sie später berührt |

### 4.3 Kleinerer Zeitrahmen

Nur für die Intervalle, die der Benutzer nutzt:

| Chart | TradingView nutzt | Wir nutzen | Kerzen je Session „Tag“ |
|---|---|---|---|
| 1m | 1 min | 1m | 1440 |
| 15m | 1 min | 1m | 1440 |
| 1h | 10 min | **5m** – 10m gibt es an den Börsen nicht; feiner ist genauer, kann aber leicht abweichen | 288 |

Andere Intervalle des Charts (5m, 4h, 1D) folgen der vollständigen Tabelle der TradingView-Hilfe; sie werden mit
umgesetzt, aber nur stichprobenartig abgenommen.

## 5. User Stories

### SVP-1 — Rechenkern Session Volume Profile

**Als** Benutzer **möchte ich**, dass die App das Session Volume Profile nach denselben Regeln wie TradingView rechnet,
**damit** POC, VAH und VAL mit meinem TradingView-Chart übereinstimmen.

Akzeptanzkriterien:
1. Der Kern in `CryptoManager.Net.Indicators` rechnet aus Kerzen des kleineren Zeitrahmens je Session: Zeilen (Preis
   von/bis), Volumen je Zeile, POC, VAH, VAL, Hoch und Tief der Session. Kauf- und Verkaufsvolumen werden je Zeile schon
   getrennt mitgeführt (Schluss ≥ Eröffnung = Kauf), damit „Up/Down“ später nur noch eine Frage der Darstellung ist.
2. Sessions „Tag“ und „New York“ nach §4.1, die New-York-Zeiten einstellbar, mit Zeitzone und Sommerzeit.
3. Einstellbar: Zeilen-Layout („Number of Rows“ oder „Ticks Per Row“) mit „Row Size“, Value Area in Prozent. Vorgaben
   wie §2.
4. Zeilen, POC und Value Area folgen §4.2. Die Verteilung des Volumens über die Kerze ist austauschbar (gleichmäßig über
   Tief–Hoch oder alles auf den Schlusskurs). Welche gilt, entscheidet SVP-5.
5. Optional je Kerze: Developing POC und Developing VA (Stand des Profils zum Schluss dieser Kerze), ohne Blick in die
   Zukunft.
6. Das bestehende Verhalten von `VolumeProfile.Compute` (200 Zeilen, 70 %, eigene Value-Area-Regel) bleibt unverändert.
   Die POC-Levels des DCA-Bots und damit alle gespeicherten Backtest-Ergebnisse ändern sich nicht.
7. Tests: die Beispiele aus der TradingView-Hilfe (100 Ticks / 30 Zeilen → 34 Zeilen; die Schritte der
   Value-Area-Rechnung), Gleichstände, Session-Grenzen „Tag“, New-York-Session über einen Wechsel der Sommerzeit (März
   und November), eine Session mit nur einem Preis, Determinismus.

### SVP-2 — Daten für das Profil laden

**Als** Benutzer **möchte ich**, dass das Profil die nötigen feinen Kerzen selbst lädt und die laufende Session
fortschreibt, **damit** ich den Indikator nur einschalten muss.

Akzeptanzkriterien:
1. Zum Chart-Intervall wird der kleinere Zeitrahmen nach §4.3 gewählt.
2. Geladen werden die Kerzen der sichtbaren Sessions, höchstens so viele Sessions, dass zusammen 6000 Zeilen nicht
   überschritten werden (bei 400 Zeilen: 15). Abgeschlossene Sessions werden zwischengespeichert und nicht neu geladen.
3. Die laufende Session wird bei jedem Schluss einer Kerze des kleineren Zeitrahmens neu gerechnet (bei 1m also jede
   Minute). Laden und Rechnen laufen im Hintergrund, der Chart bleibt bedienbar; der Ladezustand ist sichtbar.
4. Datenquelle wie der Chart (Börse des Symbols). Fehlen Kerzen, wird das Profil trotzdem gezeichnet und die Lücke
   angezeigt.

### SVP-3 — Darstellung im MAUI-Chart

**Als** Benutzer **möchte ich** das Profil so sehen wie in TradingView, **damit** ich ohne Umgewöhnung damit arbeiten kann.

Akzeptanzkriterien:
1. Je Session eine Box von Beginn bis Ende der Session (laufende Session: bis zur letzten Kerze) zwischen Hoch und Tief,
   mit Hintergrundfarbe („Histogram Box“).
2. Das Histogramm sitzt links oder rechts in der Box („Placement“). Die längste Zeile ist „Width“ Prozent der Box
   breit, die anderen im Verhältnis.
3. „Total“: ein Balken je Zeile. Zeilen der Value Area haben eine eigene, hellere Farbe.
4. POC, VAH und VAL als Linien über die Session. Mit „Extend … Right“ laufen sie nach rechts weiter, bis eine spätere
   Kerze sie berührt (laufende Session: bis zum rechten Rand).
5. Optional: Zahlen an den Zeilen („Values“), Developing POC/VA als Linien.
6. Technisch: eine eigene Zeichenerweiterung (Series Primitive) für Lightweight Charts 5.2, die auf die Kerzenserie
   gesetzt wird. Einzelne Linien-Serien je Zeile, wie heute bei den TradingView-Levels, scheiden aus (400 Zeilen je
   Session). Die Erweiterung zeichnet nur die sichtbaren Sessions und bleibt beim Scrollen und Zoomen flüssig. Sie wird
   so gebaut, dass ChartV4 sie in SVP-6 übernehmen kann (dieselbe Lightweight-Charts-Version).
7. „SVP Tag“ und „SVP New York“ sind gleichzeitig sichtbar. Die New-York-Profile liegen zeitlich innerhalb der
   Tages-Profile; damit sie unterscheidbar bleiben, hat „SVP New York“ eigene Vorgabefarben, und seine Box liegt über
   der des Tages.
8. Abgenommen auf 1m, 15m und 1h.

### SVP-4 — Einstellungen

**Als** Benutzer **möchte ich** den SVP über das Indikator-Menü ein- und ausschalten und einstellen, **damit** ich ihn
wie in TradingView anpassen kann.

Akzeptanzkriterien:
1. Zwei Einträge im Indikator-Menü des Charts, „SVP Tag“ und „SVP New York“, nach dem Muster der bestehenden Einträge
   (z. B. „DEMA 50“ und „DEMA 9“). Beide lassen sich unabhängig ein- und ausschalten und haben eigene Einstellungen.
2. Einstellungsdialog je Eintrag mit den Reitern „Eingaben“ (bei „SVP New York“ die Session-Zeiten, Value Area,
   Zeilen-Layout, Row Size, Linien verlängern) und „Stil“ (Histogramm, Werte, Breite, Platzierung, Farben, VAH/VAL/POC
   mit Farbe und Linienart, Developing POC/VA, Box-Hintergrund).
3. Volumen-Art: nur „Total“. Die Auswahl wird erst mit „Up/Down“ sichtbar.
4. Vorgaben wie §2, bei „SVP New York“ mit eigenen Farben (SVP-3). Die Einstellungen werden je Eintrag gespeichert
   (`IChartSettingsStore`) und gelten für alle Symbole.
5. Eine Änderung rechnet nur neu, was nötig ist (z. B. Farben ohne neues Rechnen, Zeilen ohne neues Laden).

### SVP-5 — Abgleich mit TradingView

**Als** Benutzer **möchte ich** belegt haben, dass unsere Werte mit TradingView übereinstimmen, **damit** ich dem
Indikator vertrauen kann.

Akzeptanzkriterien:
1. Referenzwerte von TradingView für mindestens 3 Symbole (z. B. BTCUSDT, ETHUSDT und das Symbol aus dem Screenshot),
   je 3 abgeschlossene Sessions „Tag“ und 3 Sessions „New York“, mit 400 Zeilen und 50 % Value Area.
2. Weg zu den Referenzwerten, in dieser Reihenfolge versucht:
   a. Über unsere bestehende TradingView-Anbindung (Server, Chart-Session) als eingebauter Indikator. Der SVP ist kein
      Pine-Skript; ob er sich so anlegen lässt und wie seine Ausgabe (Histogramm-Zeilen, Linien) aussieht, ist zu
      prüfen (Spike, höchstens ein halber Tag).
   b. Sonst von Hand: POC, VAH und VAL aus dem TradingView-Chart ablesen.
3. Mit den Referenzwerten wird die Verteilung des Volumens über die Kerze entschieden (§3) und der Session-Beginn
   bestätigt.
4. Abnahme: POC, VAH und VAL liegen in derselben Zeile wie bei TradingView, höchstens eine Zeile daneben. Auf 1h
   (5m statt 10m) ist eine Zeile mehr erlaubt, wenn die Ursache belegt ist.
5. Die Referenzwerte werden als Testdaten abgelegt, damit der Abgleich als automatischer Test wiederholbar ist.

### SVP-6 — SVP in ChartV4

**Als** Benutzer **möchte ich** den SVP nach der Abnahme im MAUI-Chart auch in ChartV4 haben, **damit** beide Charts
dieselben Levels zeigen.

Akzeptanzkriterien:
1. Erst nach der Abnahme von SVP-1 bis SVP-5 im MAUI-Chart.
2. Derselbe Rechenkern und dieselbe Zeichenerweiterung; ChartV4 liefert nur Daten und Einstellungen.
3. Gleiche Werte wie im MAUI-Chart für dasselbe Symbol, dieselbe Session und dieselben Einstellungen.

## 6. Später

| Thema | Inhalt |
|---|---|
| Up/Down und Delta | Volumen-Arten aus TradingView. Der Kern führt Kauf/Verkauf schon mit (SVP-1), es fehlt die Darstellung |
| Visible Range Volume Profile | Profil über den sichtbaren Bereich, rechts am Chart, ohne Box (das Profil rechts im Screenshot) |
| SVP-Levels für den DCA-Bot | POC, VAH, VAL der letzten Sessions und „Naked POC“ als Level-Familien im `LevelModel`. Passt zu Baustein Z4 („Levels als Kaufpunkte“) im Konzept Intelligenter DCA-Bot, erst nach dessen Freigabe |

## 7. Reihenfolge

SVP-1 → SVP-5 (Spike zu den Referenzwerten früh, weil er die Verteilung des Volumens entscheidet) → SVP-2 → SVP-3 →
SVP-4 → Abnahme im MAUI-Chart → SVP-6 (ChartV4).

## 8. Entscheidungen und offene Fragen

**Entschieden am 12.12.2026:**

| Frage | Entscheidung |
|---|---|
| Sessions | Nur „Tag“ (wie die Tageskerze, 00:00 UTC = 01:00 MEZ) und „New York“ |
| Chart-Intervalle | 1m, 15m, 1h |
| Welcher Chart | Zuerst MAUI, nach erfolgreicher Abnahme ChartV4 |
| Profil rechts im Screenshot | Visible Range Volume Profile, kommt später |
| Volumen-Art | Vorerst „Total“ |
| Zeilen | 400 für den Start |
| New-York-Session | 09:30–16:00 New Yorker Zeit |
| Beide Sessions gleichzeitig | Ja. Das Menü kennt keine Mehrfach-Instanzen, sondern je Variante einen Eintrag (wie „DEMA 50“, „DEMA 9“); deshalb zwei Einträge „SVP Tag“ und „SVP New York“ |

Keine offenen Fragen. Bereit zur Umsetzung nach deiner Freigabe.
