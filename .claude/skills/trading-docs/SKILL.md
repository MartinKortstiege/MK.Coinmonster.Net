---
name: trading-docs
description: Keeps this repo's German end-user handbooks (doc/Copytrading-Benutzerhandbuch.md, doc/Signal-Trading-Benutzerhandbuch.md, doc/Futures-Benutzerhandbuch.md) accurate and stamped with the current release version. Use proactively whenever Copytrading, Signal-Trading, or Futures-dashboard behavior changes on the server or in the corresponding UI area, and whenever the user asks to update/check any of these handbooks. If a comparable new user-facing feature area gets its own German handbook in the future, add it to the table below and this skill covers it too.
---

# Trading-Benutzerhandbücher aktuell halten

Dieses Repo pflegt pro großem, End-Nutzer-sichtbarem Feature-Bereich ein eigenes deutschsprachiges
Benutzerhandbuch in `doc/`. Jedes muss jederzeit mit dem tatsächlichen Verhalten des Codes übereinstimmen -
falsche oder veraltete Aussagen sind schlimmer als keine Doku.

| Handbuch | Themenbereich | Relevante Code-Pfade |
|---|---|---|
| `doc/Copytrading-Benutzerhandbuch.md` | Copytrading (Master-Account wird live gespiegelt) | `CryptoManager.Net.Server/CryptoManager.Net/Copytrading/**`, `CryptoManager.Net.Server/CryptoManager.Net.Database/Models/CopyGroup.cs` / `CopyLink.cs` / `CopyTrade.cs` / `CopyLinkSymbolBlock.cs`, `CryptoManager.Net.Server/CryptoManager.Net/Controllers/CopyController.cs`, `CryptoManager.Net.UI/Pages/Copytrading*.razor`, `CryptoManager.Net.UI/Components/Copytrading/**` |
| `doc/Signal-Trading-Benutzerhandbuch.md` | Signal-Trading (Signale aus Telegram/manueller Eingabe, kein Master-Account) | `CryptoManager.Net.Server/CryptoManager.Net/Signals/**`, `CryptoManager.Net.Server/CryptoManager.Net.Database/Models/Signal*.cs`, `CryptoManager.Net.Server/CryptoManager.Net/Controllers/Signal*.cs`, `CryptoManager.Net.UI/Pages/Signal*.razor`, `CryptoManager.Net.UI/Components/Signal/**`. Für die Telegram-Quellen-Einrichtung/Parse-Vorlagen selbst siehe stattdessen `doc/TELEGRAM_SOURCE_SETUP.md` / `doc/TELEGRAM_TEMPLATES.md` (eigene, bereits gepflegte Dokumente - im Signal-Trading-Handbuch nur verlinkt, nicht dupliziert) |
| `doc/Futures-Benutzerhandbuch.md` | Futures-Dashboard (ein eigener, direkter Futures-Account - kein Master, keine Signalquelle) | `CryptoManager.Net.Server/CryptoManager.Net/Controllers/FuturesController.cs`, `CryptoManager.Net.Server/CryptoManager.Net/Futures/**`, `CryptoManager.Net.Server/CryptoManager.Net.Database/Models/FuturesTrade.cs`, `CryptoManager.Net.UI/Pages/Futures*.razor`, `CryptoManager.Net.UI/Components/Futures/**`, `CryptoManager.Net.UI/Dialogs/Futures*.razor` |

Reine Refactorings ohne Verhaltensänderung brauchen keine Doku-Anpassung. Auch anwenden, wenn der Nutzer
explizit danach fragt ("aktualisiere die Copytrading/Signal-Trading-Doku", "ist die Doku noch aktuell", o.ä.).

## Vorgehen

1. **Verstehen, was sich geändert hat** - anhand des tatsächlichen Codes (Diff/aktueller Stand), nicht anhand
   der Erinnerung an die Aufgabe. Nichts in die Doku schreiben, das nicht im Code verifiziert ist.
2. **Richtiges Handbuch und passenden Abschnitt finden** (siehe Tabelle oben). Jede Datei ist thematisch in
   nummerierte Abschnitte gegliedert (siehe ihr jeweiliges Inhaltsverzeichnis am Anfang). Eine Änderung gehört
   in genau den Abschnitt, der das jeweilige Thema behandelt (z. B. TP/SL-Änderungen → Abschnitt
   „Take-Profit / Stop-Loss", Verlustschutz → eigener Abschnitt).
3. **Bestehenden Stil beibehalten** (beide Handbücher folgen derselben Konvention):
   - Deutsch, an Endnutzer gerichtet - keine Dateipfade, keine Zeilennummern, keine C#-Symbolnamen im
     Fließtext (Ausnahme: Server-Konfigurationsschlüssel wie `Copytrading:AutoRecoveryMaxTolerancePct` oder
     `SignalTrading:ApprovalTimeoutMinutes`, die der Nutzer selbst in `appsettings` nachschlagen könnte - das
     ist ok).
   - Kurze Absätze, `**fett**` für zentrale Aussagen, Tabellen für Zustands-/Vergleichsübersichten (siehe
     Copytrading-Abschnitt „Pro-Symbol-Steuerung" oder Signal-Trading-Abschnitt „Historie & Journal" als
     Vorbild).
   - Geplante, noch nicht umgesetzte Features klar als solche kennzeichnen (siehe Copytrading-Abschnitt
     „PnL-Anzeige in der Positionstabelle" → „Geplant: gebührenbereinigte PnL" als Vorbild) - sobald ein
     solches Feature tatsächlich gebaut wird, diese Kennzeichnung entfernen und durch eine echte
     Verhaltensbeschreibung ersetzen.
   - Bekannte Lücken/überraschendes Verhalten offen benennen statt zu verschweigen (siehe Signal-Trading-
     Abschnitt „Bekannte Eigenheiten – bitte beachten" als Vorbild) - das ist kein Bugreport, sondern hilft dem
     Nutzer, Überraschungen zu vermeiden.
4. **Neuer Abschnitt nötig?** Falls ein Thema in keinen bestehenden Abschnitt passt: an der thematisch
   passendsten Stelle einfügen, dann **konsequent renummerieren** - das betrifft:
   - alle nachfolgenden `## N. Titel`-Überschriften,
   - das Inhaltsverzeichnis (inkl. der Anker-Links `#n-titel-in-kebab-case`),
   - alle internen Querverweise im Fließtext (`siehe Abschnitt N`).
   Am sichersten: die ganze Datei lesen, neue Nummerierung im Kopf durchgehen, dann komplett neu schreiben
   statt einzelner Edits - Nummerierungsfehler fallen sonst leicht durch.
5. **Versionsstempel aktualisieren.** Kopf jeder Datei trägt `> **Stand:** Server-Version X, UI-Version Y`. Vor
   dem Commit:
   - Die/den tatsächlich betroffene(n) Projekt-Version(en) hochsetzen, falls noch nicht geschehen (Konvention
     dieses Repos: `Year.Month.Day.HourMinute` via `date +"%Y.%-m.%-d.%H%M"`, siehe
     `CryptoManager.Net.Server/CryptoManager.Net/CryptoManager.Net.csproj` bzw.
     `CryptoManager.Net.UI/CryptoManager.Net.UI.csproj` - nur die tatsächlich geänderten Projekte bumpen, nicht
     pauschal beide).
   - Den Stempel in der Doku exakt auf die neuen, tatsächlich committeten Versionsnummern setzen (nicht auf
     einen Zwischenstand).
   - Bei einer reinen Server-Änderung nur `Server-Version` ändern, bei einer reinen UI-Änderung nur
     `UI-Version`, bei beidem beide. Betrifft eine Änderung mehrere Feature-Bereiche gleichzeitig, alle
     betroffenen Handbücher auf denselben neuen Stand bringen.
6. **Verifizieren, nicht nur behaupten**: vor dem Schreiben jede neue/geänderte Aussage im aktuellen Code
   gegenprüfen (Datei lesen bzw. gezielt grep'en) - dieselbe Sorgfalt wie bei der ursprünglichen Erstellung
   dieser Handbücher.
7. **Build nicht nötig** (reine Markdown-Änderung), aber falls im selben Zug auch Code geändert wurde: dessen
   eigene Verifikation (Build/Tests) bleibt unabhängig davon Pflicht.

## Nicht tun

- Keine Spekulation über zukünftige Pläne, die nicht vom Nutzer/aus dem Code bestätigt sind.
- Keine Doku-Änderung ohne zugehörige Versionsstempel-Aktualisierung.
- Keine stillschweigende Umnummerierung ohne die Querverweise mitzuziehen (siehe Punkt 4).
- Telegram-Quellen-Einrichtung/Parse-Vorlagen nicht ins Signal-Trading-Handbuch duplizieren - dafür bestehen
  bereits `TELEGRAM_SOURCE_SETUP.md`/`TELEGRAM_TEMPLATES.md`, dort verlinken statt Inhalte zu kopieren.
