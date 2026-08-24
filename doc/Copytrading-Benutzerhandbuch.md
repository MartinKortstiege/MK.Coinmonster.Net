# Copytrading – Benutzerhandbuch

> **Stand:** Server-Version 2026.8.24.2139, UI-Version 2026.8.24.2139

Dieses Dokument beschreibt alle Regeln und Funktionen, nach denen CryptoManager.Net Trades von einem
**Master-Account** auf einen oder mehrere **Child-Accounts** kopiert. Es richtet sich an Nutzer der Anwendung,
nicht an Entwickler.

## Inhalt

1. [Grundstruktur: Gruppen und Links](#1-grundstruktur-gruppen-und-links)
2. [PnL-Anzeige in der Positionstabelle](#2-pnl-anzeige-in-der-positionstabelle)
3. [Regeln beim Öffnen einer Position](#3-regeln-beim-öffnen-einer-position)
4. [Größenanpassung & Synchronisation](#4-größenanpassung--synchronisation)
5. [Take-Profit / Stop-Loss](#5-take-profit--stop-loss)
6. [Regeln beim Schließen einer Position](#6-regeln-beim-schließen-einer-position)
7. [Equity Guard (Verlustschutz)](#7-equity-guard-verlustschutz)
8. [Pro-Symbol-Steuerung (Soft-Stop / Pause)](#8-pro-symbol-steuerung-soft-stop--pause)
9. [Weitere Einstellungen](#9-weitere-einstellungen)
10. [Ausführungsdetails (Slippage, Retries)](#10-ausführungsdetails-slippage-retries)
11. [Tägliches Trade-Limit](#11-tägliches-trade-limit)
12. [Historie & Journal](#12-historie--journal)
13. [Benachrichtigungen](#13-benachrichtigungen)
14. [Schnellübersicht: einstellbar vs. automatisch](#14-schnellübersicht-einstellbar-vs-automatisch)

---

## 1. Grundstruktur: Gruppen und Links

Eine **Copy-Gruppe** besteht aus genau einem **Master-Account** (dessen Trades beobachtet werden) und einem
festen Handelsmodus (Spot **oder** Futures – kann nach dem Anlegen nicht mehr geändert werden). Eine Gruppe
kann jederzeit **pausiert** und wieder **fortgesetzt** werden (siehe [Abschnitt 9](#9-weitere-einstellungen)).

An eine Gruppe werden ein oder mehrere **Links** gehängt – jeder Link verbindet die Gruppe mit genau einem
**Child-Account**, auf den kopiert wird. Ein Account kann nicht gleichzeitig Master und Child sein, und ein
Child-Account kann nur in genau einer Gruppe verwendet werden.

Jeder Link hat seine eigenen Einstellungen (Factor, Regeln, Hebel-Obergrenze, Verlustschutz, …) – mehrere
Links derselben Gruppe können also völlig unterschiedlich konfiguriert sein, obwohl sie alle demselben
Master folgen.

### Der Factor

Der **Factor** ist der zentrale Hebel, mit dem die Positionsgröße skaliert wird:

> Ziel-Menge auf dem Child = Menge auf dem Master × Factor

Beispiel: Der Master hält 1.0 BTC, Factor = 0.5 → der Child soll 0.5 BTC halten. Factor = 2.0 → der Child soll
2.0 BTC halten. Der Factor bezieht sich immer auf die **Stückzahl** (Coins), nicht auf den Kapitaleinsatz oder
die Margin – unterschiedliche Kontogrößen oder Hebel auf Master und Child wirken sich nicht automatisch aus.
Der Factor muss größer als 0 sein, eine Obergrenze gibt es nicht.

---

## 2. PnL-Anzeige in der Positionstabelle

### Aktualisierungsintervall

Der Preis, aus dem die PnL live berechnet wird, kommt nicht in Echtzeit an, sondern wird serverseitig
gebündelt: Ticker-Updates von der Börse werden **alle 5 Sekunden** an alle verbundenen Clients verteilt. Die
Oberfläche selbst aktualisiert die Anzeige zusätzlich höchstens alle 500 ms (reine Bildschirm-Auffrischung,
keine neue Preisquelle). Effektiv bewegt sich die PnL-Zahl also **alle ~5 Sekunden**, nicht öfter.

Wichtig: Das betrifft nur den *Preis*. Menge, Einstiegspreis, TP/SL usw. je Zeile werden **nicht**
periodisch neu geladen, sondern nur beim Seitenaufruf, Kontowechsel, Klick auf „Refresh" oder nach einer
Aktion (Sync/Close/Force Copy).

### Behobener Fehler: eingefrorene PnL (behoben in UI-Version 2026.8.17.1413)

Bis einschließlich UI-Version 2026.8.16.1222 konnte die Live-Preisanzeige einer Positionszeile dauerhaft
einfrieren, obwohl sich der tatsächliche Marktpreis weiter bewegte – die PnL-Zahl blieb dann bei einem alten
Stand stehen, ohne dass ein Fehler sichtbar war. Ursache war ein interner Buchführungsfehler bei der
Preis-Abonnements-Verwaltung: Wurde ein Symbol vorübergehend nicht mehr benötigt (z. B. weil zwischen zwei
Child-Accounts gewechselt oder eine Position zwischenzeitlich geschlossen und später erneut eröffnet wurde),
wurde das zugehörige Preis-Abonnement zwar serverseitig beendet, aber beim erneuten Bedarf **nicht wieder
aktiviert**. Betroffen waren sowohl die Copytrading- als auch die Signal-Trading-Positionsseite. Der Fehler
ist behoben; seither wird ein Abonnement in jedem Fall korrekt erneuert, sobald ein Symbol wieder in der
Tabelle erscheint.

### Zweiter, unabhängiger Fehler (behoben in UI-Version 2026.8.18.1738)

Der oben beschriebene Fix hat das Problem nicht vollständig behoben – ein zweiter, unabhängiger Fehler in
derselben Preis-Abonnements-Verwaltung konnte ebenfalls zu dauerhaft eingefrorenen Preisen führen: Das erste
Abonnieren eines Symbols beim Laden der Seite lief parallel zum Verbindungsaufbau der Live-Verbindung selbst
(direkt nach dem Login, bevor diese Verbindung fertig aufgebaut war). Traf das Abonnement diesen kurzen
Moment, schlug es fehl – wurde intern aber trotzdem als „abonniert" gebucht, wodurch es nie wieder versucht
wurde, auch nicht nach einem Klick auf „Refresh". Das erklärt, warum das Problem nach dem ersten Fix weiterhin
gelegentlich auftrat (abhängig von Zeitpunkt/Verbindungsgeschwindigkeit beim Laden der Seite, nicht bei jedem
Aufruf). Jetzt wird ein Abonnement nur noch bei tatsächlichem Erfolg als aktiv gebucht, und die Seite versucht
es zusätzlich automatisch erneut, sobald die Verbindung (wieder-)hergestellt ist – ganz ohne Zutun des Nutzers.
Auch dieser Fehler betraf beide Positionsseiten (Copytrading und Signal-Trading).

### Geplant: gebührenbereinigte PnL (noch nicht umgesetzt)

Ziel: Eine grün/positiv angezeigte PnL soll zuverlässig bedeuten, dass beim Schließen tatsächlich ein Gewinn
übrig bleibt – nicht nur, dass sich der Kurs seit Einstieg positiv bewegt hat. Dafür sollen künftig alle
Kosten mit eingerechnet werden:

- **Open-Gebühr**: exakt ermittelbar aus den tatsächlichen Fill-Daten der Eröffnungsorder.
- **Close-Gebühr**: da Schließungen immer als Market-Order ausgeführt werden, lässt sich das gut schätzen –
  aktueller Taker-Gebührensatz des Accounts × aktueller Positionswert.
- **Funding-Gebühr**: kann für eine offene Position nicht exakt berechnet werden, da es keine
  börsenübergreifende, generische Datenquelle für das tatsächlich abgerechnete Funding gibt (nur die reine
  Markt-Funding-*Rate* ist generisch verfügbar, nicht der Ist-Betrag pro Account). Geplanter Näherungsansatz:
  Einmal täglich um 0 Uhr wird pro Symbol und Börse der **durchschnittliche Funding-Satz der letzten 30 Tage**
  aus der Markt-Funding-Historie berechnet und für den restlichen Tag auf die Haltedauer offener Positionen
  angewendet. Das ist nur eine Näherung, aber deutlich näher an der Realität als die aktuelle, komplett
  gebührenfreie Anzeige.

  **Größenordnung zur Einordnung** (allgemeine Richtwerte, keine Messwerte): Eine komplette Open+Close-Runde
  kostet bei üblichen Taker-Gebühren auf USDT-Perpetuals ca. 0,1–0,15 % einmalig. Funding auf ruhigen
  Hauptpaaren (BTC, ETH) liegt oft bei ca. 0,01 %/8h (≈0,03 %/Tag) – bei eintägiger Haltedauer vergleichbar
  mit der einmaligen Open/Close-Gebühr, bei mehrtägigem Halten übersteigt Funding sie klar. Bei
  volatilen/einseitig positionierten Symbolen kann Funding zeitweise auf 0,05–0,1 %+/8h steigen und dann
  bereits nach wenigen Stunden die Open/Close-Gebühr übertreffen. Kurz: Bei kurzen Trades (Stunden) dominiert
  meist die Open/Close-Gebühr, bei mehrtägig gehaltenen Positionen oft das Funding.

### Detailansicht per Doppelklick

Ein Doppelklick auf eine beliebige Zelle einer Positionszeile (außer Symbol-Spalte und Aktions-Buttons) öffnet
ein Popup-Fenster (ca. 90 % der Bildschirmgröße) mit:

- Einem eingebetteten TradingView-Chart des Symbols (Candles + MACD/RSI-Indikatoren automatisch aktiviert;
  das Volumen-Histogramm ist bewusst ausgeblendet, da es bereits im Candle-Chart selbst sichtbar ist).
- Einer Info-Leiste rechts daneben mit je einem Block pro offener Positionsseite (bei Hedge-Symbolen Long und
  Short gestapelt untereinander): Einstiegspreis, Live-Preis, Gewinn/Verlust (absolut und in %), Breakeven,
  TP, SL und Trailing SL – jeweils getrennt für Master und Child.
- Denselben Aktions-Buttons wie in der Haupttabelle (Sync, Close, Historie, Soft-Stop/Pause-Umschaltung sowie
  „TP/SL setzen") – ein Klick wirkt sich exakt genauso aus wie der gleichnamige Button in der Tabelle selbst,
  es handelt sich um dieselbe Funktion, nur an einer anderen Stelle aufrufbar.

**Hinweis zum eingebetteten Chart**: Es wird die kostenlose, öffentlich eingebettete TradingView-Widget-Variante
verwendet. Diese erlaubt kein programmatisches Einzeichnen von Preis-Linien (Entry/TP/SL/Breakeven direkt auf
dem Chart) und keine Kontrolle über die Höhe der MACD/RSI-Indikator-Panes – beides ist technisch nur mit dem
separat lizenzierten, kostenpflichtigen „Charting Library"-Produkt von TradingView möglich. Die entsprechenden
Werte stehen deshalb stattdessen als Zahlen in der Info-Leiste neben dem Chart.

**Warum kein externer Tab mehr?** Der bisherige „In TradingView öffnen"-Link öffnete bei jedem Klick einen
neuen Browser-Tab statt einen bestehenden wiederzuverwenden – anders als bei den Börsen-Links (Bybit, Bitget,
Bitunix), die zuverlässig denselben Tab wiederverwenden. Ursache ist ein von TradingView selbst gesetzter
Sicherheits-Header (`Cross-Origin-Opener-Policy: same-origin-allow-popups`), der eine Tab-Wiederverwendung für
genau diese Domain grundsätzlich verhindert – unabhängig vom eigenen Code, technisch nicht umgehbar. Die neue
eingebettete Detailansicht löst dieses Problem, indem sie den Chart direkt in der Anwendung anzeigt statt in
einem externen Tab zu öffnen.

---

## 3. Regeln beim Öffnen einer Position

### Was einen Copy-Open auslöst

- **Fill des Masters** (Regelfall): Sobald der Master eine Position eröffnet oder vergrößert, wird das
  innerhalb von Sekunden per Live-Verbindung erkannt und an alle Links der Gruppe weitergegeben.
- **Limit-Order des Masters** (nur Futures): Platziert der Master eine noch nicht ausgeführte Limit-Order,
  wird sofort eine identische Limit-Order (gleicher Preis) auf dem Child platziert. Ändert der Master Preis
  oder Menge, wird die Child-Order entsprechend nachgezogen; storniert der Master, wird auch die Child-Order
  storniert. Füllt sich die Master-Order, während die Child-Order noch offen ist, wird die Child-Order
  storniert und stattdessen sofort eine Market-Order platziert, damit der Child die Position sicher bekommt.
- **Manuell**: über den „Sync"-Button auf der Positionsseite, oder „Trotzdem kopieren" bei einer zuvor aus
  Regelgründen abgelehnten Position (siehe [Force Copy](#force-copy)).
- Der periodische Hintergrund-Abgleich (alle 15 Sekunden) eröffnet **von sich aus nie** eine neue Position –
  er erkennt nur Abweichungen und markiert sie, damit sie synchronisiert werden können (siehe Abschnitt 4).

### Prüfungen vor dem Kopieren

Bevor eine neue oder vergrößernde Position tatsächlich auf dem Child platziert wird, durchläuft sie
mehrere Prüfungen – die erste zutreffende verhindert das Kopieren:

1. **Link deaktiviert** – nichts passiert.
2. **„Copying gestoppt"** (z. B. nach Equity-Guard-Auslösung) – neue/vergrößernde Trades werden blockiert,
   Schließungen laufen weiter normal.
3. **Symbol blockiert** (Soft-Stop oder Pause für dieses Symbol/diese Seite, siehe Abschnitt 8).
4. **Link ist „out of sync"** (siehe Abschnitt 4) – im manuellen Modus wird abgelehnt und auf den Nutzer
   gewartet; im automatischen Modus wird geprüft, ob der Preis günstig genug ist, um den Child direkt auf die
   volle Zielgröße nachzuziehen.
5. **Tägliches Trade-Limit erreicht** (siehe Abschnitt 11).
6. **Copy-Regeln** (falls konfiguriert):
   - *Mindest-Gewinnrate*: Der Take-Profit des Masters muss mindestens X % vom Einstieg entfernt sein –
     andernfalls (oder wenn der Master gar kein TP gesetzt hat) wird abgelehnt.
   - *Mindest-Gewinnbetrag*: Der beim Child-Volumen erwartete Gewinn bis zum Master-TP muss mindestens den
     eingestellten Betrag erreichen.
   - *Maximales Stop-Loss-Risiko*: Der Stop-Loss des Masters darf höchstens X % vom Einstieg entfernt sein
     – ist er weiter weg oder gar nicht gesetzt, wird abgelehnt.
   
   Diese drei Regeln sind optional; ist keine davon konfiguriert, wird nicht einmal geprüft.
7. **Handelbarkeit auf der Child-Börse**: Existiert das Symbol dort nicht unter demselben Namen (und ist auch
   kein Symbol-Mapping dafür hinterlegt, siehe unten), nicht mit der passenden Notierungswährung, oder ist der
   Handel aktuell ausgesetzt, wird abgelehnt.
8. **Mindestordergröße**: Ist die berechnete Menge zu klein (unter Mindeststückzahl oder Mindest-Ordervolumen
   der Börse), wird abgelehnt.

Erst danach wird die tatsächliche Order auf dem Child platziert. Reicht das Guthaben auf dem Child-Account
nicht aus, gibt es **keine vorherige Prüfung** – die Order wird versucht, die Börse lehnt sie ab, und die
Position landet mit dem Fehlercode der Börse im Status „Error" (sichtbar in der Historie der Position).

### Symbol-Mapping bei abweichenden Coin-Namen

Manche Coins heißen auf verschiedenen Börsen unterschiedlich (z. B. „1000BONK" auf der einen, „BONKUSDT" auf
der anderen). Kennt die Child-Börse den Master-Coin nicht unter seinem eigenen Namen, erscheint in der
Positionstabelle statt des „Sync"-Buttons ein gelber **„Map"-Button** (auch in der Detailansicht per
Doppelklick, siehe Abschnitt 2).

Ein Klick öffnet einen Dialog mit einer durchsuchbaren Liste aller aktuell handelbaren Symbole der
Child-Börse. Nach Auswahl des passenden Coins wird das Mapping gespeichert – und zwar sofort für **alle**
eigenen Child-Accounts auf dieser Börse (nicht nur für den gerade angezeigten), sowie für jede bestehende und
künftige Copy-Gruppe. Ab dann funktionieren Sync, Close, TP/SL und die automatische Synchronisation für diesen
Coin ganz normal.

Hat bereits ein **anderer** Nutzer der Anwendung für dieselbe Kombination aus Child-Börse und Master-Coin ein
Mapping hinterlegt, wird dessen gewählter Coin im Dialog als Vorschlag oben angezeigt – so muss nicht erneut
gesucht werden. Das eigene Mapping bleibt davon unabhängig: es wird nur als Vorschlag übernommen, wenn aktiv
darauf geklickt wird, nie automatisch.

### Force Copy

Wurde eine Position **nur** wegen einer der drei Copy-Regeln (Mindest-Gewinnrate, Mindest-Gewinnbetrag,
maximales SL-Risiko) abgelehnt, erscheint in der Positionstabelle ein roter Button **„Trotzdem kopieren"**.
Damit wird die Ablehnung genau für diesen einen Trade übersteuert – alle anderen Prüfungen (Mindestordergröße,
Hebel-Obergrenze, Hedge-Mode) gelten weiterhin. Aus anderen Gründen abgelehnte Trades (z. B. tägliches Limit,
blockiertes Symbol, „out of sync") lassen sich nicht per Force Copy erzwingen.

---

## 4. Größenanpassung & Synchronisation

### Wie die Zielgröße berechnet wird

Die gewünschte Child-Menge ergibt sich immer aus `Master-Menge × Factor`, gerundet auf die von der Börse
vorgegebene Schrittgröße. Das gilt sowohl beim erstmaligen Kopieren als auch beim Nachziehen einer bereits
bestehenden Position.

### Wann eine Position als „out of sync" gilt

Ein Hintergrunddienst vergleicht alle 15 Sekunden für jeden Link die tatsächliche Child-Menge mit dem
Soll-Wert (Master-Menge × Factor). Weicht sie um mehr als **2 %** ab, wird der Link als **„Synchronisation
erforderlich"** markiert (roter bzw. gelber Punkt in der Positionsübersicht) – ab diesem Zeitpunkt werden
neue/vergrößernde Trades für diesen Link blockiert, bis wieder synchron ist. **Schließungen und TP/SL-Pflege
laufen davon unberührt immer weiter.** Sobald wieder alles im Toleranzbereich liegt, wird die Markierung
automatisch wieder entfernt.

### Die zwei Wiederherstellungs-Modi

Pro Link lässt sich einstellen, wie mit „out of sync" umgegangen wird:

- **Manuell** (Standard): Es passiert nichts von selbst. Der Nutzer muss auf der Positionsseite den
  **„Sync"-Button** klicken, um den Child manuell auf die Zielgröße zu bringen.
- **Automatisch**: Das System versucht selbstständig, den Child nachzuziehen – aber nur, wenn der aktuelle
  Preis dafür nicht schlechter ist als der eigene Einstieg des Masters (bzw. bei einer bereits teilweise
  gefüllten Position: nicht schlechter als der bisherige Durchschnittspreis des Child, nach Einrechnung des
  Nachkaufs). Ist der Preis (noch) nicht gut genug, wird gewartet und bei der nächsten Gelegenheit erneut
  geprüft – es wird **nie** zu einem bewusst schlechteren Preis nachgekauft, außer durch die unten
  beschriebene Alterstoleranz.

  Im Gegensatz zum manuellen Modus wird beim automatischen Sync **immer die volle Zielgröße** angestrebt,
  nicht nur der einzelne ausgelöste Trade.

#### Alters-basierte Toleranz

Damit eine Position im Automatik-Modus nicht endlos auf einen Preis wartet, der vielleicht nie wiederkommt
(z. B. nach einem längeren technischen Ausfall der Verbindung zum Master), wird die geforderte Preisgüte mit
der Zeit lockerer:

- Direkt nachdem ein Link als „out of sync" markiert wurde, gilt weiterhin die strenge Regel: nur ein
  mindestens gleich guter Preis wird akzeptiert (0 % Toleranz).
- Je länger der Link ununterbrochen unsynchronisiert bleibt, desto mehr ein leicht schlechterer Preis wird
  toleriert – linear ansteigend bis zu einer Obergrenze.
- **Standardeinstellung**: nach 24 Stunden werden bis zu 2 % schlechterer Preis akzeptiert (linear dazwischen,
  z. B. nach 12 Stunden bis zu 1 %). Diese Werte sind über die Server-Konfiguration einstellbar
  (`Copytrading:AutoRecoveryMaxTolerancePct`, `Copytrading:AutoRecoveryToleranceRampHours`), nicht über die
  Oberfläche.
- Sobald über diese Toleranz synchronisiert wurde, ist das in der Historie der Position sichtbar (der
  verwendete Toleranzwert wird mit protokolliert).
- Ein Link, der neu markiert wird, startet immer wieder bei 0 % Toleranz – der „Timer" läuft ab dem Moment,
  in dem die Abweichung zuletzt festgestellt wurde, nicht ab irgendeinem festen Zeitpunkt.

---

## 5. Take-Profit / Stop-Loss

### Automatisches Nachbilden des Master-TP/SL

Setzt, verschiebt oder löscht der Master ein Take-Profit oder Stop-Loss, wird das auf dem Child
nachgezogen – allerdings **nicht als 1:1-Preiskopie**, sondern als **gleiches prozentuales Verhältnis** zum
jeweils eigenen Einstiegspreis. Beispiel: Liegt der Master-TP 5 % über seinem Einstieg, wird der Child-TP auf
5 % über dem eigenen (ggf. etwas abweichenden) Einstiegspreis gesetzt. Dadurch bleibt das Chance-Risiko-Profil
gleich, auch wenn Master und Child zu leicht unterschiedlichen Kursen eingestiegen sind.

Das TP/SL wird direkt an die Position angehängt (kein separates Order-Ticket) und für beide Seiten (Long/Short)
getrennt behandelt, falls Hedge-Modus genutzt wird. Für Symbole im Soft-Stop oder Pause-Modus wird die
TP/SL-Pflege ausgesetzt (siehe Abschnitt 8).

### Standard-TP/SL (optional, pro Link einstellbar)

Über die Link-Einstellungen lässt sich ein **Standard-Take-Profit** und **Standard-Stop-Loss** in Prozent
hinterlegen. Diese werden **automatisch direkt nach der ersten Eröffnung** einer neuen Position gesetzt,
berechnet vom eigenen Einstiegspreis des Child – so ist jede neue Position sofort abgesichert, auch bevor der
Master selbst ein TP/SL gesetzt hat.

Wichtig: **Sobald der Master ein eigenes TP/SL setzt, überschreibt das immer den Standardwert.** Der
Standardwert ist also nur eine Absicherung für die Zeit, in der der Master (noch) kein eigenes TP/SL hat.

Ein Hintergrunddienst prüft alle 15 Sekunden erneut, ob TP/SL des Child noch zum Master (bzw. zum
Standardwert, falls der Master keins hat) passt – **wird das TP/SL manuell direkt an der Börse verändert,
wird es innerhalb von rund 15 Sekunden wieder auf den erwarteten Wert zurückgesetzt**, sofern das Symbol nicht
per Soft-Stop/Pause ausgenommen ist.

### Maximales Stop-Loss-Risiko als Obergrenze

Ist `MaxSlPct` konfiguriert, wirkt es doppelt:

1. Als **Öffnungs-Regel**: Ist das SL des Masters weiter entfernt als erlaubt (oder fehlt ganz), wird das
   Öffnen abgelehnt (force-copyable, siehe Abschnitt 3).
2. Als **laufende Obergrenze**: Verschiebt der Master sein SL später weiter weg, als es die Obergrenze
   erlaubt, wird das Child-SL nur bis zur Obergrenze mitgezogen – es wird also nie riskanter als eingestellt,
   selbst wenn der Master selbst mehr Risiko eingeht.

### Manuelles TP/SL setzen (Dialog)

Über den Button „TP/SL setzen" (in der Detailansicht, siehe Abschnitt 2, „Detailansicht per Doppelklick") lässt
sich für eine offene Position ein eigener Take-Profit und/oder Stop-Loss eintragen, unabhängig vom
automatischen Nachbilden des Master-TP/SL.

Wichtig:

- Es wird **ausschließlich das TP/SL auf dem Child** gesetzt – der Master wird dabei nie angefasst.
- Sobald gespeichert wird, schaltet die Anwendung dieses Symbol/diese Seite automatisch auf **Soft-Stop**
  (siehe Abschnitt 8) – ein Close vom Master wird also weiterhin mitkopiert, ein Auf-/Ausbau der Position
  aber nicht mehr. Das verhindert, dass der automatische 15-Sekunden-Abgleich (siehe oben, „Automatisches
  Nachbilden des Master-TP/SL") den gerade manuell gesetzten Wert innerhalb von Sekunden wieder überschreibt.
- Take-Profit und Stop-Loss können unabhängig voneinander gesetzt werden – ein leeres Feld lässt den
  jeweils bestehenden Wert unverändert.

### Trailing Stop-Loss

Über die Link-Einstellungen lässt sich ein **Trailing SL %** hinterlegen. Ist dieser Wert gesetzt, zieht der
Hintergrunddienst (derselbe 15-Sekunden-Abgleich wie beim übrigen TP/SL) das Stop-Loss laufend nach, sobald
sich der Kurs zugunsten der Position bewegt:

- Es wird laufend der beste seit Einstieg erreichte Preis gemerkt (bei Long der höchste, bei Short der
  niedrigste). Dieser Wert kann sich nur in die günstige Richtung bewegen – ein Kursrücksetzer verschiebt ihn
  nie zurück.
- Das Trailing-SL berechnet sich als **Trailing-SL-%-Abstand von diesem besten Preis** – nicht vom
  Einstiegspreis.
- Das tatsächlich gesetzte Stop-Loss ist immer der **strengere (schützendere)** Wert aus Trailing-SL und dem
  regulär nachgebildeten Master-TP/SL bzw. Standard-SL (siehe oben): Ist der Master-Wert enger, gilt weiterhin
  dieser; ist das Trailing-SL enger, gewinnt das Trailing-SL. Das Trailing-SL kann ein bestehendes SL also nur
  enger ziehen, niemals lockern.
- Konnte in einem Durchlauf kein aktueller Live-Preis abgerufen werden, wird das Trailing-SL für diesen
  Durchlauf übersprungen und beim nächsten erneut versucht – der zuletzt gesetzte Wert bleibt in der
  Zwischenzeit unverändert bestehen.
- Für Symbole im Soft-Stop- oder Pause-Modus wird auch die Trailing-SL-Pflege ausgesetzt (siehe Abschnitt 8).

**Trailing Take-Profit** existiert in der Detailansicht als Button, ist aber weiterhin **nicht umgesetzt** – er
ist bewusst deaktiviert und mit einem entsprechenden Hinweis versehen.

---

## 6. Regeln beim Schließen einer Position

### Erkennung

Eine Schließung (ganz oder teilweise) wird erkannt, sobald der Master eine reduzierende Order ausführt, oder
– als zusätzliches Sicherheitsnetz – wenn eine zuvor offene Master-Position beim nächsten Abgleich
verschwunden ist (z. B. bei Liquidation).

### Anteilige (teilweise) Schließung

Reduziert der Master eine Position nur teilweise, wird die Child-Position **proportional zum bisher
kopierten Anteil** reduziert – nicht proportional zum aktuellen Master-Factor-Soll, sondern zu dem Anteil, der
tatsächlich vom jeweiligen kopierten Trade gehalten wird. Das stellt sicher, dass sich der bisherige
Kopierstand korrekt abbaut, auch wenn er nicht exakt Master × Factor entspricht.

Schließt der Master eine Position **vollständig**, wird auf dem Child ebenfalls die gesamte zu diesem Trade
gehörende Menge geschlossen – unabhängig davon, ob zwischenzeitlich eine Abweichung vom Soll bestand.

Bei einer vollständigen Schließung wird zusätzlich das TP/SL der Position entfernt; bei einer Teilschließung
bleibt es für die verbleibende Restposition bestehen.

### Manuelles Schließen

Über den „Close"-Button auf der Positionsseite lässt sich eine Child-Position **jederzeit manuell und sofort**
schließen. **Das schließt ausschließlich die Position auf dem Child – niemals auf dem Master.** Das ist
bewusst so: Der Master wird von einer externen Quelle gesteuert, in die diese Anwendung nicht eingreift.

### Verwaiste Positionen (Master geschlossen, Child noch offen)

Sollte eine Position auf dem Child offen bleiben, obwohl der Master sie bereits geschlossen hat (z. B. durch
eine verpasste Meldung), wird das erkannt:

- Auf der Positionsseite erscheint sofort ein rotes Warnsymbol mit dem Hinweis, dass automatisch geschlossen
  wird, sobald die Position profitabel ist.
- Bestätigt sich der Zustand über **drei aufeinanderfolgende Prüfungen** (ca. 45 Sekunden), wird eine
  Benachrichtigung verschickt.
- **Automatisch geschlossen wird die verwaiste Position nur, wenn sie zum jeweiligen Prüfzeitpunkt im
  Gewinn steht.** Liegt sie im Verlust, bleibt sie offen und wird bei jeder weiteren Prüfung erneut
  angeschaut – sobald sie irgendwann ins Plus dreht, wird sie ohne erneute Benachrichtigung automatisch
  geschlossen.
- Für Symbole, die per Pause blockiert sind, greift diese automatische Schließung nicht (siehe Abschnitt 8).

---

## 7. Equity Guard (Verlustschutz)

Der Equity Guard ist ein optionaler, pro Link aktivierbarer Sicherheitsmechanismus, der den **gesamten
unrealisierten Verlust über alle offenen Positionen** des Child-Accounts überwacht (nicht pro Position
einzeln) und alle 30 Sekunden prüft.

Konfigurierbar sind zwei unabhängige Schwellen (mindestens eine davon muss gesetzt sein):

- **Maximaler Verlust in Prozent** des aktuellen Kontowerts.
- **Maximaler Verlust in USDT** (absoluter Betrag).

Wird eine der beiden Schwellen erreicht oder überschritten, löst der Schutz aus. Vorher gibt es Warnungen,
sobald sich der Verlust der Schwelle bis auf 10 % bzw. 5 % genähert hat (jeweils einmalig pro Annäherung).

**Bei Auslösung:**

1. **Alle** offenen Positionen des Child-Accounts werden sofort per Market-Order geschlossen.
2. Der Link wird auf **„Copying gestoppt"** gesetzt – keine neuen oder vergrößernden Trades mehr, bis der
   Nutzer den Link manuell wieder aktiviert („Reaktivieren"-Button). **Das geschieht nicht automatisch.**
3. Der Nutzer wird per E-Mail und/oder Telegram benachrichtigt.

Wichtig: Der Equity Guard greift nur bei **aktiven** Gruppen – bei pausierten Gruppen findet keine
Überwachung statt.

---

## 8. Pro-Symbol-Steuerung (Soft-Stop / Pause)

Für jedes Symbol lässt sich pro Link und pro Seite (Long/Short getrennt) das Kopieren gezielt einschränken.
Ein Button an jeder Positionszeile schaltet zwischen drei Zuständen um:

| Zustand | Neue/vergrößernde Trades | TP/SL-Pflege | Schließungen des Masters | Verwaiste-Position-Autoclose |
|---|---|---|---|---|
| **Aktiv** (normal) | werden kopiert | läuft normal | werden kopiert | möglich |
| **Soft-Stop** (gelb) | blockiert | ausgesetzt | **werden weiterhin kopiert** | möglich |
| **Pause** (rot, „Hardstop") | blockiert | ausgesetzt | **werden nicht kopiert** | ausgenommen, keine Warnung |

Kurz gesagt: **Soft-Stop** verhindert nur den Auf-/Ausbau einer Position, lässt aber ein Schließen durch den
Master weiterhin durch (sinnvoll, wenn man ein bestehendes Engagement auslaufen lassen, aber nicht weiter
vergrößern möchte). **Pause** friert das Symbol komplett ein – nichts wird mehr kopiert, auch keine
Schließung.

---

## 9. Weitere Einstellungen

### Gruppe pausieren / fortsetzen

Eine ganze Gruppe lässt sich pausieren. Solange sie pausiert ist:

- Es werden keinerlei Master-Ereignisse mehr verarbeitet – auch keine Schließungen oder TP/SL-Anpassungen.
- Der Hintergrundabgleich (Synchronisations-Prüfung, verwaiste Positionen, Equity Guard) läuft für diese
  Gruppe nicht.
- Bereits offene Child-Positionen bleiben unverändert bestehen; es wird nichts automatisch geschlossen.

Beim **Fortsetzen** wird die Verbindung zum Master innerhalb von rund 30 Sekunden neu aufgebaut. Was während
der Pause auf dem Master passiert ist, wird **nicht nachträglich abgespielt** – stattdessen erkennt der
nächste Abgleich eventuelle Abweichungen und markiert sie wie gewohnt als „Synchronisation erforderlich".

### Symbole auf der Child-Börse ausblenden

Der Umschalter „Nicht handelbare Coins ausblenden" ist eine reine Anzeige-Einstellung ohne Einfluss auf das
Kopieren selbst – er blendet in der Tabelle nur Positionen aus, deren Symbol auf der Child-Börse aktuell nicht
gehandelt werden kann (nicht gelistet oder Handel ausgesetzt). Solche Positionen sind zusätzlich mit einem
Info-Symbol markiert, und der Sync-Button ist für sie deaktiviert.

### Hebel (Leverage)

Ist eine **Hebel-Obergrenze** für den Link eingestellt, wird beim Eröffnen einer neuen Position auf dem Child
automatisch der Hebel des Masters übernommen – **maximal jedoch bis zur eingestellten Obergrenze**. Nutzt der
Master selbst einen niedrigeren Hebel, wird genau dieser übernommen. Ist keine Obergrenze eingestellt, wird
der Hebel des Child gar nicht angefasst (er bleibt bei dem, was zuletzt auf der Börse eingestellt war).

### Margin-Modus (Cross/Isolated)

Der Margin-Modus (Cross oder Isolated) wird **nicht** vom Master auf den Child übertragen – er wird auf dem
Dashboard nur zur Information angezeigt und muss bei Bedarf manuell auf der Börse selbst eingestellt werden.

### Hedge-Modus

Nutzt der Master gleichzeitig Long- und Short-Positionen im selben Symbol (Hedge-Modus), wird das
entsprechend nachgebildet. Läuft der Child-Account noch im klassischen One-Way-Modus und würde eine
gegensätzliche Position nötig sein, wird automatisch versucht, den Child in den Hedge-Modus umzuschalten;
gelingt das nicht, wird die Order abgelehnt, statt versehentlich eine bestehende Position auf der Gegenseite
zu vermischen.

---

## 10. Ausführungsdetails (Slippage, Retries)

Market-Orders werden standardmäßig mit einer Preistoleranz von 5 % ausgeführt (bei Börsen, die das
unterstützen, aktuell Bybit), um zu verhindern, dass die Börse die Order wegen einer zu strengen internen
Preisspanne ablehnt.

Schlägt eine **manuelle** Synchronisation dennoch wegen einer Preisspannen-Ablehnung der Börse fehl, bietet
die Oberfläche an, den Versuch mit einer größeren Toleranz (10 %) zu wiederholen – der Nutzer muss diesem
Wiederholungsversuch explizit zustimmen, da er zu einem ungünstigeren Preis führen kann.

Größere Nachkäufe/Synchronisationen, die die von der Börse erlaubte maximale Ordergröße übersteigen, werden
automatisch in mehrere aufeinanderfolgende Teilorders aufgeteilt.

---

## 11. Tägliches Trade-Limit

Pro Link wird gezählt, wie viele Trade-Versuche (inklusive abgelehnter) in den letzten 24 Stunden für diesen
Link erzeugt wurden. Wird ein konfiguriertes Limit überschritten, werden **neue/vergrößernde** Trades für
diesen Link vorübergehend blockiert, bis die Zahl in den rollierenden 24 Stunden wieder darunter liegt.
Schließungen und TP/SL-Pflege sind davon **nicht** betroffen. Das Limit ist eine reine Serverkonfiguration
(kein UI-Feld) und schützt vor einer außer Kontrolle geratenen Kopierschleife.

---

## 12. Historie & Journal

Jede Positionszeile besitzt einen „History"-Button, der eine detaillierte Verlaufsansicht öffnet: alle
Ereignisse, die zu genau dieser Position gehören – Kopierversuche, Ablehnungen mit Grund, manuelle
Synchronisationen, Schließungen, Fehler der Börse usw., jeweils mit Zeitstempel und, wo zutreffend, dem
verwendeten Preis bzw. der verwendeten Toleranz.

Die wichtigsten Ablehnungsgründe, die dort auftauchen können:

| Anzeige | Bedeutung |
|---|---|
| Symbol-Copying gestoppt | Dieses Symbol/diese Seite ist per Soft-Stop oder Pause blockiert |
| Manuelle Synchronisation erforderlich | Link ist out of sync, Modus „Manuell" – Sync-Button nötig |
| Wartet auf besseren Preis | Automatik-Modus: Preis noch nicht gut genug (bzw. außerhalb der Alterstoleranz) |
| Automatisch synchronisiert | Automatik-Modus hat erfolgreich nachgezogen |
| Tageslimit erreicht | Zu viele Trades in den letzten 24h für diesen Link |
| Mindest-Gewinnrate nicht erreicht | Master-TP zu nah/fehlt – force-copyable |
| Mindest-Gewinnbetrag nicht erreicht | erwarteter Gewinn zu gering – force-copyable |
| Max. SL-Risiko überschritten | Master-SL zu weit weg/fehlt – force-copyable |
| Mindestordergröße | Berechnete Menge zu klein für die Börse |
| Symbol nicht handelbar | Symbol auf Child-Börse nicht gelistet/nicht aktiv |
| Child-Account nicht im Hedge-Modus | Umschalten in den Hedge-Modus fehlgeschlagen |

Zusätzlich gibt es eine gruppenweite Journal-Ansicht mit Filtermöglichkeiten nach Zeitraum und Ereignistyp.

---

## 13. Benachrichtigungen

Je nach Profileinstellung (E-Mail und/oder Telegram) wird der Nutzer informiert bei:

- Schließung einer Position (mit Gewinn/Verlust in Betrag und Prozent) – per E-Mail und/oder Telegram, landet
  bei Telegram im per-Gruppe konfigurierten Themenbereich (siehe unten), sofern eingerichtet.
- Warnung/Auslösung des Equity Guards – per E-Mail und/oder Telegram, landet im persönlichen
  Telegram-„Alerts"-Themenbereich (falls eingerichtet), unabhängig von der einzelnen Gruppe.
- erkannten verwaisten Positionen – ebenfalls über den persönlichen „Alerts"-Themenbereich.

### Synchronisations-Ampel (Telegram)

Für jede Gruppe wird laufend ein gruppenweiter Status aus allen ihren Links ermittelt: **grün**, wenn alle
Links synchron sind, **gelb**, wenn mindestens ein Link out of sync ist, aber alle betroffenen Links im
Automatik-Modus laufen (wird von selbst wieder synchron), **rot**, wenn mindestens ein betroffener Link im
Modus „Manuell" läuft (Sync-Button nötig). Eine Telegram-Nachricht wird **nur bei einem tatsächlichen
Wechsel** dieser Ampel verschickt – also grün→gelb, gelb→rot und ebenso in die andere Richtung bei
Erholung (rot→gelb, gelb→grün) –, nicht bei jedem einzelnen abgelehnten Kopierversuch, solange sich am
Status selbst nichts ändert. Landet ebenfalls im persönlichen „Alerts"-Themenbereich.

### Telegram-Themenbereiche (Topics)

Sowohl das persönliche „Alerts"-Thema als auch das per-Gruppe „Telegram topic id"-Feld setzen voraus, dass
der hinterlegte Telegram-Chat eine **Supergruppe mit aktivierten Themen (Forum-Modus)** ist – in einem
gewöhnlichen privaten Chat mit dem Bot gibt es keine Themen, Nachrichten landen dann immer im Chat selbst.
Die Themen-ID ist außerdem eine von Telegram vergebene **Zahl**, nicht der Name des Themas – im Zweifel über
den „Discover"-Button im Gruppen-Dialog ermitteln lassen (dafür vorher einmal eine Nachricht in das
gewünschte Thema schreiben), statt sie von Hand einzutragen. Ein nicht-numerischer Wert wird beim Speichern
abgelehnt.

---

## 14. Schnellübersicht: einstellbar vs. automatisch

| Feature | Einstellbar? | Wo |
|---|---|---|
| Gruppenname, Master, Handelsmodus, Telegram-Thema | ja (Handelsmodus nur bei Anlage) | Gruppen-Dialog |
| Gruppe pausieren/fortsetzen | ja | Gruppenübersicht, Positionsseite |
| Factor, Copy-Regeln, Hebel-Obergrenze, Recovery-Modus, Equity Guard, Standard-TP/SL, aktiviert/Copying gestoppt | ja | Link-Dialog |
| Trailing-SL % | ja | Link-Dialog |
| Symbol Soft-Stop/Pause/Aktiv | ja | Button je Positionszeile |
| Nicht handelbare Coins ausblenden | ja | Positionsübersicht |
| Manueller Sync, manuelles Close, Force Copy, Slippage-Retry | ja (je Position, bei Bedarf) | Positionszeile |
| Symbol-Mapping bei abweichenden Coin-Namen | ja (pro Nutzer & Börse, gilt für alle Gruppen/Accounts dort) | Map-Button je Positionszeile |
| Link nach Equity-Guard-Auslösung reaktivieren | ja | Positionsseite / Link-Dialog |
| Synchronisations-Erkennung, verwaiste-Positionen-Erkennung/Autoclose, TP/SL-Pflege, Duplikatschutz, Tageslimit, Standard-Slippage, Alterstoleranz-Rampe | automatisch, nur per Serverkonfiguration änderbar | Hintergrunddienste |
| PnL-Anzeige gebührenbereinigt (Open/Close/Funding) | **geplant, noch nicht umgesetzt** | Positionsübersicht |
