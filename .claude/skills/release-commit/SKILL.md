---
name: release-commit
description: Cuts a "Release:" commit for this repo (CryptoManager.Net) - unifies the Server/Database/UI project versions to one fresh timestamp, verifies user-facing docs are current and version-stamped, and writes a commit message listing every feature/bugfix since the last release. Use when the user asks for a "release commit" / "Release Version setzen" / to cut a release.
---

# Release-Commit erstellen

Dieses Repo markiert Release-Punkte mit eigenen Commits `Release: <Version>` (git log: `git log --all
--grep="^Release:"`). Historisch waren diese Commits nur die bare Versionsnummer ohne Beschreibung - seit
2026-08-17 auf expliziten Nutzerwunsch listet der Commit-Body außerdem die neuen Features/Bugfixes seit dem
letzten Release auf. Diese Skill-Datei hält diesen (neuen) Prozess fest.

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
3. **Betroffene Nutzer-Dokumentation prüfen/aktualisieren**: Für Copytrading-Änderungen siehe
   [[copytrading-docs]] (prüft `doc/Copytrading-Benutzerhandbuch.md` gegen den aktuellen Code und aktualisiert
   bei Bedarf). Andere Themenbereiche mit eigenem Benutzerhandbuch (z. B. `doc/Signal-Trading-*.md`, sobald
   vorhanden) analog prüfen. Ein Release darf nicht raus, während eine zugehörige Doku veraltet ist.
4. **Eine gemeinsame Versionsnummer wählen**: `date +"%Y.%-m.%-d.%H%M"` (Format `Year.Month.Day.HourMinute`,
   Repo-Konvention). Muss neuer sein als jede der drei aktuell eingetragenen Versionen.
5. **Alle drei Projekt-Versionen auf diese eine Nummer vereinheitlichen** (unabhängig davon, welches Projekt
   seit dem letzten Release tatsächlich Änderungen hatte - das ist der Unterschied zum normalen
   Einzel-Commit-Bump):
   - `CryptoManager.Net.Server/CryptoManager.Net/CryptoManager.Net.csproj` (`<Version>`/`<AssemblyVersion>`)
   - `CryptoManager.Net.Server/CryptoManager.Net.Database/CryptoManager.Net.Database.csproj`
   - `CryptoManager.Net.UI/CryptoManager.Net.UI.csproj`
6. **Versionsstempel in den betroffenen Benutzerhandbüchern auf dieselbe neue Nummer setzen** (z. B. der
   `> **Stand:** Server-Version X, UI-Version Y`-Kopf in `doc/Copytrading-Benutzerhandbuch.md` - beide Felder
   auf die neue, jetzt vereinheitlichte Versionsnummer).
7. **Bauen** (`dotnet build` für Server- und UI-Projekt) - reine Versionsnummern-Änderungen sollten nie
   fehlschlagen, aber vor einem Release-Commit trotzdem verifizieren.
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

## Nicht tun

- Keine fachlichen Änderungen (neue Regeln, Bugfixes) im selben Commit wie den Release-Bump einführen - die
  gehören in ihren eigenen, vorherigen Commit.
- Keine Versionsnummer wählen, die niedriger oder gleich einer bereits vorhandenen ist.
- Den Release-Commit nicht ohne vorherige Rückfrage pushen, sofern das nicht ausdrücklich mit angefragt wurde.
