# Versionshistorie

Dieses Dokument sammelt nutzerrelevante Änderungen an CryptoManager.Net über die Zeit – behobene Fehler,
spürbare Verhaltensänderungen und neue Funktionen. Es ergänzt die Benutzerhandbücher (die immer nur den
**aktuellen** Stand beschreiben, siehe [Copytrading](/guide/Copytrading-Benutzerhandbuch),
[Futures](/guide/Futures-Benutzerhandbuch), [Signal-Trading](/guide/Signal-Trading-Benutzerhandbuch)); hier
steht, **was sich wann geändert hat**, dort steht, **wie es heute funktioniert**.

Neueste Einträge zuerst.

---

## UI-Version 2026.8.18.1738 – PnL-Anzeige fror weiterhin gelegentlich ein

Der Fix aus UI-Version 2026.8.17.1413 (siehe unten) hatte das Problem nicht vollständig behoben: Ein zweiter,
unabhängiger Fehler in derselben Preis-Abonnements-Verwaltung konnte ebenfalls zu dauerhaft eingefrorenen
Preisen führen. Das erste Abonnieren eines Symbols beim Laden der Seite lief parallel zum Verbindungsaufbau
der Live-Verbindung selbst (direkt nach dem Login, bevor diese Verbindung fertig aufgebaut war). Traf das
Abonnement diesen kurzen Moment, schlug es fehl – wurde intern aber trotzdem als „abonniert" gebucht, wodurch
es nie wieder versucht wurde, auch nicht nach einem Klick auf „Refresh". Das erklärte, warum das Problem nach
dem ersten Fix weiterhin gelegentlich auftrat, abhängig von Zeitpunkt und Verbindungsgeschwindigkeit beim
Laden der Seite.

**Fix**: Ein Abonnement wird nur noch bei tatsächlichem Erfolg als aktiv gebucht, und die Seite versucht es
zusätzlich automatisch erneut, sobald die Verbindung (wieder-)hergestellt ist – ganz ohne Zutun des Nutzers.
Betroffen waren beide Positionsseiten (Copytrading und Signal-Trading).

---

## UI-Version 2026.8.17.1413 – Eingefrorene PnL-Anzeige behoben

Bis einschließlich UI-Version 2026.8.16.1222 konnte die Live-Preisanzeige einer Positionszeile dauerhaft
einfrieren, obwohl sich der tatsächliche Marktpreis weiter bewegte – die PnL-Zahl blieb dann bei einem alten
Stand stehen, ohne dass ein Fehler sichtbar war. Ursache war ein interner Buchführungsfehler bei der
Preis-Abonnements-Verwaltung: Wurde ein Symbol vorübergehend nicht mehr benötigt (z. B. weil zwischen zwei
Child-Accounts gewechselt oder eine Position zwischenzeitlich geschlossen und später erneut eröffnet wurde),
wurde das zugehörige Preis-Abonnement zwar serverseitig beendet, aber beim erneuten Bedarf nicht wieder
aktiviert. Betroffen waren sowohl die Copytrading- als auch die Signal-Trading-Positionsseite.

**Fix**: Ein Abonnement wird seither in jedem Fall korrekt erneuert, sobald ein Symbol wieder in der Tabelle
erscheint.

---

## Frühere Version – „Open Time"-Spalte in der Futures-Orderhistory entfernt

Eine frühere Version der Futures-Orderhistory-Tabelle zeigte eine „Open Time"-Spalte an, die fälschlich
denselben Wert wie „Close Time" auswies. Grund: Die Börsen-Endpunkte, aus denen diese Tabelle gespeist wird,
liefern für einen geschlossenen Trade nachweislich keinen echten Eröffnungszeitpunkt, nur den Zeitpunkt der
schließenden Order.

**Fix**: Die Spalte wurde ganz entfernt, statt einen falschen Wert vorzutäuschen.
