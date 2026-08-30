# Signal-Trading – Benutzerhandbuch

Dieses Dokument beschreibt alle Regeln und Funktionen von **Signal-Trading** – dem zweiten großen
Ausführungsweg der App neben Copytrading. Es richtet sich an Nutzer der Anwendung, nicht an Entwickler, und
beschreibt ausschließlich den **aktuellen** Stand – vergangene Änderungen stehen in der
[Versionshistorie](/guide/Versionshistorie), Begriffe im [Glossar](/guide/Glossar).

**Der zentrale Unterschied zu Copytrading**: Copytrading spiegelt einen echten, live überwachten
Master-Börsenaccount. Signal-Trading hat **keinen** Master-Account – stattdessen liefert eine **Signalquelle**
(ein Telegram-Chat mit Text-Nachrichten, oder manuell von Hand eingegebene Signale) einzelne Handelsanweisungen
("Open BTCUSDT Long", "Close", "TP/SL anpassen", …), die dann auf einen oder mehrere Child-Accounts ausgeführt
werden. Ohne Master-Positionsgröße muss die Größe jeder Position anders bestimmt werden (siehe Abschnitt 3),
und ohne live beobachtbaren Master-Zustand gibt es auch keine automatische Wiederherstellung bei Abweichungen
(siehe Abschnitt 9) – beides wichtige praktische Unterschiede zu Copytrading.

Für die Einrichtung einer Telegram-Signalquelle selbst (Bot anlegen, Chat verbinden) und für die
Parse-Vorlagen, die Telegram-Nachrichten in Signale umwandeln, gibt es eigene, ausführliche Anleitungen im
Projekt-Repository: `TELEGRAM_SOURCE_SETUP.md` und `TELEGRAM_TEMPLATES.md` (technische Referenzdokumente, nicht
Teil dieser Hilfe-Übersicht). Dieses Dokument setzt darauf auf und beschreibt, was **danach** passiert – sobald
aus einer Nachricht (oder einer manuellen Eingabe) ein echtes Signal geworden ist.

## Inhalt

1. [Grundstruktur: Signalquellen, Gruppen und Links](#1-grundstruktur-signalquellen-gruppen-und-links)
2. [Was ist ein Signal?](#2-was-ist-ein-signal)
3. [Positionsgröße bestimmen](#3-positionsgröße-bestimmen)
4. [Regeln beim Öffnen einer Position](#4-regeln-beim-öffnen-einer-position)
5. [Take-Profit / Stop-Loss](#5-take-profit--stop-loss)
6. [Regeln beim Schließen einer Position](#6-regeln-beim-schließen-einer-position)
7. [Korrelation & mehrdeutige Signale](#7-korrelation--mehrdeutige-signale)
8. [Freigabe-Modus (Approval)](#8-freigabe-modus-approval)
9. [Synchronisations-Prüfung (Reconciliation)](#9-synchronisations-prüfung-reconciliation)
10. [Signal-Guard (Verlustschutz)](#10-signal-guard-verlustschutz)
11. [Panic-Button (Not-Aus)](#11-panic-button-not-aus)
12. [Duplikate & veraltete Signale](#12-duplikate--veraltete-signale)
13. [Manuelle Signal-Eingabe](#13-manuelle-signal-eingabe)
14. [Weitere Einstellungen](#14-weitere-einstellungen)
15. [Historie & Journal](#15-historie--journal)
16. [Bekannte Eigenheiten – bitte beachten](#16-bekannte-eigenheiten--bitte-beachten)

---

## 1. Grundstruktur: Signalquellen, Gruppen und Links

**Signalquelle** (`Config → Signal Sources`): entweder **Telegram** (ein Chat/Kanal, dessen Nachrichten per
Vorlage geparst werden – siehe die beiden oben verlinkten Dokumente) oder **Manual** (eine Quelle, in die
Signale nur von Hand über einen Dialog eingegeben werden, siehe Abschnitt 13).

![Signal-Gruppen-Übersicht](Signal-Trading-Benutzerhandbuch-images/groups-list.png)

**Signal-Gruppe**: verbindet genau **eine** Signalquelle mit einem oder mehreren Child-Accounts. Die Quelle
wird bei der Erstellung festgelegt und kann danach **nicht mehr geändert werden**. Wichtig, weil unintuitiv:
**eine Quelle kann mehrere Gruppen speisen** – ein einzelner Telegram-Kanal kann also gleichzeitig mehrere
unabhängige Gruppen mit unterschiedlichen Children und unterschiedlichem Risiko versorgen. Umgekehrt kann eine
Gruppe aber immer nur an genau einer Quelle hängen; um zwei Kanäle zu kombinieren, sind zwei Gruppen nötig.

**Positionsmodus der Gruppe** (Hedge / One-Way) – eine reine Korrelations-Einstellung, **keine
Börsen-Einstellung**. Anders als der Handelsmodus (Spot/Futures) einer Copytrading-Gruppe lässt er sich im
Gruppen-Dialog **jederzeit nachträglich ändern** – wirkt sich dann sofort auf die Zuordnung künftiger Signale
aus, bereits offene Positionen bleiben unangetastet:
- **Hedge** (Standard): Long und Short desselben Symbols können gleichzeitig offen sein. Ein Close-Signal ohne
  eindeutige Seitenangabe kann dadurch nie sicher zugeordnet werden.
- **One-Way**: Es wird angenommen, dass die Quelle pro Symbol nie mehr als eine Position gleichzeitig offen
  hat – ein Close-Signal ohne Seitenangabe wird dann allein über das Symbol zugeordnet.

**Signal-Link**: verbindet die Gruppe mit genau einem Child-Account. Pro Link einstellbar (Link-Dialog):

| Einstellung | Bedeutung |
|---|---|
| Aktiviert | Deaktivierter Link wird komplett übersprungen – auch für Close/TP-SL-Signale |
| Größenmodus + Wert | Siehe Abschnitt 3 |
| Order-Typ | Market (Standard) oder Limit |
| Hebel-Modus + Wert | Keiner / Fest / Obergrenze, siehe Abschnitt 14 |
| Max. SL-Distanz % | Ablehnungsschwelle, siehe Abschnitt 4 |
| Tägliches Open-Limit | Rollierende 24h-Obergrenze für neue Opens, siehe Abschnitt 4 |
| Freigabe erforderlich | Siehe Abschnitt 8 |
| Opening gestoppt | Wird automatisch gesetzt (Tageslimit, Signal-Guard); Reaktivierung nur manuell |
| Signal-Guard | Verlustschutz, siehe Abschnitt 10 |

Die **Symbol-Blockliste** (pro Symbol+Seite sperrbar, wie bei Copytrading) ist **kein Feld im Link-Dialog
selbst**, sondern ein eigener Dialog, über einen separaten Button je Link erreichbar.

Die Gruppen-Detailseite zeigt Child-Links, offene Freigaben (Abschnitt 8), mehrdeutige Zuordnungen (Abschnitt 7)
und den Signal-Feed (Abschnitt 15) untereinander:

![Gruppen-Detailseite mit Child-Links, Pending Approvals, Ambiguous Correlations und Signal-Feed](Signal-Trading-Benutzerhandbuch-images/group-detail.png)

**Fehlt gegenüber Copytrading**: es gibt **keinen Factor** (keine Master-Menge, die multipliziert werden
könnte), **keine Hebel-Übernahme vom Master**, **keine Standard-TP/SL-Prozentwerte** und **kein Trailing
Stop-Loss** – Letzteres ist in Signal-Trading nicht einmal als (funktionsloses) Feld vorhanden, anders als bei
Copytrading.

---

## 2. Was ist ein Signal?

Ein Signal hat immer eine von vier **Aktionen**: **Open** (Position eröffnen), **Close** (vollständig
schließen), **PartialClose** (teilweise schließen) oder **ModifyTpSl** (TP/SL einer offenen Position ändern).

Egal ob es aus einer geparsten Telegram-Nachricht oder einer manuellen Eingabe stammt: Ein Signal enthält
optional Symbol, Seite (Long/Short), Einstiegspreis, TP-Preis, SL-Preis, Hebel und eine Mengenangabe, sowie bei
Close/Modify ggf. einen Verweis auf das ursprüngliche Open-Signal (aus einer Telegram-Reply oder dem
`{ref}`-Platzhalter – siehe TELEGRAM_TEMPLATES.md Abschnitt 7).

**Ablauf**: Jedes Signal wird zunächst gruppenübergreifend auf **Doppelverarbeitung** geprüft (Abschnitt 12),
dann protokolliert und an **jede Gruppe**, die an der jeweiligen Quelle hängt, weitergereicht. Innerhalb einer
Gruppe wird es **strikt der Reihe nach** verarbeitet (kein Signal überholt ein anderes):

1. **Korrelation**: passt das Signal zu einer bereits offenen Position dieser Gruppe, oder ist es ein
   eigenständiges Open? (Details in Abschnitt 7)
2. Bei **Open**: fehlen Symbol oder Seite, wird abgelehnt. Sonst wird eine neue, gruppenweite Position
   angelegt (unabhängig vom jeweiligen Child).
3. Bei **Close, das eindeutig zugeordnet werden konnte**: die gruppenweite Position wird sofort als
   geschlossen markiert – unabhängig davon, ob die Ausführung auf jedem einzelnen Child am Ende tatsächlich
   gelingt.
4. **Mehrdeutig** → siehe Abschnitt 7.
5. **Kein Treffer** → das Signal verpufft folgenlos (nur ein Info-Journal-Eintrag).
6. Erst danach wird das Signal **an jeden aktivierten Link der Gruppe einzeln weitergereicht** – jeder Child
   führt es unabhängig für sich aus (eigene Positionsgröße, eigene Regeln, eigener Erfolg/Misserfolg).

---

## 3. Positionsgröße bestimmen

Da es keine Master-Menge gibt, bestimmt **der Link selbst**, wie groß eine neue Position wird – über den
**Größenmodus**:

- **Fester Betrag** (Fixed Notional): immer derselbe Betrag in USDT, unabhängig vom Signal. Die im Signal
  enthaltene Mengenangabe wird komplett ignoriert.
- **% vom Kontostand** (Equity Percent): ein fester Prozentsatz des **aktuellen Child-Kontostands**, live zum
  Zeitpunkt der Ausführung ermittelt. Auch hier spielt die Mengenangabe des Signals keine Rolle.
- **Aus dem Signal** (From Signal): die Menge kommt aus dem Signal selbst –
  - eine absolute Stückzahl wird direkt übernommen,
  - eine Prozentangabe (z. B. der `{qtyPercent}`-Platzhalter aus einer Telegram-Vorlage) wird als **Prozent
    vom Child-Kontostand** interpretiert (nicht vom Konto der Signalquelle, da dieses ja nicht existiert).
  - **Enthält das Signal gar keine Mengenangabe, wird die Position abgelehnt** (`NoQty`) – das ist bei diesem
    Modus die einzige mögliche Fehlerquelle rein wegen der Menge.

Es gibt **keine zusätzliche Obergrenze** für eine vom Signal vorgegebene Menge – ein Link im Modus „Aus dem
Signal" übernimmt buchstäblich, was das Signal vorgibt (begrenzt nur durch die übrigen Regeln wie
Mindestordergröße). Ansonsten gilt dieselbe Rundung/Mindestordergrößen-Prüfung wie bei Copytrading (Runden auf
die Schrittgröße der Börse, Ablehnung bei zu kleiner Stückzahl oder zu geringem Ordervolumen, oder wenn das
Symbol auf dem Child nicht handelbar ist – all das erscheint als Ablehnungsgrund **„Mindestordergröße"**).

**Referenzpreis**: Bei Order-Typ „Market" wird immer der aktuelle Live-Preis verwendet (nie der Preis aus dem
Signal). Bei „Limit" wird der Einstiegspreis aus dem Signal verwendet, falls vorhanden, sonst ebenfalls der
Live-Preis.

---

## 4. Regeln beim Öffnen einer Position

Bevor ein Open-Signal tatsächlich zu einer Order auf dem Child führt, durchläuft es mehrere Prüfungen – die
erste zutreffende verhindert das Öffnen:

1. **Link deaktiviert** – nichts passiert.
2. **Duplikat**: für diese Position existiert auf diesem Link bereits ein Trade – abgelehnt, der bestehende
   Trade bleibt unangetastet.
3. **„Opening gestoppt"** (automatisch gesetzt nach Tageslimit oder Signal-Guard-Auslösung) – abgelehnt.
4. **Symbol blockiert** (Blockliste für dieses Symbol/diese Seite) – abgelehnt.
5. **Tägliches Open-Limit erreicht**: Gezählt werden **alle** Trade-Versuche der letzten 24 Stunden für diesen
   Link, unabhängig vom Ergebnis. Bei Überschreitung wird nicht nur dieser eine Trade abgelehnt, sondern der
   Link **zusätzlich automatisch auf „Opening gestoppt" gesetzt** – ein Reaktivieren ist nur manuell im
   Link-Dialog möglich, es gibt kein automatisches Zurücksetzen am nächsten Tag.
6. **Freigabe erforderlich?** Falls ja, wird hier angehalten und auf eine manuelle Entscheidung gewartet
   (Abschnitt 8) – alle folgenden Prüfungen laufen erst bei der tatsächlichen Ausführung nach Freigabe.
7. Child-Account nicht auffindbar – Fehler.
8. **Hedge-Modus-Konflikt**: Läuft der Child im One-Way-Modus und hält bereits die Gegenseite desselben
   Symbols, wird versucht, in den Hedge-Modus umzuschalten; gelingt das nicht, wird abgelehnt.
9. Kein brauchbarer Referenzpreis ermittelbar – Fehler.
10. **Max. SL-Distanz** (falls konfiguriert): Enthält das Signal **kein** Stop-Loss, wird abgelehnt. Ist das
    SL weiter vom Einstieg entfernt als der eingestellte Prozentwert, wird ebenfalls abgelehnt. **Anders als
    bei Copytrading gibt es hier keine „Kappung" auf ein erlaubtes Maximum – die ganze Position wird komplett
    verworfen, statt mit engerem SL geöffnet zu werden.**
11. Positionsgröße nicht bestimmbar (siehe Abschnitt 3) – abgelehnt.
12. Mindestordergröße nicht erreicht / Symbol nicht handelbar – abgelehnt.
13. Hebel wird angewendet (Abschnitt 14), dann die Order platziert.

Reicht das Guthaben nicht aus oder lehnt die Börse aus einem anderen Grund ab, gibt es **keine vorherige
Prüfung** – die Position landet mit dem Fehlercode der Börse im Status „Error".

**Kein Force-Copy-Äquivalent**: anders als bei Copytrading lässt sich eine abgelehnte Position hier nicht
nachträglich erzwingen. Einzige Möglichkeit: ein neues manuelles Signal senden (Abschnitt 13), oder direkt auf
der Börse selbst handeln.

**Bemerkenswerte Randfälle**: Wird die tatsächliche Ausführung der Eröffnungsorder nicht innerhalb weniger
Sekunden bestätigt (z. B. bei einer sehr trägen Börsenantwort), bleibt der Trade dennoch im Status „aktiv"
(„Copied") stehen – **allerdings ohne Einstiegspreis, und dadurch ohne jedes TP/SL** (siehe Abschnitt 5). Bei
einer Limit-Order, die nie füllt, passiert dasselbe – im Gegensatz zu Copytrading gibt es hier **keine
automatische Nachverfolgung/Eskalation** einer offenen Limit-Order.

---

## 5. Take-Profit / Stop-Loss

**Kein prozentuales Nachbilden wie bei Copytrading.** TP und SL werden **exakt in der Höhe übernommen, die im
Signal selbst steht** – es gibt keinen Master-Einstieg, zu dem ein Verhältnis gebildet werden könnte.

- Enthält das Open-Signal ein TP und/oder SL, wird es direkt nach der Eröffnung (auf die Preisschrittgröße
  der Börse gerundet) als positionsgebundenes TP/SL gesetzt.
- **Es gibt keinen Standard-TP/SL-Prozentsatz als Rückfalloption** – enthält das Signal kein TP/SL, bleibt die
  Position komplett ohne, bis ein späteres ModifyTpSl-Signal eines setzt.
- **Kein Trailing Stop-Loss** – weder als aktives Feature noch als (funktionsloses) Einstellungsfeld
  vorhanden.
- Schlägt das Setzen von TP/SL auf der Börse fehl, wird das aktuell **nur intern protokolliert, nicht im
  sichtbaren Journal und ohne Benachrichtigung** – die Position bleibt dann unbemerkt ungeschützt offen. Bitte
  bei Auffälligkeiten (Position ohne sichtbares TP/SL auf der Börse) manuell nachsehen.

**ModifyTpSl-Signal**: ändert TP und/oder SL einer bereits offenen Position. Es **kann nur setzen oder
überschreiben, niemals ein bestehendes TP/SL entfernen** – enthält das Modify-Signal z. B. nur ein neues TP,
bleibt ein zuvor gesetztes SL unverändert bestehen. Die Zuordnung zur richtigen offenen Position folgt
denselben Regeln wie bei Close-Signalen (Abschnitt 7).

**Max. SL-Distanz** wirkt hier ausschließlich als Öffnungs-Filter (Abschnitt 4, Punkt 10) – es gibt keine
laufende Obergrenze, die ein späteres, zu weit entferntes SL automatisch einfangen würde.

---

## 6. Regeln beim Schließen einer Position

### Vollständiges Schließen

Sobald ein Close-Signal eindeutig einer offenen Position zugeordnet wurde (Abschnitt 7), wird auf jedem
aktivierten Link mit einer offenen Position dazu:

1. Vorhandenes TP/SL bestmöglich storniert.
2. Eine Reduce-Only-Market-Order über die volle beim jeweiligen Link hinterlegte Menge platziert.
3. Schlägt die Order fehl, wird geprüft, ob der Child auf der Börse ohnehin schon flach ist – falls ja, wird
   trotzdem als geschlossen verbucht; falls nein, bleibt der Trade offen für einen späteren erneuten Versuch
   (es gibt aktuell keinen automatischen Retry-Mechanismus dafür).
4. Bei erfolgreichem Schließen: realisierter Gewinn/Verlust wird berechnet, eine Schließen-Benachrichtigung
   verschickt (wie bei Copytrading).

### Teilweises Schließen

Ein PartialClose-Signal **muss eine Prozentangabe (>0 bis 100) enthalten** – eine absolute Stückzahl wird hier
bewusst nicht unterstützt, da ohne Master-Referenzmenge nicht sicher interpretierbar wäre, was gemeint ist.
Ergibt der Prozentsatz gerundet die komplette (oder mehr als die) verbleibende Menge, wird automatisch zu
einer vollständigen Schließung eskaliert. TP/SL bleiben bei einer Teilschließung für die Restposition
unverändert bestehen.

### Wie ein „echtes" Schließen sonst noch erkannt wird

Es gibt **keine laufende Überwachung**, die von sich aus erkennt, dass die Signalquelle eine Position
eigentlich beendet haben wollte, ohne ein explizites Close-Signal zu senden (anders wäre das bei Copytrading
über den Live-Abgleich mit dem Master möglich). Verschwindet eine Position auf der Börse aus anderen Gründen
(z. B. Liquidation), wird das nur über die Synchronisations-Prüfung (Abschnitt 9) als reine Buchungskorrektur
nachvollzogen – ohne Order, ohne Benachrichtigung außer dem Journal-Eintrag.

---

## 7. Korrelation & mehrdeutige Signale

Jedes Close-, PartialClose- oder ModifyTpSl-Signal muss zunächst der **richtigen** offenen Position zugeordnet
werden. Reihenfolge:

1. **Ein expliziter Bezug gewinnt immer** – entweder eine native Telegram-Reply auf die ursprüngliche
   Open-Nachricht, oder der `{ref}`-Platzhalter im Text (native Reply hat Vorrang vor `{ref}`, falls beides
   vorhanden wäre). Verweist der Bezug auf eine Position, die gar nicht (mehr) offen ist, gilt das Signal als
   **„kein Treffer"** – es wird **nicht** versucht, stattdessen irgendetwas anderes zu erraten.
2. **Ohne expliziten Bezug**: Zuordnung über Symbol (und in einer Hedge-Gruppe zusätzlich über die Seite).
   - Genau eine passende offene Position → eindeutig zugeordnet.
   - Keine passende Position → „kein Treffer", das Signal verpufft.
   - **Zwei oder mehr passende Positionen → mehrdeutig.** Es wird **niemals geraten** (auch nicht z. B. „die
     zuletzt eröffnete nehmen") – das Signal wird angehalten.

### Was bei Mehrdeutigkeit passiert

- Hat **kein** aktivierter Link der Gruppe den Freigabe-Modus aktiviert: nur ein Warnhinweis im Journal mit
  der Liste der infrage kommenden Positionen – das Signal wird sonst nicht weiterverfolgt.
- Hat **mindestens ein** aktivierter Link den Freigabe-Modus aktiviert: das Signal erscheint auf der
  Gruppenseite unter **„Ambiguous correlations"** mit einer Auswahl der Kandidaten. Eine Auflösung (Resolve)
  führt das Signal danach gegen **alle** aktivierten Links der Gruppe aus (nicht nur die mit Freigabe-Modus) –
  eine Ablehnung (Reject) verwirft es dauerhaft, ohne etwas zu verändern. Unbeantwortet läuft der Eintrag nach
  der konfigurierten Frist automatisch als abgelaufen ab (Standard 15 Minuten, siehe Abschnitt 8).

---

## 8. Freigabe-Modus (Approval)

Der Schalter „Freigabe erforderlich" pro Link hat **zwei unterschiedliche Auswirkungen**:

**a) Öffnungen dieses Links werden angehalten.** Statt sofort auszuführen, entsteht ein offener
Freigabe-Eintrag; erst nach manueller Bestätigung wird die Eröffnung tatsächlich ausgeführt – **mit zu diesem
späteren Zeitpunkt neu ermitteltem Preis und neu berechneter Positionsgröße**, nicht mit dem Stand zum
Zeitpunkt des Signals. **Nur Öffnungen sind betroffen** – Close, Teilschließung und TP/SL-Änderungen laufen
für diesen Link immer sofort, unabhängig von dieser Einstellung.

**b) Schaltet zusätzlich die Möglichkeit frei, mehrdeutige Korrelationen manuell aufzulösen** (siehe
Abschnitt 7) – gruppenweit, sobald mindestens ein Link diesen Modus aktiviert hat.

Beide Arten von Freigabe-Einträgen (Öffnung wartet auf Freigabe / mehrdeutige Zuordnung wartet auf Auflösung)
laufen nach einer Frist automatisch ab – Standardwert **15 Minuten**. Nach Ablauf wird die Öffnung als
abgelehnt verbucht bzw. die mehrdeutige Zuordnung verworfen, ohne dass irgendetwas ausgeführt wird. Beide
Listen (offene Freigaben, offene mehrdeutige Zuordnungen) sind auf der Gruppenseite einsehbar, mit
Freigeben/Ablehnen- bzw. Auswählen/Ablehnen-Buttons.

---

## 9. Synchronisations-Prüfung (Reconciliation)

Ein Hintergrunddienst prüft alle 15 Sekunden jede offene Position gegen die tatsächliche Lage auf der Börse.

**Wichtig – anders als bei Copytrading:**

- **Es wird nur geprüft, ob TP/SL noch stimmen und ob die Position überhaupt noch existiert – die Menge wird
  nicht verglichen.** Eine abweichende Positionsgröße wird von dieser Prüfung nicht erkannt.
- **Es gibt keine automatische Korrektur.** Weder wird TP/SL nachgezogen noch eine Position neu eröffnet oder
  angepasst – es wird ausschließlich markiert.
- **Es gibt keinen Wiederherstellungs-Modus (Manuell/Automatisch) und keinen „Sync"-Button** wie bei
  Copytrading – dafür fehlt schlicht die Grundlage (keine Master-Referenzmenge).

Eine Abweichung bei TP/SL (Toleranz: 0,1 %) markiert den Link intern als „Synchronisation erforderlich" – das
ist aber **nirgends direkt in der Oberfläche als Feld sichtbar**, sondern äußert sich nur über:
- den **Status-Punkt** je Positionszeile auf der Positionsseite: grün = in Ordnung, rot = TP/SL weicht ab
  (manuelle Prüfung nötig), orange = die Position existiert auf der Börse gar nicht mehr – wurde als reine
  Buchung geschlossen, ohne dass eine Order ausgeführt wurde.
- einen entsprechenden Journal-Eintrag (bei Abweichung als Warnung, dadurch auch per Telegram gespiegelt,
  sofern eingerichtet).

---

## 10. Signal-Guard (Verlustschutz)

Funktioniert im Prinzip **identisch zum Equity Guard bei Copytrading** – pro Link aktivierbar, prüft alle
30 Sekunden den **gesamten unrealisierten Verlust über alle offenen Positionen des Child-Accounts** (nicht nur
die über Signal-Trading eröffneten).

- Zwei konfigurierbare Schwellen (Prozent des Kontostands und/oder absoluter USDT-Betrag), Warnungen bei
  Annäherung auf 10 %/5 %.
- **Bei Auslösung**: alle offenen Positionen des Child-Accounts werden sofort per Market-Order geschlossen,
  der Link wird auf „Opening gestoppt" gesetzt (kein automatisches Zurücksetzen – nur manuell im Link-Dialog),
  der Nutzer wird benachrichtigt.
- Greift nur bei **aktiven** Gruppen.
- Der Guard schließt direkt auf der Börse, ohne die normale Signal-Ausführungslogik zu durchlaufen – die
  zugehörigen Positions-Datensätze werden erst bei der nächsten Synchronisations-Prüfung als geschlossen
  nachgezogen (der Status-Punkt kann dadurch kurzzeitig noch „offen" bzw. orange anzeigen, bevor sich das
  aktualisiert).

---

## 11. Panic-Button (Not-Aus)

Auf der Gruppenseite gibt es einen roten **„Panic"**-Button für den kompletten Sofort-Stopp einer Gruppe, nach
Bestätigung eines Warnhinweises. Er tut Folgendes:

1. Schließt **jede** aktuell offene Position **jedes** Links dieser Gruppe (regulär über die normale
   Schließen-Logik, inklusive Journal-Eintrag und Benachrichtigung – kein stiller Notfall-Bypass).
2. Markiert alle betroffenen Positionen als geschlossen.
3. **Pausiert die ganze Gruppe.**
4. **Deaktiviert jeden einzelnen Link der Gruppe.**

**Wichtige Konsequenz**: weil dabei jeder Link deaktiviert wird, lässt sich eine Position, die beim Panic
ausnahmsweise nicht erfolgreich geschlossen werden konnte, danach **auch nicht mehr über den normalen
„Close"-Button** schließen (deaktivierte Links werden dort ebenfalls übersprungen) – in diesem Fall entweder
direkt auf der Börse schließen, oder zuerst den betroffenen Link im Link-Dialog wieder aktivieren. Um nach
einem Panic normal weiterzumachen, müssen also **sowohl die Gruppe fortgesetzt als auch jeder Link einzeln
wieder aktiviert** werden – beides passiert nicht automatisch.

---

## 12. Duplikate & veraltete Signale

**Duplikate**: Jede eingehende Nachricht/jedes Signal hat eine eindeutige Quellen-Referenz. Kommt exakt
dieselbe Referenz ein zweites Mal (z. B. weil Telegram nach einem Neustart alte Nachrichten erneut zustellt),
wird sie **stillschweigend verworfen**, bevor sie überhaupt in die eigentliche Verarbeitung gelangt – das
verhindert doppelte Ausführung zuverlässig. Für manuelle Signale ist das praktisch irrelevant, da jede manuelle
Eingabe eine neue, einmalige Referenz bekommt und daher **nie** als Duplikat erkannt wird, selbst wenn
inhaltlich identisch nochmal gesendet wird.

**Veraltete Signale**: Betrifft **ausschließlich Telegram-Quellen**. Ist eine Telegram-Nachricht älter als das
in der Quelle eingestellte Frische-Fenster (Standard 10 Minuten, siehe TELEGRAM_SOURCE_SETUP.md), wird sie nie
geparst oder ausgeführt, sondern nur protokolliert. **Für manuell eingegebene Signale gibt es keine
Frische-Prüfung** – ein manuelles Signal wird immer sofort ausgeführt, unabhängig vom Zeitpunkt.

Eine in Telegram **nachträglich bearbeitete** Nachricht wird nie automatisch neu ausgeführt – sie erscheint
nur informativ im Signal-Feed.

---

## 13. Manuelle Signal-Eingabe

Zwei Wege:

- **Config → Signal Sources**: bei einer Quelle vom Typ „Manual" gibt es einen **„Send Signal"**-Button, der
  einen Dialog mit allen Signal-Feldern öffnet (Aktion, Symbol, Seite, Referenz, Einstiegspreis, TP, SL,
  Mengenmodus + Wert).
- **Im Signal-Feed**: bei einer nicht erkannten Telegram-Nachricht („Unparsed") gibt es den Button **„Take
  over as manual signal"** – öffnet denselben Dialog mit dem Original-Text als Referenz zum Abschreiben (keine
  automatische Übernahme der Werte).

Sobald ein manuelles Signal gesendet wurde, durchläuft es **exakt dieselbe Pipeline** wie ein aus Telegram
geparstes Signal – gleiche Korrelation, gleiche Größenbestimmung, gleicher Freigabe-Mechanismus, gleiches
Journal. Der einzige Unterschied liegt vor der Verarbeitung: keine Frische-Prüfung, nie ein Duplikat, und ein
Bezug auf ein früheres Signal kann nur über das Referenz-Textfeld angegeben werden (es gibt keine
„Reply"-Entsprechung außerhalb von Telegram). Auch ein manuelles Signal geht immer an die **Quelle** – landet
also bei **jeder** Gruppe, die an dieser Manual-Quelle hängt.

---

## 14. Weitere Einstellungen

### Hebel

Pro Link einstellbar:
- **Keiner** (Standard): der Hebel des Child-Accounts wird nie angefasst.
- **Fest**: immer derselbe eingestellte Hebel, unabhängig vom Signal.
- **Obergrenze**: `min(Hebel aus dem Signal, eingestellte Obergrenze)`. **Enthält das Signal gar keinen
  Hebel, wird die Obergrenze selbst als Hebel verwendet** (nicht der zuvor auf dem Child eingestellte Wert).

Ein Fehlschlag beim Setzen des Hebels blockiert die Position nicht – sie wird trotzdem mit dem zuvor aktiven
Hebel des Child-Accounts eröffnet, nur mit einem Warnhinweis im Journal.

### Order-Typ

**Market** (Standard) ignoriert einen im Signal enthaltenen Einstiegspreis komplett und handelt sofort zum
Live-Preis. **Limit** platziert eine Limit-Order zum Signal-Preis (oder zum Live-Preis, falls das Signal
keinen enthält). Für eine Limit-Order, die nie füllt, gibt es **keine automatische Nachverfolgung** – anders
als bei Copytrading wird sie weder storniert noch zu einer Market-Order eskaliert.

### Hedge-/One-Way-Modus des Child

Getrennt vom „Positionsmodus" der Gruppe (der ist reine Korrelations-Logik, siehe Abschnitt 1) zu verstehen:
hier geht es um den tatsächlichen Modus auf der Börse. Läuft der Child im One-Way-Modus und würde eine
Gegenposition nötig, wird automatisch versucht, in den Hedge-Modus umzuschalten; scheitert das, wird
abgelehnt statt eine bestehende Position zu vermischen.

### Was Signal-Trading nicht anfasst

Der **Margin-Modus** (Cross/Isolated) wird nirgends gesetzt oder ausgelesen. Signal-Trading geht außerdem
grundsätzlich von **USDT-Perpetual-Futures** aus – andere Handelsarten sind hier nicht vorgesehen.

---

## 15. Historie & Journal

Anders als bei Copytrading gibt es **keine eigene History-Ansicht pro einzelner Position** – stattdessen:

- **Signal-Feed** (Gruppenseite): zeigt jedes je empfangene Signal, filterbar nach Symbol, Ebene und Zeitraum,
  mit aufklappbaren Details (u. a. dem rohen Original-Text bei Telegram-Nachrichten).
- **P&L-Tab** und **Orderhistory-Tab** auf der Positionsseite: wie bei Copytrading, mit Spalten für Status,
  Symbol/Seite, Menge, Wert, Gewinn (absolut/prozentual), Fees, Slippage und Ablehnungsgrund.

Die wichtigsten Ablehnungsgründe. **Hinweis:** Der Code erscheint in der Anwendung wörtlich so (unübersetzt,
in dieser Schreibweise) – die Bedeutungs-Spalte ist die Erklärung dazu, kein zweiter Anzeigetext:

| Code | Bedeutung |
|---|---|
| SymbolCopyingStopped | Symbol/Seite ist blockiert |
| MinOrderSize | Menge zu klein, oder Symbol auf dem Child nicht handelbar |
| NoQty | Größenmodus „Aus dem Signal", aber das Signal enthält keine Mengenangabe |
| NoChildAccount | Der hinterlegte Child-API-Key ist nicht auffindbar |
| DuplicateSignal | Für diese Position existiert auf diesem Link bereits ein Trade |
| NoReferencePrice | Kein brauchbarer Live- oder Signal-Preis ermittelbar |
| OrderPlacementFailed | Die Börse hat die Order abgelehnt – meist erscheint stattdessen direkt deren eigener Fehlercode |
| NoOpenPosition | Ein Close/Modify-Signal fand keinen passenden offenen Trade auf diesem Link |
| AmbiguousQtySpec | Teilschließung ohne gültige Prozentangabe |
| ChildAccountNotInHedgeMode | Umschalten in den Hedge-Modus fehlgeschlagen |
| OpeningStopped | Tageslimit bereits erreicht oder Signal-Guard bereits ausgelöst |
| DailyLimit | Dieses Signal hat das Tageslimit gerade überschritten (setzt zusätzlich OpeningStopped) |
| MaxSlExceeded | SL im Signal zu weit vom Einstieg entfernt |
| NoSlDefined | Max. SL-Distanz ist konfiguriert, Signal enthält aber gar kein SL |
| ApprovalRejected | Manuell abgelehnt |
| ApprovalExpired | Die Freigabe-Frist ist ungenutzt verstrichen |

---

## 16. Bekannte Eigenheiten – bitte beachten

Ein paar Verhaltensweisen, die auf den ersten Blick überraschen können:

- **Eine pausierte Gruppe ignoriert nicht nur neue Opens, sondern auch eingehende Close- und
  TP/SL-Änderungssignale.** Eine bereits offene Position lässt sich während der Pause nur über den manuellen
  „Close"-Button auf der Positionsseite schließen, nicht über ein eingehendes Signal.
- **Der Panic-Button deaktiviert dabei jeden Link der Gruppe** – siehe Abschnitt 11 für die Konsequenz beim
  Wiederanlaufen.
- **Eine Gruppe löschen prüft nicht, ob noch offene Positionen bestehen.** Diese laufen auf der Börse
  unverändert weiter, ohne dass die App sie danach noch beobachtet.
- **Die Synchronisations-Prüfung vergleicht nur TP/SL und Existenz der Position – nie die Menge.** Eine
  abweichende Positionsgröße fällt nicht automatisch auf.
- **Bestätigt sich die Ausführung einer Eröffnung nicht schnell genug (sehr seltene Randfälle), bleibt die
  Position ohne jedes TP/SL** – es gibt in diesem Fall keinen automatischen Nachversuch.
- **Ein Fehlschlag beim Setzen von TP/SL wird aktuell nicht im Journal sichtbar gemacht und löst keine
  Benachrichtigung aus** – bei Verdacht bitte die Position direkt auf der Börse prüfen.
