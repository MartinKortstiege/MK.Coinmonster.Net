---
name: release-commit
description: Cuts a "Release:" commit for this repo (CryptoManager.Net) - unifies the Server/Database/Web-UI project versions and the CoinMonsterMaui.Net app version to one fresh timestamp, verifies user-facing docs are current and version-stamped, writes a commit message listing every feature/bugfix since the last release, and pushes it. Use when the user asks for a "release commit" / "Release Version setzen" / to cut a release.
---

# Release-Commit erstellen

Dieses Repo markiert Release-Punkte mit eigenen Commits `Release: <Version>` (git log: `git log --all
--grep="^Release:"`). Historisch waren diese Commits nur die bare Versionsnummer ohne Beschreibung - seit
2026-08-17 auf expliziten Nutzerwunsch listet der Commit-Body außerdem die neuen Features/Bugfixes seit dem
letzten Release auf, und der Commit wird direkt im Anschluss gepusht (ebenfalls expliziter Nutzerwunsch, siehe
Schritt 9 - für diesen Skill gilt die sonst geltende Rückfrage-Pflicht vor einem Push nicht, das ist Teil des
angefragten Prozesses). Diese Skill-Datei hält diesen Prozess fest.

## Voraussetzung

Ein Release-Commit fasst nur **bereits fertige, eigenständig committete** Arbeit zusammen - er ist der letzte
Schritt, nicht der Ort, um neue Funktionsänderungen mit reinzumischen. Feature-/Bugfix-Commits müssen vorher
einzeln erstellt sein (siehe Repo-Konvention: pro Commit nur die tatsächlich betroffenen Projekt-Versionen
bumpen, siehe [[version-bump-before-commit]]).

## Vorgehen

1. **Letzten Release finden**: `git log --all --grep="^Release:" --format="%H %s" -1` liefert den letzten
   Release-Commit-Hash.
2. **Alles seit dem letzten Release auflisten**: `git log <letzterReleaseHash>..HEAD --oneline` (und bei Bedarf
   `git log <letzterReleaseHash>..HEAD --format="%B"` für die vollen Commit-Messages) - das ist die
   verbindliche Quelle für die Feature-/Bugfix-Liste im neuen Release-Commit, nicht die eigene Erinnerung an
   die laufende Konversation. Jeden Commit kurz auf seinen eigentlichen Nutzen für den Endnutzer verdichten
   (ein bis zwei Zeilen, nicht die komplette Commit-Message kopieren).
3. **Betroffene Nutzer-Dokumentation prüfen/aktualisieren**: siehe [[trading-docs]] (prüft alle gepflegten
   Benutzerhandbücher, aktuell `doc/Copytrading-Benutzerhandbuch.md`, `doc/Signal-Trading-Benutzerhandbuch.md`
   und `doc/Futures-Benutzerhandbuch.md`, gegen den aktuellen Code und aktualisiert bei Bedarf inkl.
   Versionsstempel). Ein Release darf nicht raus, während eine zugehörige Doku veraltet ist.
4. **Eine gemeinsame Versionsnummer wählen**: `date +"%Y.%-m.%-d.%H%M"` (Format `Year.Month.Day.HourMinute`,
   Repo-Konvention). Muss neuer sein als jede der aktuell eingetragenen Versionen.
5. **Alle Projekt-Versionen auf diese eine Nummer vereinheitlichen** (unabhängig davon, welches Projekt
   seit dem letzten Release tatsächlich Änderungen hatte - das ist der Unterschied zum normalen
   Einzel-Commit-Bump). Ein Release umfasst drei Anwendungen: Webserver, Web-UI und die Standalone-App
   CoinMonsterMaui.Net.
   - `CryptoManager.Net.Server/CryptoManager.Net/CryptoManager.Net.csproj` (`<Version>`/`<AssemblyVersion>`)
   - `CryptoManager.Net.Server/CryptoManager.Net.Database/CryptoManager.Net.Database.csproj`
   - `CryptoManager.Net.UI/CryptoManager.Net.UI.csproj`
   - `CoinMonsterMaui.Net/CoinMonsterMaui.Net.csproj`: `<ApplicationDisplayVersion>` auf dieselbe Nummer setzen
     und `<ApplicationVersion>` um 1 erhöhen. `ApplicationVersion` muss eine ganze Zahl bleiben (Android
     `versionCode`, Maximum 2 100 000 000) - die Zeitstempel-Nummer passt dort nicht. Hinweis: iOS/macOS
     akzeptieren als `ApplicationDisplayVersion` höchstens drei Zahlen; solange die App nur für Windows und
     Android gebaut wird, ist das ohne Belang.
   Die Bibliotheken der App (`CryptoManager.Net.Bots`, `.Bots.Indicators`, `.Indicators`, `.Trading`,
   `.Charts`) haben kein eigenes Versionsschema und werden nicht versioniert.
6. **Versionsstempel in allen gepflegten Benutzerhandbüchern auf dieselbe neue Nummer setzen** (der
   `> **Stand:** Server-Version X, UI-Version Y`-Kopf jeder Datei aus der [[trading-docs]]-Tabelle - beide
   Felder auf die neue, jetzt vereinheitlichte Versionsnummer, unabhängig davon, ob der jeweilige Themenbereich
   seit dem letzten Release inhaltlich geändert wurde).
7. **Bauen** (`dotnet build` für Server-, Web-UI- und das Windows-Ziel des MAUI-Projekts) - reine
   Versionsnummern-Änderungen sollten nie fehlschlagen, aber vor einem Release-Commit trotzdem verifizieren.
8. **Committen** mit einer Message dieser Form:
   ```
   Release: <Version>

   - <Feature/Bugfix 1, kurz, nutzerorientiert>
   - <Feature/Bugfix 2, ...>
   - ...
   ```
   Die erste Zeile bleibt exakt `Release: <Version>` (matched weiterhin `^Release:` für zukünftige
   `git log --grep`-Suchen). Enthält der Release auch neue/aktualisierte Doku-Dateien oder Skills, gehören
   diese Dateien mit in denselben Commit (nicht separat).
9. **Pushen**: den aktuellen Branch auf seinen konfigurierten Remote-Tracking-Branch pushen (`git push`, kein
   `--force`). Das ist für diesen Skill explizit gewünschter Standard-Bestandteil des Release-Prozesses, keine
   Extra-Rückfrage nötig. Schlägt der Push fehl (kein Tracking-Branch gesetzt, Remote ist weiter voraus,
   Konflikt) - das Ergebnis klar berichten und **nicht** eigenmächtig auf `--force` ausweichen, das bleibt wie
   bei jedem Force-Push eine eigene, gesondert zu bestätigende Aktion.

## Nicht tun

- Keine fachlichen Änderungen (neue Regeln, Bugfixes) im selben Commit wie den Release-Bump einführen - die
  gehören in ihren eigenen, vorherigen Commit.
- Keine Versionsnummer wählen, die niedriger oder gleich einer bereits vorhandenen ist.
- Kein `git push --force`/`--force-with-lease` als Teil dieses Skills - ein fehlgeschlagener normaler Push
  wird berichtet, nicht automatisch erzwungen.
