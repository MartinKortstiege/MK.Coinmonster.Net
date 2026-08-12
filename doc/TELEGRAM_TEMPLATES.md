# Telegram Parse-Vorlagen (TG-3)

Baut auf [TELEGRAM_SOURCE_SETUP.md](TELEGRAM_SOURCE_SETUP.md) (TG-1: Quelle einrichten) und dem
Nachrichten-Ingest (TG-2) auf. Diese Story macht Telegram-Quellen erstmals wirklich nutzbar: benutzerdefinierte
Parse-Vorlagen wandeln den Freitext einer Telegram-Nachricht in ein ausführbares `Signal` um. Eine Nachricht,
die keine aktivierte Vorlage trifft, landet weiterhin wie bisher (TG-2) als `Unparsed` im Signal-Feed — von
dort aus lässt sie sich über den Button **"Take over as manual signal"** manuell übernehmen (öffnet den
Manual-Signal-Dialog mit dem Originaltext als Referenz zum Abschreiben, keine automatische Extraktion).

## 1. Platzhalter-Syntax

Eine Vorlage ist ein einzelner Text (`Pattern`), der gegen die Telegram-Nachricht geprüft wird:

- **`{name}`** — ein Pflichtfeld. Fehlt es in der Nachricht, oder lässt sich sein Wert nicht normalisieren
  (z. B. ein unbekanntes `{side}`-Wort), trifft die gesamte Vorlage **nicht zu** — nicht nur das eine Feld.
- **`[ ... ]`** — ein optionaler, zusammenhängender Abschnitt (Text und/oder Platzhalter). Der gesamte
  Abschnitt matcht entweder komplett, oder er wird komplett übersprungen (keine Verschachtelung von `[ ]`).
  Das gibt der Vorlage explizite Kontrolle darüber, wie viel umgebender Text mit einem fehlenden optionalen
  Feld zusammen wegfallen darf.
- Alles andere ist Literal-Text: case-insensitiv verglichen, mit toleranter Whitespace-Behandlung (jede
  Whitespace-Folge im Pattern — inklusive Zeilenumbrüchen — matcht jede Whitespace-Folge in der Nachricht).
  Dadurch funktionieren einzeilige und mehrzeilige Vorlagen mit derselben Engine, ohne Sonderfall.

### Unterstützte Platzhalter

| Platzhalter | Bedeutung | Format |
|---|---|---|
| `{symbol}` | Symbol (z. B. `BTCUSDT`) | Buchstaben/Zahlen, wird über `SymbolAliases` normalisiert |
| `{side}` | Long/Short | Wort, über eingebaute Erkennung (`Long`/`Short`/`Buy`/`Sell`) plus `SideSynonyms` gemappt |
| `{entry}` | Einstiegspreis | Zahl, `.` oder `,` als Dezimaltrenner (siehe `DecimalComma`) |
| `{tp}` | Take-Profit-Preis | wie `{entry}` |
| `{sl}` | Stop-Loss-Preis | wie `{entry}` |
| `{qtyPercent}` | Positionsgröße in % | Zahl, optionales `%`-Zeichen |
| `{ref}` | Referenz auf ein früheres Signal | Freitext bis zum nächsten Literal/Zeilenende |

Ein Pattern mit unbalancierten `{`/`}` oder `[`/`]`, oder einem unbekannten Platzhalternamen, ist **ungültig**
— es wirft nie eine Ausnahme, sondern liefert bei jedem Match-Versuch `Error` statt eines Treffers (in der
Live-Vorschau als Fehlersymbol sichtbar). Beim Speichern einer Vorlage wird ein ungültiges Pattern abgelehnt.

## 2. Reihenfolge und Confidence

- Vorlagen werden in aufsteigender `Order` geprüft; die **erste aktivierte Vorlage, die trifft, gewinnt** —
  nachfolgende Vorlagen werden nicht mehr geprüft. Deaktivierte Vorlagen werden komplett übersprungen.
- Jeder Treffer bekommt eine `Confidence` zwischen 0 und 1: **1.0**, wenn die Vorlage keine optionalen
  Platzhalter hat (oder alle davon getroffen wurden); sonst `0.7 + 0.3 × (getroffene optionale Platzhalter /
  gesamt optionale Platzhalter)` — ein struktureller Treffer, dem nur "Kür"-Felder wie TP/SL fehlen, bleibt
  also immer bei mindestens 0.7.

## 3. Normalisierung (pro Quelle konfigurierbar)

Drei zusätzliche Felder im Formular der Telegram-Quelle (Config → Signal Sources → Quelle bearbeiten):

- **Symbol aliases**: `"BTC=BTCUSDT;ETH=ETHUSDT"` — mappt ein in der Nachricht verwendetes Kürzel auf das
  tatsächliche Handelssymbol. Ohne passenden Eintrag wird der erfasste Wert unverändert (großgeschrieben)
  übernommen.
- **Side synonyms**: `"kauf=Long;verkauf=Short"` — erweitert die eingebaute Erkennung von `Long`/`Short`/
  `Buy`/`Sell` (die immer funktioniert, unabhängig von diesem Feld) um weitere, z. B. fremdsprachige, Begriffe.
- **Use ',' as the decimal separator**: aktiviert Dezimal-Komma-Interpretation (`42000,50` statt `42000.50`)
  für `{entry}`/`{tp}`/`{sl}`/`{qtyPercent}`.

Format beider Text-Felder: `key=value`-Paare, durch `;` getrennt. Ein fehlerhaftes Paar wird beim Speichern
abgelehnt; beim tatsächlichen Parsen wird ein trotzdem fehlerhaft gespeichertes Paar übersprungen statt die
ganze Quelle zu blockieren.

## 4. Beispiel-Vorlagen (Presets)

Im Vorlagen-Editor (Config → Signal Sources → **Templates**-Button einer Telegram-Quelle) über das
**"Presets"**-Menü als Ausgangspunkt einfügbar:

**Einzeilig** — z. B. `LONG BTCUSDT Entry 42000 TP 44000 SL 41000`:

```
{side} {symbol} Entry {entry}[ TP {tp}][ SL {sl}]
```

**Mehrzeilig** — z. B.
```
LONG BTCUSDT
Entry: 42000
TP: 44000
SL: 41000
```

```
{side} {symbol}
Entry: {entry}
TP: {tp}
SL: {sl}
```

Beide sind reine Vorschläge — sie werden erst nach explizitem Speichern durch den Nutzer aktiv (kein
automatisches Anlegen beim Erstellen einer Quelle, um kein unerwartetes Scharfschalten auszulösen).

## 5. Live-Vorschau und Regressionsliste

Im selben Dialog:

- **Live-Vorschau**: ein Beispieltext wird gegen **alle** aktuell im Editor befindlichen Vorlagen geprüft
  (auch unsaved Entwürfe) — je Vorlage ein eigenes Ergebnis (Treffer/kein Treffer/Fehler, Confidence,
  extrahierte Felder), nicht nur die erste passende.
- **Testfälle** (zweiter Tab): die letzten 50 empfangenen Nachrichten der Quelle lassen sich per Klick als
  Ausgangstext für einen neuen Testfall übernehmen; ein Testfall speichert Text + erwartetes Ergebnis dauerhaft.
  Der Button **"Check all test cases"** führt alle gespeicherten Testfälle gegen die aktuell **gespeicherten**
  Vorlagen aus und zeigt je Testfall Erfolg/Fehlschlag — so lässt sich vor einer Vorlagen-Änderung prüfen, ob
  bereits bekannte Nachrichtenformate weiterhin korrekt erkannt werden.

## 6. Automatisierte Tests

`TelegramSignalParserTests` deckt Volltreffer, Teiltreffer (abgestufte Confidence), Nicht-Treffer,
Symbol-Alias-/Side-Synonym-Normalisierung, Dezimal-Komma, Groß-/Kleinschreibung, Vorlagen-Reihenfolge und
ungültige Patterns ab; `TelegramParserRegressionRunnerTests` die Testfall-Auswertung;
`TelegramSignalSourceTests` die Verdrahtung in den Ingest-Pfad (ein Treffer erzeugt ein echtes `Signal` über
`SignalIngestGate`, kein Treffer bleibt beim bestehenden `Unparsed`-Verhalten); `SignalSourcesControllerTests`
die Vorlagen-/Testfall-Endpunkte.

## 7. Referenz-Korrelation über Telegram-Replies (TG-4)

Antwortet eine Telegram-Nachricht nativ (Telegram-Reply, nicht `{ref}` im Text) auf eine frühere Nachricht,
wird `RefSourceRef = "{ChatId}:{ReplyToMessageId}"` gesetzt — **mit höchster Priorität**: eine native Reply
gewinnt immer gegen ein per `{ref}`-Platzhalter erfasstes Feld im selben Text. Das gilt unabhängig davon, ob
die referenzierte Nachricht selbst je zu einem erkannten Signal wurde — ein "Nicht-Treffer" wird vom
Correlator sauber als `NoMatch` behandelt, nicht als Fehler.

Damit funktioniert der naheliegendste Telegram-Workflow ohne eigene Vorlage für den Reply-Fall: eine einfache
Vorlage wie `Close {symbol}` (oder sogar nur `Close`, ohne `{symbol}`) reicht — antwortet der Nutzer per
Telegram-Reply auf die ursprüngliche `Open`-Nachricht, wird Symbol/Side automatisch von der referenzierten
Position übernommen (`SignalCorrelator`s Symbol-Erbschaft), auch wenn der Antworttext selbst keine Details
enthält.

**Mehrdeutigkeit**: antwortet eine Close/Modify-Nachricht **nicht** per Reply und enthält auch keine
eindeutigen Details (mehrere offene Positionen desselben Symbols/Side in der Gruppe), wird das Signal nicht
ausgeführt — stattdessen erscheint eine Journal-Warnung mit der Kandidatenliste. Hat mindestens ein aktivierter
Child-Link der Gruppe den Approval-Modus aktiviert, erscheint auf der Signal-Gruppen-Seite zusätzlich unter
**"Ambiguous correlations"** eine Auswahl, mit der ein Kandidat manuell bestimmt werden kann (Resolve führt das
Signal danach sofort gegen alle aktivierten Links aus; Reject verwirft es dauerhaft, ohne etwas zu ändern).
