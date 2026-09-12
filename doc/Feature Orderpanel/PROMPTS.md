# Prompts für Claude Code

Reihenfolge einhalten — jeder Prompt baut auf dem vorigen auf. `README.md` und
`Orderpanel.dc.html` liegen im gleichen Ordner und sollen dem Agenten als Referenz dienen.

---

## Prompt 0 — Kontext setzen (immer zuerst)

```
Ich gebe dir ein Design-Handoff-Paket: README.md (vollständige Spezifikation) und
Orderpanel.dc.html (HTML-Prototyp als Design-Referenz, KEIN Produktionscode).

Aufgabe: Baue dieses Orderpanel in unserem bestehenden Stack nach — mit unseren
vorhandenen Komponenten, Tokens und Patterns. Lies zuerst README.md komplett und
verschaffe dir einen Überblick über unser Repo (Ordnerstruktur, UI-Library,
State-Management, Test-Setup). Fasse dann in max. 10 Zeilen zusammen:
- wo die Feature-Dateien hingehören
- welche vorhandenen Komponenten du nutzt statt neu zu bauen
- was du anders als im Prototyp lösen würdest und warum
Warte auf mein OK, bevor du Code schreibst.
```

---

## Prompt 1 — Rechenkern + Regel-Engine (zuerst, testbar, ohne UI)

```
Implementiere den Rechenkern als reine, UI-freie Funktionen (TypeScript) nach dem
Abschnitt "Rechenkern (verbindlich)" in README.md:

- Typen: OrderDraft { side, orderType, price, slPrice, tpPrice, lots, leverage }
  und RuleSet { requireSl, riskPct, maxLev, minTarget: {mode:'rr'|'pct', rr, pct},
  sizeMode:'size'|'sl' } sowie Instrument { symbol, bid, ask, pip, lotSize, priceDecimals }
  und Account { balance }.
- evaluateOrder(draft, rules, instrument, account) liefert:
  entry, riskAmount, slPrice, slDist, slPips, units, lots, notional, margin,
  leverage, tpDist, tpPips, rr, profitPct, gain, gainPctOfAccount, requiredTp
  sowie checks: Array von { id, ok, label, detail, fix? } und blocked + blockReasons.
- Die vier harten Regeln exakt wie in README beschrieben, inklusive Auto-Fix-Werten
  (SL setzen, TP auf Minimum, Hebel auf Maximum kappen).
- Beide Rechenrichtungen: sizeMode 'size' (Lots aus Risiko+SL) und 'sl' (SL aus Risiko+Lots).
- Umrechnungen Pips <-> Preis und USDT(Kosten) <-> Lots als eigene Helfer.
- Keine Rundungsfehler durchschleifen: intern mit Zahlen rechnen, nur zur Anzeige runden.

Dazu Unit-Tests (unser Test-Runner) für: Long und Short, sizeMode beide Richtungen,
SL auf falscher Seite, CRV knapp unter/über Ziel, Prozent-Ziel-Modus,
Hebel über Maximum, Margin über Guthaben, lots aus USDT-Eingabe.
```

---

## Prompt 2 — Order-Panel UI

```
Baue die linke Spalte "Order-Panel" (Breite 346px) als Komponente, exakt nach dem
Abschnitt "1. Order-Panel" in README.md: Kopf, Verkaufen/Kaufen-Split, Ordertyp-Tabs,
Preis-, Stop-Loss-, Take-Profit- und Grössenfeld, Hebel-Slider, Kosten/Ergebnis-Block,
Blocker-Banner, Submit-Button mit Subzeile und Toast-Zeile.

Regeln für die Umsetzung:
- Alle Werte kommen aus evaluateOrder aus Prompt 1 — keine Rechenlogik in der UI.
- Nutze unsere Tokens/Theme-Variablen; die Hex-Werte im README sind die Zielwerte.
- Felder mit Einheiten-Button (SL/TP: USDT ⇄ Pips, Grösse: USDT ⇄ Lots) als eine
  wiederverwendbare NumberField-Komponente mit optionalem Suffix-Slot.
- Zahlen mit de-CH formatieren, tabular-nums, Dezimalstellen wie im README.
- Fehlerzustände: rote Feldrahmen genau an den im README genannten Feldern.
- Submit ist disabled, solange blocked true ist; Begründung im Banner.
- Tastaturbedienbar, :focus-visible Ring in Akzentfarbe, alle Felder mit Labels.
```

---

## Prompt 3 — Regel-Board UI

```
Baue die rechte Spalte "Regel-Board" nach Abschnitt "2. Regel-Board" in README.md:
Erfahrungsstufe (Hobby/Profi), Schalter "Kein Trade ohne Stop Loss", Risiko pro Trade
(Slider + Rechenrichtung), Mindestziel (CRV-Pills oder Prozentfeld), Max. Hebel (Slider)
und die Live-Prüfliste mit Beheben-Buttons.

- Die Prüfliste rendert direkt checks aus evaluateOrder; "Beheben" wendet check.fix an.
- Hobby/Profi steuert nur die Default-Einheit des Grössenfelds (USDT vs. Lots);
  der Einheiten-Button im Feld überschreibt sie für die laufende Order.
- Regeln über einen gemeinsamen Store/Context an beide Spalten anbinden und pro Nutzer
  persistieren (unser übliches Settings-Pattern); Order-Eingaben bleiben lokal.
- Layout: Panel fix 346px, Board flex 1 1 340px / min 300px / max 440px, Container
  flex-wrap mit gap 24px — bei schmaler Breite rutscht das Board unter das Panel.
```

---

## Prompt 4 — Echtdaten anbinden

```
Ersetze die Mock-Preise (bid 2.734 / ask 2.735) durch unseren Kurs-Stream und die
Instrument-Metadaten (pip, lotSize, priceDecimals, max. Börsen-Hebel) aus der API.
- Preis-Updates dürfen Eingaben des Nutzers nie überschreiben; nur Marktordern
  rechnen live mit dem neuen Entry.
- Guthaben/verfügbare Margin aus dem Konto-Endpoint.
- Submit ruft unseren Order-Endpoint; Lade-, Erfolgs- und Fehlerzustand am Button
  abbilden (Text statt Spinner-Only, Fehler im Banner-Stil des Blockers).
- Regelverstösse werden serverseitig nochmals geprüft; Client-Blockade ist nur UX.
```

---

## Prompt 5 — Abnahme

```
Gehe die Abnahme durch und liste Abweichungen mit Datei und Zeile:
1. Alle Zahlen im Panel stimmen mit den Formeln im README überein (rechne 3 Beispiele
   per Hand nach: Long mit SL 60 Pips, Short im Prozent-Zielmodus, Hebel 25x).
2. Jede der vier Regeln sperrt den Submit und nennt den Grund im Klartext.
3. Auto-Fix ("Regel", "Beheben") erzeugt immer einen regelkonformen Zustand.
4. Einheiten-Umschaltung bei SL, TP und Grösse ist verlustfrei (hin und zurück).
5. Hobby/Profi setzt die richtige Default-Einheit.
6. Farben, Radien, Schriftgrössen und Abstände entsprechen den Tokens im README.
7. Kontrast: Text mindestens 4.5:1, keine reinen Schwarz-/Weisswerte.
8. Tastaturbedienung und Fokus-Ringe vollständig; Screenreader-Labels an allen Feldern.
```
