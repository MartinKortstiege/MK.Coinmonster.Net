# Feature: Telegram-Chat als Signalquelle

**Teil des Epics** `EPIC_Signal-Trading.md` (setzt ST-1/ST-2 voraus).
Zugehörige Prompts: `CLAUDE_CODE_PROMPTS_Signal_Trading.md` (T1–T4).

## 1. Feature-Beschreibung

Ein Telegram-Chat (Gruppe oder Kanal), in dem Trades gepostet werden, wird als Signalquelle angebunden. Der CryptoManager liest die Nachrichten des Chats, parst sie über konfigurierbare Vorlagen in normalisierte Signale (Open/Close/Modify mit Symbol, Richtung, optional Entry/TP/SL) und speist sie in die Signal-Trading-Pipeline ein. Antworten („Reply") auf eine frühere Signal-Nachricht werden als Bezug (`RefSourceRef`) interpretiert — das typische Muster „Close"-Reply auf die Open-Nachricht schließt genau diese Position.

**Zugangsweg V1 — Bot-Mitgliedschaft:** Die Quelle nutzt einen Telegram-Bot (eigener Bot-Token je Quelle oder der bereits im System vorhandene Notifier-Bot), der in die Gruppe aufgenommen bzw. im Kanal als Admin hinzugefügt wird. Ehrliche Einschränkung: **Fremde Kanäle, in die man keinen Bot einladen kann, sind mit der Bot-API nicht lesbar.** Für diesen Fall ist ein User-Session-Reader (MTProto) als klar gekennzeichnete Ausbaustufe vorgesehen (TG-5) — mit ausdrücklichem Hinweis auf Konto-/ToS-Risiken.

Parsing ist der kritische Teil: Signal-Nachrichten sind Freitext. Deshalb arbeitet die Quelle mit **benutzerdefinierten Parse-Vorlagen** (Muster mit benannten Platzhaltern) plus Test-Vorschau, statt mit einer „magischen" Einheits-Erkennung. Nicht parsebare Nachrichten werden nie geraten — sie landen sichtbar im Journal und können optional als manuelles Signal übernommen werden.

## 2. Abgrenzung

- Kein Senden in den Quell-Chat (reine Lesequelle); Benachrichtigungen des Systems laufen weiter über den bestehenden Notifier.
- Bearbeitete Telegram-Nachrichten (Edits) erzeugen in V1 **kein** automatisches Modify — sie werden journaliert und im Feed markiert (zu hohes Fehlinterpretationsrisiko); gelöschte Nachrichten haben keine Wirkung.
- Bilder/Screenshots werden nicht ausgewertet (nur Text und Caption).

---

## 3. User Stories

### TG-1 — Telegram-Quelle einrichten und verbinden
**Als** Benutzer **möchte ich** eine Telegram-Quelle mit Bot-Token und Chat anlegen und die Verbindung testen, **damit** die Einrichtung so einfach ist wie eine API-Key-Konfiguration.

Akzeptanzkriterien:
1. Typspezifische Konfiguration (ST-1-Formular): BotToken (write-only, verschlüsselt; alternativ „System-Bot verwenden", sofern der vorhandene Notifier-Bot gewählt wird), ChatId **oder** Einrichtungs-Assistent: Bot in den Chat einladen → Quelle zeigt eingehende Chat-Kandidaten zur Auswahl an.
2. Verbindungstest prüft: Token gültig, Bot ist Mitglied/Admin des Chats, Leserechte vorhanden; Ergebnis mit konkreter Fehlerursache (z. B. „Bot ist nicht Admin des Kanals").
3. Mehrere Telegram-Quellen parallel (verschiedene Chats/Bots) sind möglich; derselbe Chat kann nicht doppelt als Quelle desselben Users angelegt werden.
4. Statusanzeige der Quelle: verbunden, letzter Nachrichtenempfang, letzter Fehler.

### TG-2 — Nachrichten-Ingest mit Dedupe und Aufholen
**Als** System **möchte ich** Chat-Nachrichten zuverlässig, dedupliziert und mit Aufholen nach Ausfällen empfangen, **damit** kein Signal verloren geht und keines doppelt wirkt.

Akzeptanzkriterien:
1. Long-Polling über die Bot-API (kein öffentlicher Webhook nötig — passt zum Self-Hosting); ein Poll-Loop je Bot-Token, Fan-out auf die konfigurierten Chats.
2. `SourceRef` = `{ChatId}:{MessageId}`; Dedupe über `ProcessedSignalEvents` (ST-2), auch über Neustarts hinweg (Update-Offset persistiert).
3. Nach Verbindungsausfall werden verpasste Nachrichten nachgeholt; Nachrichten älter als ein konfigurierbares Frische-Fenster (Default 10 min) werden **nicht mehr ausgeführt**, sondern nur journaliert („Stale Signal") — verspätete Ausführung alter Signale ist gefährlicher als Auslassung.
4. Edits/Deletes: journaliert und im Signal-Feed markiert, keine automatische Wirkung (siehe Abgrenzung).

### TG-3 — Parse-Vorlagen mit Test-Vorschau
**Als** Benutzer **möchte ich** je Quelle Parse-Vorlagen definieren und gegen echte Beispielnachrichten testen, **damit** die Freitext-Signale meines Signalgebers zuverlässig erkannt werden.

Akzeptanzkriterien:
1. Vorlagen-Modell je Quelle (geordnete Liste): Muster mit benannten Platzhaltern (`{symbol}`, `{side}`, `{entry}`, `{tp}`, `{sl}`, `{qtyPercent}` …) + Aktions-Zuordnung (Open/Close/PartialClose/ModifyTpSl) + Normalisierungsregeln (Symbol-Aliasse wie „BTC" → „BTCUSDT", Long/Buy-Synonyme, Dezimal-Komma).
2. Vorlagen-Editor im UI mit Live-Vorschau: eingefügte Beispielnachricht → geparstes Signal oder Fehlschlag je Vorlage; die letzten 50 empfangenen Nachrichten der Quelle sind als Testfälle abrufbar und als Regressionsliste speicherbar.
3. Erste passende Vorlage gewinnt; kein Treffer ⇒ Signal „Unparsed" im Journal/Feed inkl. Rohtext; von dort per Klick als manuelles Signal übernehmbar (vorbefülltes Formular der Manual-Quelle, ST-2).
4. Mitgelieferte Beispiel-Vorlagen für zwei gängige Formate (dokumentiert), als Startpunkt kopierbar.
5. Parser ist eine reine, separat testbare Klasse mit Fixture-Tests (Nachrichtentexte → erwartete Signale), unabhängig von Telegram-Infrastruktur.

### TG-4 — Referenz-Korrelation über Replies und Symbol-Fallback
**Als** System **möchte ich** Folge-Signale („Close", „SL nachziehen") der richtigen offenen Position zuordnen, **damit** die Signalkette Open→Close korrekt abgebildet wird.

Akzeptanzkriterien:
1. Reply-Beziehung: Antwortet die Nachricht auf eine frühere Signal-Nachricht, wird `RefSourceRef = {ChatId}:{ReplyToMessageId}` gesetzt — höchste Priorität für die Korrelation (ST-4).
2. Ohne Reply greift der ST-4-Fallback (jüngste offene Position der Gruppe mit gleichem Symbol+Side); enthält die Close-Nachricht kein Symbol („Close"-Reply ohne Details), liefert die referenzierte Open-Nachricht Symbol/Side.
3. Mehrdeutigkeit (Fallback träfe mehrere Positionen, Symbol unklar) ⇒ keine Ausführung, Journal-Warnung mit Kandidatenliste; bei aktiviertem Approval-Modus stattdessen als PendingApproval mit Kandidaten-Auswahl.
4. Fixture-Tests für die Korrelation: Reply-Close, Freitext-Close mit Symbol, mehrdeutiger Fall, Close ohne offene Position.

### TG-5 — User-Session-Reader für fremde Kanäle (Ausbaustufe)
**Als** Benutzer **möchte ich** auch Kanäle lesen können, in die ich keinen Bot einladen kann, **damit** abonnierte Signal-Kanäle nutzbar sind.

Akzeptanzkriterien:
1. Alternativer Zugangsmodus „User-Session" je Telegram-Quelle (MTProto-Client mit eigener API-Id/Hash und Telefonnummer-Login inkl. 2FA-Flow); Session-Daten verschlüsselt, nur serverseitig.
2. Deutlicher, bestätigungspflichtiger Hinweis bei Einrichtung: Nutzung einer User-Session durch Software kann gegen Telegram-Bedingungen verstoßen und das Konto gefährden; Empfehlung dediziertes Zweitkonto.
3. Ingest/Dedupe/Parsing identisch zu TG-2/TG-3 (gleiche `SourceRef`-Semantik); der Modus ist pro Quelle wählbar, nicht global.
4. Feature ist per Konfigurationsschalter deaktivierbar und in V1 standardmäßig aus.
