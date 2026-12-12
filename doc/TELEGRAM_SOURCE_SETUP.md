# Telegram-Quelle einrichten (TG-1)

Anleitung, um einen Telegram-Chat (Gruppe oder Kanal) als Signal-Trading-Quelle anzubinden. Diese Story
liefert Konfiguration, Verbindungstest und die Chat-Auswahl — der eigentliche Nachrichten-Ingest (Signale aus
dem Chat parsen und ausführen) ist eine spätere Story (TG-2/TG-3) und noch nicht Teil dieser Quelle.

## 1. Bot wählen: System-Bot oder eigener Bot

- **System-Bot** (`SystemBot`): nutzt den Bot, den die App bereits für Benachrichtigungen verwendet (kein
  eigenes Token nötig). Einfachster Einstieg, aber der Bot ist mit anderen Systemfunktionen geteilt.
- **Eigener Bot** (`OwnBot`): ein dedizierter Bot-Token, den nur diese Quelle nutzt. Empfohlen, wenn mehrere
  Chats/Quellen unabhängig voneinander verwaltet werden sollen.

Für einen eigenen Bot: in Telegram mit **@BotFather** chatten, `/newbot` senden, den angezeigten Token
(Format `123456789:AAAA...`, ca. 46 Zeichen) kopieren.

## 2. Quelle anlegen

1. In der App unter **Config → Signal Sources → +** eine neue Quelle anlegen.
2. Typ **Telegram** wählen.
3. **Bot**: `SystemBot` oder `OwnBot` wählen.
4. Bei `OwnBot`: den Bot-Token aus Schritt 1 einfügen.
5. **Chat Id** zunächst leer lassen — die wird im nächsten Schritt über den Assistenten gesetzt.
6. Speichern.

## 3. Bot zum Chat/Kanal hinzufügen

- **Gruppe/Supergruppe**: den Bot ganz normal als Mitglied zur Gruppe hinzufügen (kein Admin nötig, damit die
  Quelle die Nachrichten lesen kann — sofern der Bot nicht im "Privacy Mode" läuft, siehe Hinweis unten).
- **Kanal**: Bots können Kanälen **nur als Administrator** hinzugefügt werden — das ist eine
  Telegram-Einschränkung, keine App-Einschränkung. Den Bot also direkt beim Hinzufügen als Admin einsetzen.

**Privacy Mode (nur relevant für Gruppen, nicht für Kanäle):** Bots haben bei BotFather standardmäßig den
"Privacy Mode" aktiviert, wodurch sie in Gruppen nur Nachrichten sehen, die sie direkt erwähnen/als Reply auf
eine ihrer eigenen Nachrichten adressiert sind — für eine Signalquelle, die jede Nachricht im Chat lesen soll,
muss der Privacy Mode deaktiviert sein: bei @BotFather `/mybots` → Bot auswählen → **Bot Settings → Group
Privacy → Turn off**. Dieser Schritt betrifft nur die spätere Ingest-Story (TG-2) — für den reinen
Verbindungstest/die Chat-Auswahl in dieser Story spielt er noch keine Rolle.

## 4. Chat auswählen (Einrichtungs-Assistent)

1. Zurück in **Config → Signal Sources**: bei der neuen Quelle erscheint der Button **"Set up chat"**
   (sichtbar, solange keine Chat Id gesetzt ist).
2. Dialog öffnen, dann in Telegram: irgendeine Nachricht in den Ziel-Chat senden (z. B. "test"), oder — falls
   der Bot gerade erst hinzugefügt wurde — das Hinzufügen selbst erzeugt bereits ein Update.
3. Der Dialog pollt automatisch alle paar Sekunden; sobald der Chat erscheint, anklicken — die Chat Id wird
   automatisch gespeichert.
4. Falls nichts erscheint: prüfen, ob der Bot wirklich Mitglied/Admin ist, und (bei Gruppen) ob der Privacy
   Mode deaktiviert wurde.

## 5. Verbindung testen

Über den **"Test"**-Button auf der Quelle. Mögliche Ergebnisse:

| Ergebnis | Bedeutung |
|---|---|
| Erfolg (ohne Chat Id) | Token gültig — Chat-Auswahl (Schritt 4) noch nötig |
| Erfolg (mit Chat Id) | Token gültig, Chat erreichbar, Bot hat die nötigen Rechte |
| "Bot token invalid: ..." | Token falsch/widerrufen |
| "Bot ist nicht Admin des Kanals" | Kanal gewählt, aber der Bot ist dort kein Administrator |
| "Bot ist kein Mitglied der Gruppe" | Gruppe/Supergruppe gewählt, Bot wurde entfernt oder war nie Mitglied |
| "Could not access chat: ..." | Chat Id falsch, oder der Bot hat nie mit diesem Chat interagiert |

## 6. Duplikat-Schutz

Dieselbe Kombination aus Bot (System-Bot oder ein bestimmter eigener Token) und Chat kann nicht zweimal als
Quelle desselben Benutzers angelegt werden — ein zweiter Versuch schlägt mit einer Fehlermeldung fehl, die den
Namen der bereits bestehenden Quelle nennt. Zwei *verschiedene* Bots, die denselben Chat lesen, sind dagegen
erlaubt (z. B. zum Testen einer Migration von System-Bot auf einen eigenen Bot).

## 7. Nachrichten-Ingest (TG-2)

Sobald die Quelle eine Chat Id hat (Schritt 4) und aktiviert ist, startet automatisch ein Long-Polling-Loop
im Hintergrund (`SignalSourceHostService` reconciled alle ~30s, `TelegramPollingCoordinator` — **ein** Loop
je Bot-Token, geteilt über alle Quellen, die denselben Token nutzen). Jede Nachricht/jeder Kanal-Post im
konfigurierten Chat wird gegen die Parse-Vorlagen der Quelle geprüft (siehe
[TELEGRAM_TEMPLATES.md](TELEGRAM_TEMPLATES.md), TG-3): trifft eine aktivierte Vorlage, entsteht ein echtes
ausführbares Signal im **Signal-Feed** der zugehörigen Signal-Gruppe (`/signals/{id}`); trifft keine, erscheint
die Nachricht dort weiterhin mit Status **`Unparsed`**, inklusive Nachrichtentext, und lässt sich von dort per
Klick als manuelles Signal übernehmen. Eine Nachricht, die älter als das konfigurierte Frische-Fenster ist
(Default 10 Minuten, im Quellen-Formular einstellbar), erscheint stattdessen als `StaleSignal` und wird nie
ausgeführt. Eine nachträglich in Telegram bearbeitete Nachricht erscheint als eigener `Edited`-Eintrag direkt
neben dem Original — nie als automatische Änderung.

Bleibt der Poll-Loop 3 Umläufe in Folge ohne Erfolg (Netzwerkfehler o. ä.), wechselt die Quelle auf Status
**Degraded**; ein ungültiges/entzogenes Token setzt sofort **Error**. Beides ist auf der Signal Sources-Seite
sichtbar (Status-Spalte, `LastError`).

## Automatisierte Tests vs. echte Verifikation

Die Verbindungslogik (T1) ist über `TelegramSignalSourceDescriptorTests`/`SignalSourcesControllerTests` gegen
einen gefakten Telegram-HTTP-Handler vollständig abgedeckt (getMe/getChat/getChatMember-Fixtures, alle
Erfolgs-/Fehlerpfade). Der Ingest-Loop (T2) ist über `TelegramPollingCoordinatorTests`
(Offset-Aufholen nach simuliertem Neustart, Token-Sharing-Fanout, Backoff/Degraded-Klassifizierung) und
`TelegramSignalSourceTests` (Dedupe, Frische-Fenster, Edit-Handling) ebenso vollständig gegen einen gefakten
HTTP-Client abgedeckt. Ein echter End-to-End-Test mit einem realen Bot/Chat erfordert eine interaktive Aktion
in der Telegram-App (Bot hinzufügen, Nachricht senden) und muss **manuell durch den Nutzer** durchgeführt
werden — genau wie die Bybit-Testnet-Verifikation an anderer Stelle im Projekt.
