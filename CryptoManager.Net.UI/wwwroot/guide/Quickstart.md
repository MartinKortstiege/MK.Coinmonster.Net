# Schnellstart

Eine Anleitung für neue Nutzer: von der Registrierung bis zum ersten funktionierenden Copytrading-Setup, plus
ein Rundgang durch die Sicherheitsfunktionen (Equityguard, Standard-TP/SL, Stop-Copying), die nach dem
ursprünglichen Release hinzugekommen sind.

## 1. Registrieren

Gehe zu `/register` und lege ein Konto mit E-Mail und Passwort an.

![Registrierungsformular](Quickstart-images/01-register.png)

Nach dem Absenden bist du automatisch eingeloggt. Falls auf deiner Instanz die E-Mail-Bestätigung aktiviert
ist, prüfe dein Postfach auf einen Bestätigungslink, bevor du fortfährst – ist sie deaktiviert (z. B. bei
einer lokalen Runtime-/Dev-Instanz, oder solange ein E-Mail-Versanddienst noch geprüft wird), kannst du die
Anwendung sofort nutzen.

## 2. Einen API-Key hinzufügen

Jedes Copytrading-Setup braucht mindestens zwei Börsen-API-Keys: einen für den **Master**-Account (dessen
Trades kopiert werden) und einen für jeden **Child**-Account (der sie kopiert). Gehe in der Seitenleiste zu
**Configuration** – dort startest du mit einer leeren Liste.

![API-Keys-Seite](Quickstart-images/02-config-empty.png)

Klicke auf den **+**-Button oben rechts, um einen Key hinzuzufügen. Der Dialog fragt ab:

- **Name**: irgendein einprägsamer Name – darüber wählst du später die Accounts aus, nicht über den rohen
  Key.
- **Exchange** / **Environment**: wähle deine Börse und ob es sich um einen Live- oder
  Demo-/Testnet-Account handelt.
- **API Key** / **API Secret** / **Passphrase**: aus der API-Verwaltung deiner Börse. Für Copytrading braucht
  der Key Trading-Berechtigungen (nicht nur Lesezugriff) auf der jeweiligen Seite (Master oder Child), die er
  vertritt.
- Mit **VALIDATE** wird der Key gegen die Börse geprüft, bevor du speicherst.

Wiederhole das für jeden Account, den du nutzen möchtest – mindestens einen Master und einen Child.

## 3. Deine erste Copy Group erstellen

Eine **Copy Group** verbindet einen Master-Account mit einem Trading-Modus (Spot oder Futures); **Copy
Links** darin verbinden diesen Master dann mit einem oder mehreren Child-Accounts. Gehe in der Seitenleiste
zu **Copytrading**.

![Copy-Groups-Seite](Quickstart-images/04-copytrading-empty.png)

Klicke auf **+** oben rechts, um eine Gruppe zu erstellen. Der Dialog fragt ab:

- **Name**: eine beliebige Bezeichnung für diese Master-/Modus-Kombination.
- **Master account**: der API-Key, dessen Trades kopiert werden (hier erscheinen nur Accounts, die in
  Schritt 2 hinzugefügt wurden).
- **Trading mode**: Spot oder Futures (Perpetual) – **kann nach dem Erstellen der Gruppe nicht mehr geändert
  werden**, da beide Modi völlig unterschiedliche Mechaniken abbilden (Positions-TP/SL, Hebel, Hedge-/One-Way-
  Modus gelten nur für Futures).

Sobald die Gruppe existiert, füge einen **Copy Link** hinzu, um einen Child-Account damit zu verbinden –
Factor (Volumen-Multiplikator), optionale Copy-Regeln und (siehe unten) alle Sicherheitsfunktionen liegen auf
dem Link.

## 4. Das Dashboard

Sobald eine Gruppe echte Trading-Aktivität hat, zeigt ihre Detailseite jeden konfigurierten Child-Link:

![Gruppendetails mit einem Child-Link](Quickstart-images/06-group-detail.png)

Klicke auf **POSITIONS**, um den Live-Vergleich pro Position zwischen dem, was der Master hält, und dem, was
auf dem Child gespiegelt wird, zu sehen – Menge, Wert, TP/SL und PnL nebeneinander, mit Close-/Copy-Aktionen
für alles, was nicht synchron ist:

![Positions-Dashboard](Quickstart-images/07-positions-dashboard.png)

Das Status-Symbol ganz links zeigt den Wiederherstellungs-Modus des Links (ein einfacher Punkt = manuelle
Wiederherstellung nötig, ein Häkchen = automatische Wiederherstellung, sobald der Preis wieder günstig ist –
pro Link im Edit-Dialog einstellbar).

## 5. Sicherheitsfunktionen (Copy-Link-Einstellungen)

Klicke auf **EDIT** bei einem Child-Link, um alle verfügbaren Sicherheitsfunktionen an einem Ort zu sehen:

![Copy-Link-Dialog – Stop-Copying, Equityguard, Standard-TP/SL](Quickstart-images/08-link-dialog-features.png)

- **Copying stopped**: ein manueller Kill-Switch für den ganzen Link. Solange er aktiv ist, werden keine
  neuen Positionen für diesen Child eröffnet, aber bereits offene Positionen laufen ganz normal aus, sobald
  der Master sie schließt – nichts wird zwangsweise geschlossen. Du kannst ihn jederzeit wieder deaktivieren.
  Denselben Effekt gibt es pro Position auf der **Positions**-Seite (das Pause/Play-Symbol neben jeder
  Zeile), falls du nur eine einzelne Coin und nicht den ganzen Child stoppen willst.
- **Equityguard**: eine automatische Sicherung. Lege einen maximalen Verlust als Prozentsatz des gesamten
  Kontostands des Child fest, als absoluten Betrag, oder beides – was zuerst überschritten wird, löst aus.
  Bei Auslösung schließt Equityguard alle offenen Positionen auf diesem Child zwangsweise und aktiviert
  dauerhaft **Copying stopped** (kein automatisches Fortsetzen – du musst es explizit wieder deaktivieren,
  nachdem du geprüft hast, was passiert ist). Zusätzlich bekommst du bei 10 % und 5 % vor der Schwelle eine
  E-Mail-/Telegram-Warnung, sodass noch Zeit bleibt zu reagieren – welche Kanäle du willst, stellst du auf
  deiner Profilseite ein (siehe unten).

  **Bevor du Equityguard auf einem echten Account aktivierst, prüfe zuerst dessen aktuellen unrealisierten
  PnL** – eine Schwelle, die unter dem tatsächlichen aktuellen Verlust des Accounts liegt, löst bei der
  nächsten Prüfung sofort aus und schließt alles augenblicklich. Das ist kein theoretisches Risiko: genau
  das ist während der Entwicklung dieser Funktion selbst passiert.
- **Default TP/SL**: ein optionales Sicherheitsnetz, keine Handelsstrategie – Prozentsätze (vom eigenen
  Einstiegspreis des Child aus), die angewendet werden, sobald eine neue Child-Position eröffnet wird, falls
  der Master kein eigenes TP/SL setzt. Setzt der Master später eines, hat es immer Vorrang.

## 6. Benachrichtigungen und Profil

Telegram-Alerts, E-Mail-Alerts, Benutzername und Avatar werden alle auf deiner **Profile**-Seite eingestellt
(Konto-Menü oben rechts):

- **Telegram chat id**: schreibe dem `@userinfobot`-Bot (oder einem ähnlichen "get my chat id"-Bot) auf
  Telegram, um deine eigene numerische Chat-ID herauszufinden, und trage sie hier ein. Das kann die
  Anwendung dir nicht per Screenshot zeigen – dafür brauchst du deinen eigenen Telegram-Account.
- **Notifications**: zwei unabhängige Schalter pro Kanal – **Info** (routinemäßige Ereignisse, z. B. eine
  abgeschlossene Synchronisation) und **Alerts** (Dinge, die deine Aufmerksamkeit brauchen, z. B.
  Equityguard). E-Mail und Telegram lassen sich für jede Kategorie einzeln an- oder ausschalten.

## Wie es weitergeht

- [Copytrading-Benutzerhandbuch](/guide/Copytrading-Benutzerhandbuch) – alle Regeln und Funktionen rund ums
  Kopieren eines Master-Accounts, inklusive der hier nur kurz angerissenen Sicherheitsfunktionen.
- [Futures-Benutzerhandbuch](/guide/Futures-Benutzerhandbuch) – das Dashboard für einen eigenen, direkten
  Futures-Account ohne Copytrading.
- [Signal-Trading-Benutzerhandbuch](/guide/Signal-Trading-Benutzerhandbuch) – Trades anhand von Telegram- oder
  manuell eingegebenen Signalen ausführen, ohne einen Master-Account zu beobachten.
- [Glossar](/guide/Glossar) – Begriffserklärungen zu allen drei Bereichen.
- [Versionshistorie](/guide/Versionshistorie) – bereits behobene Fehler und vergangene Änderungen.
