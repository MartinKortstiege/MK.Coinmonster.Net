---
name: copytrading-docs
description: Keeps doc/Copytrading-Benutzerhandbuch.md (the German end-user documentation of every Copytrading rule/feature) accurate and stamped with the current release version. Use proactively whenever Copytrading behavior changes (server rules under CryptoManager.Net.Server/CryptoManager.Net/Copytrading/, its DB models, or user-facing Copytrading pages/components in CryptoManager.Net.UI), and whenever the user asks to update/check the Copytrading docs.
---

# Copytrading-Benutzerhandbuch aktuell halten

`doc/Copytrading-Benutzerhandbuch.md` ist die deutschsprachige End-Nutzer-Dokumentation aller Copytrading-Regeln
und -Features (Open/Close/Größenanpassung/TP-SL/EquityGuard/Symbol-Steuerung/Slippage/Trade-Limit/Journal/
Benachrichtigungen/Live-PnL-Anzeige). Sie muss jederzeit mit dem tatsächlichen Verhalten des Codes
übereinstimmen - falsche oder veraltete Aussagen sind schlimmer als keine Doku.

## Wann anwenden

Proaktiv, sobald in diesem Repo eine Änderung fertiggestellt (Code + Tests grün, kurz vor dem Commit) wird, die
das *Verhalten* von Copytrading aus Nutzersicht ändert - neue Regel, geänderte Regel, neuer Konfig-Default mit
Nutzer-Auswirkung, neues UI-Feature, behobener Bug mit sichtbarem Symptom, ein zuvor als "geplant" markiertes
Feature wird tatsächlich umgesetzt. Relevante Pfade: `CryptoManager.Net.Server/CryptoManager.Net/Copytrading/**`,
`CryptoManager.Net.Server/CryptoManager.Net.Database/Models/CopyGroup.cs` / `CopyLink.cs` / `CopyTrade.cs` /
`CopyLinkSymbolBlock.cs`, `CryptoManager.Net.Server/CryptoManager.Net/Controllers/CopyController.cs`,
`CryptoManager.Net.UI/Pages/Copytrading*.razor`, `CryptoManager.Net.UI/Components/Copytrading/**`. Reine
Refactorings ohne Verhaltensänderung brauchen keine Doku-Anpassung.

Auch anwenden, wenn der Nutzer explizit danach fragt ("aktualisiere die Copytrading-Doku", "ist die Doku noch
aktuell", o.ä.).

## Vorgehen

1. **Verstehen, was sich geändert hat** - anhand des tatsächlichen Codes (Diff/aktueller Stand), nicht anhand
   der Erinnerung an die Aufgabe. Nichts in die Doku schreiben, das nicht im Code verifiziert ist.
2. **Passenden Abschnitt finden.** Die Datei ist thematisch in nummerierte Abschnitte gegliedert (siehe
   Inhaltsverzeichnis am Anfang der Datei). Eine Änderung gehört in genau den Abschnitt, der das jeweilige
   Thema behandelt (z. B. TP/SL-Änderungen → Abschnitt „Take-Profit / Stop-Loss", EquityGuard → eigener
   Abschnitt).
3. **Bestehenden Stil beibehalten:**
   - Deutsch, an Endnutzer gerichtet - keine Dateipfade, keine Zeilennummern, keine C#-Symbolnamen im
     Fließtext (Ausnahme: Server-Konfigurationsschlüssel wie `Copytrading:AutoRecoveryMaxTolerancePct`, die
     der Nutzer selbst in `appsettings` nachschlagen könnte - das ist ok).
   - Kurze Absätze, `**fett**` für zentrale Aussagen, Tabellen für Zustands-/Vergleichsübersichten (siehe
     Abschnitt „Pro-Symbol-Steuerung" oder die Ablehnungsgründe-Tabelle im Journal-Abschnitt als Vorbild).
   - Geplante, noch nicht umgesetzte Features klar als solche kennzeichnen (siehe Abschnitt „PnL-Anzeige in
     der Positionstabelle" → „Geplant: gebührenbereinigte PnL" als Vorbild) - sobald ein solches Feature
     tatsächlich gebaut wird, diese Kennzeichnung entfernen und durch eine echte Verhaltensbeschreibung
     ersetzen.
4. **Neuer Abschnitt nötig?** Falls ein Thema in keinen bestehenden Abschnitt passt: an der thematisch
   passendsten Stelle einfügen, dann **konsequent renummerieren** - das betrifft:
   - alle nachfolgenden `## N. Titel`-Überschriften,
   - das Inhaltsverzeichnis (inkl. der Anker-Links `#n-titel-in-kebab-case`),
   - alle internen Querverweise im Fließtext (`siehe Abschnitt N`).
   Am sichersten: die ganze Datei lesen, neue Nummerierung im Kopf durchgehen, dann komplett neu schreiben
   statt einzelner Edits - Nummerierungsfehler fallen sonst leicht durch.
5. **Versionsstempel aktualisieren.** Kopf der Datei trägt `> **Stand:** Server-Version X, UI-Version Y`. Vor
   dem Commit:
   - Die/den tatsächlich betroffene(n) Projekt-Version(en) hochsetzen, falls noch nicht geschehen (Konvention
     dieses Repos: `Year.Month.Day.HourMinute` via `date +"%Y.%-m.%-d.%H%M"`, siehe
     `CryptoManager.Net.Server/CryptoManager.Net/CryptoManager.Net.csproj` bzw.
     `CryptoManager.Net.UI/CryptoManager.Net.UI.csproj` - nur die tatsächlich geänderten Projekte bumpen, nicht
     pauschal beide).
   - Den Stempel in der Doku exakt auf die neuen, tatsächlich committeten Versionsnummern setzen (nicht auf
     einen Zwischenstand).
   - Bei einer reinen Server-Änderung nur `Server-Version` ändern, bei einer reinen UI-Änderung nur
     `UI-Version`, bei beidem beide.
6. **Verifizieren, nicht nur behaupten**: vor dem Schreiben jede neue/geänderte Aussage im aktuellen Code
   gegenprüfen (Datei lesen bzw. gezielt grep'en) - dieselbe Sorgfalt wie bei der ursprünglichen Erstellung
   dieser Doku.
7. **Build nicht nötig** (reine Markdown-Änderung), aber falls im selben Zug auch Code geändert wurde: dessen
   eigene Verifikation (Build/Tests) bleibt unabhängig davon Pflicht.

## Nicht tun

- Keine Spekulation über zukünftige Pläne, die nicht vom Nutzer/aus dem Code bestätigt sind.
- Keine Doku-Änderung ohne zugehörige Versionsstempel-Aktualisierung.
- Keine stillschweigende Umnummerierung ohne die Querverweise mitzuziehen (siehe Punkt 4).
