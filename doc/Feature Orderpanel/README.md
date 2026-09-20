# Handoff: Orderpanel mit Risikoregeln (TradingView-Stil)

## Überblick
Ein kompaktes Order-Panel für eine Trading-App (Krypto-Futures, Beispielsymbol `ICPUSDT.P`), das Anfänger vor
Fehlern schützt: hinterlegte Handelsregeln rechnen Positionsgrösse bzw. Stop Loss automatisch aus dem Risiko
und blockieren Orders, die gegen die Regeln verstossen. Daneben ein Regel-Board, in dem der Nutzer seine
Regeln einstellt und die Prüfung der aktuellen Order live sieht.

## Über die Design-Dateien
Die Datei `Orderpanel.dc.html` in diesem Bundle ist eine **Design-Referenz in HTML** — ein Prototyp, der
Aussehen und Verhalten zeigt, **kein Produktionscode zum Kopieren**. Aufgabe ist, das Design in der
bestehenden Umgebung des Zielprojekts (React/Vue/Svelte/SwiftUI/Kotlin …) mit deren etablierten Patterns
und Libraries **nachzubauen**. Existiert noch keine Umgebung, wähle den passenden Stack (Empfehlung:
React + TypeScript) und implementiere dort.

## Fidelity
**High-fidelity.** Farben, Typografie, Abstände, Zustände und alle Berechnungen sind final und sollen
pixelgenau bzw. formelgenau übernommen werden (mit den Libraries/Tokens des Zielprojekts).

## Screens / Views

### 1. Order-Panel (linke Spalte, Breite 346px, fix)
**Zweck:** Order konfigurieren und senden.
**Layout:** Card, `background: #232532`, `border: 1px solid rgba(233,233,237,0.16)`, `border-radius: 12px`,
Schatten `shadow-lg`, `overflow: hidden`. Innenbereich unter den Tabs: `padding: 14px`,
`display: flex; flex-direction: column; gap: 13px`.

Reihenfolge der Blöcke von oben:
1. **Kopf** (`padding: 12px 14px 8px`): 22×22px Symbol-Chip (`border-radius: 6px`, Gradient 135° von #968ae0
   nach #5d5294), Symbolname 15px/500, Badge "Futures" (11px, Text #d2cefd, `1px solid #5d5294`,
   `border-radius: 5px`, `padding: 2px 6px`), rechts Phosphor-Icon `dots-three` 18px in #8b8d94.
2. **Verkaufen / Kaufen** (zwei Buttons, `gap: 8px`, `padding: 6px 14px 12px`): je `flex:1`,
   `padding: 9px 12px`, `border-radius: 8px`. Label 11.5px uppercase, `letter-spacing: .04em`;
   Preis 17px/500, tabular-nums. Verkaufen linksbündig, Kaufen rechtsbündig.
   Aktiv Kaufen: Border `#9184d9`, Fläche `#2b2741`, Text `#e7e5fe`.
   Aktiv Verkaufen: Border `oklch(0.70 0.14 25)`, Fläche `oklch(0.70 0.14 25 / .14)`,
   Text `oklch(0.88 0.08 25)`. Inaktiv: Border divider, Fläche `#292b31`, Text `#a0a2a9`.
   Bid = 2.734, Ask = 2.735 (Mock-Preise).
3. **Ordertyp-Tabs** Markt / Limit / Stop: Zeile mit `border-bottom: 1px solid divider`, je Button
   `flex:1`, `padding: 11px 0`, 13px; aktiv Text `#e9e9ed` + `border-bottom: 2px solid #9184d9`.
4. **Preisfeld** (nur bei Limit/Stop, Label "Limit-Preis" bzw. "Stop-Preis"): Label-Zeile 12px #a0a2a9
   links, rechts Hinweis `Ask ± N Pips` 11.5px. Feld: `background: #292b31`,
   `border: 1px solid divider`, `border-radius: 8px`, `padding: 9px 11px`, Input 15px ohne Rahmen,
   Suffix "USDT" 12px.
5. **Stop Loss**: Label mit Phosphor `shield-check` 14px in #b5abfc; rechts `N Pips · −X.XX %`.
   Feld wie oben (`padding: 7px 8px 7px 11px`) mit Unit-Button rechts (USDT ⇄ Pips).
   Fehlerzustand (SL-Pflicht verletzt): Border `oklch(0.70 0.14 25 / .6)`.
   Im Modus "SL berechnen" ist das Feld disabled und zeigt den berechneten Wert.
6. **Take Profit**: Label mit `target`-Icon; rechts `N Pips · R:1` bzw. `N Pips · +X.XX %`,
   grün `oklch(0.76 0.11 160)` wenn Regel erfüllt, sonst rot `oklch(0.78 0.13 25)`.
   Im Feld zwei Buttons: **"Regel"** (setzt TP auf das Regelminimum) und Unit-Button (USDT ⇄ Pips).
7. **Positionsgrösse**: Input zeigt je nach Einstellung **Lots** oder **Kosten in USDT** (siehe
   Erfahrungsstufe); Unit-Button im Feld schaltet um. Darunter Hinweiszeile mit `lock-simple`-Icon:
   "Lots folgen aus Risiko und Stop Loss" bzw. "Stop Loss folgt aus Risiko und Lots".
   Die Label-Zeile rechts zeigt die jeweils andere Einheit
   ("1 Lot = 100 Einheiten · Kosten X USDT" bzw. "X Lots · N Einheiten").
8. **Hebel**: Label-Zeile "Hebel" + `N× · max M×` (rot bei Verstoss), darunter
   `input[type=range]` 1–25, `accent-color: #9184d9`.
9. **Kosten/Ergebnis-Block**: `background: #292b31`, `border-radius: 8px`, `padding: 11px 12px`,
   `gap: 7px`, Zeilen 12.5px als Label/Wert-Paare (Wert 500, tabular-nums):
   Positionswert (USDT) · Kosten (Margin, USDT) · 1px Divider · Verlust am SL
   `−X USDT · −Y %` in Rot · Gewinn am TP `+X USDT · +Y %` in Grün · Guthaben (11.5px, gedämpft).
   Die Prozente beziehen sich auf das Guthaben.
10. **Blocker-Banner** (nur wenn gesperrt): Border `oklch(0.70 0.14 25 / .5)`, Fläche
    `oklch(0.70 0.14 25 / .10)`, `warning`-Icon, Titel "Order blockiert" + Begründungstext
    (alle verletzten Regeln, aneinandergereiht).
11. **Submit-Button**: volle Breite, `padding: 12px`, `border-radius: 10px`; Titel 15px/500
    ("Kaufen" / "Verkaufen" / "Order gesperrt"), Subzeile 11.5px
    `X Lots @ Preis · SL N Pips · TP M Pips`.
    Kaufen: `1px solid #9184d9`, Fläche #2b2741, Text #f5f4ff. Verkaufen: rote Entsprechung.
    Gesperrt: Border #3b3d44, Fläche #292b31, Text #8b8d94, `cursor: not-allowed`, kein Submit.
    Darunter eine Toast-Zeile (11.5px, zentriert) für "Order gesendet: …".

### 2. Regel-Board (rechte Spalte, `flex: 1 1 340px`, `min-width: 300px`, `max-width: 440px`)
**Zweck:** Regeln einmal einstellen; Prüfung der aktuellen Order live sehen.
Card wie links, `padding: 18px 18px 20px`, Titel "Meine Handelsregeln" 17px/500 + `sliders-horizontal`-Icon,
Intro-Absatz 12.5px #a0a2a9. Abschnitte durch `border-top: 1px solid divider`, `padding: 13px 0`:

1. **Erfahrungsstufe** — Segment Hobby / Profi (Pill-Buttons). Hobby ⇒ Grössenfeld zeigt Kosten in USDT,
   Profi ⇒ Lots. Hinweistext erklärt die aktive Stufe.
2. **Kein Trade ohne Stop Loss** — Titel + Erklärzeile, rechts Custom-Switch 38×22px
   (`border-radius: 11px`; an: Border #796cbf, Fläche #423a6a, Knopf 16px #d2cefd links 18px;
   aus: Border #3b3d44, Fläche #292b31, Knopf #6e7078 links 2px; `transition: left .15s ease`).
3. **Risiko pro Trade** — Titelzeile + Wert `0.4 % = 400.00 USDT` in #d2cefd; Range 0.1–2 step 0.1;
   Hinweis "Vom Guthaben. Anfänger: 0.3–0.5 %."; zwei Pills
   **"Lots berechnen"** / **"SL berechnen"** (Rechenrichtung) + erklärender Text.
4. **Mindestziel für den Gewinn** — Pills "Chance/Risiko" / "Preisänderung";
   im CRV-Modus drei Pills 2:1 / 3:1 / 4:1, im Prozent-Modus ein Zahlenfeld "% Preisänderung".
5. **Max. Hebel (Futures)** — Wert `N×` in #d2cefd, Range 1–25 step 1, Hinweis
   "Höhere Hebel lässt das Panel nicht zu."
6. **Prüfung dieser Order** — Kicker 11.5px uppercase `letter-spacing: .06em`, darunter Liste
   (`gap: 9px`): pro Regel `check-circle` (grün) oder `x-circle` (rot) 16px, Titel 12.5px,
   Detailzeile 11.5px gedämpft, bei Verstoss rechts Outline-Button **"Beheben"**, der den Auto-Fix
   ausführt (SL setzen / TP auf Minimum / Hebel auf Maximum kappen).

Pill-Button (überall): `flex:1`, `padding: 8px 10px`, `border-radius: 7px`, 12.5px;
aktiv Border #796cbf, Fläche #2b2741, Text #e7e5fe; inaktiv Border divider, transparent, Text #a0a2a9.
Unit-Button im Feld: Fläche #34363f, `1px solid divider`, Text #cfd0d5, `border-radius: 6px`,
11px, `padding: 4px 8px`.

Seiten-Container: `background: #161826`, `padding: 28px 24px 40px`, `display:flex; flex-wrap:wrap;
gap: 24px; align-items: flex-start; justify-content: center`.

## Interaktionen & Verhalten
- Seitenwahl (Kaufen/Verkaufen) kehrt alle Vorzeichen/Richtungsprüfungen um.
- Ordertyp: bei "Markt" verschwindet das Preisfeld, Entry = Ask (Kauf) bzw. Bid (Verkauf).
- Unit-Buttons bei SL, TP und Grösse schalten die **angezeigte und eingegebene Einheit** um; Eingaben
  werden in den internen Preis bzw. in Lots zurückgerechnet.
- Alle Zahlen aktualisieren live bei jeder Eingabe (kein Absenden nötig).
- Auto-Fix-Buttons ("Regel", "Beheben") schreiben gültige Werte in den State.
- Submit ist gesperrt, solange eine harte Regel verletzt ist; bei Erfolg erscheint eine Toast-Zeile
  (im Prototyp nur Text, im Produkt: echter Order-Call + Bestätigung).
- Fokus: `:focus-visible { outline: 2px solid #9184d9; outline-offset: 2px }`.
- Responsiv: Panel bleibt 346px, das Regel-Board schrumpft und umbricht unter das Panel.

## Rechenkern (verbindlich)
Konstanten/Einstellungen: `portfolio` (Guthaben USDT, Default 100 000), `lotSize` (Einheiten pro Lot,
Default 100), `pip` (Default 0.001), `riskPct` (Default 0.4), `maxLev` (Default 5),
`requireSl` (Default true), `level` ('hobby' | 'pro').

```
entry      = orderType === 'market' ? (buy ? ask : bid) : priceInput
riskAmount = portfolio * riskPct / 100
slDist     = buy ? entry - slPrice : slPrice - entry

sizeMode 'size':  units  = slDist > 0 ? riskAmount / slDist : 0
sizeMode 'sl':    slDist = units > 0 ? riskAmount / units : 0
                  slPrice = buy ? entry - slDist : entry + slDist

lots     = units / lotSize
notional = units * entry
lev      = max(1, leverageInput)
margin   = notional / lev              // "Kosten"
tpDist   = buy ? tp - entry : entry - tp
rr       = slDist > 0 ? tpDist / slDist : 0
profitPct= tpDist / entry * 100
gain     = tpDist * units
pips(d)  = round(abs(d) / pip)

// Eingabe im USDT-Modus des Grössenfelds:
lots     = (inputUSDT * lev) / entry / lotSize
// Eingabe in Pips (SL/TP):
slPrice  = buy ? entry - pips*pip : entry + pips*pip
tp       = buy ? entry + pips*pip : entry - pips*pip
```

Regelprüfungen (alle hart, jede sperrt den Submit):
1. `requireSl && slDist <= 0` ⇒ "Setze einen Stop Loss unter/über dem Einstieg …"
2. Mindestziel: CRV-Modus `rr >= minRR`, Prozent-Modus `profitPct >= minProfitPct`.
   Erforderlicher TP: `buy ? entry + slDist*minRR : entry - slDist*minRR` bzw.
   `entry * (1 ± minProfitPct/100)`.
3. `lev <= maxLev`
4. `margin <= portfolio` ⇒ "Kosten übersteigen dein Guthaben — weniger Lots oder höherer Hebel."

Formatierung: Locale `de-CH`, Preise 3 Dezimalstellen, Beträge 2, Lots 2, Pips ganzzahlig,
Prozente 2, tabular-nums für alle Zahlen.

## State
`side`, `orderType`, `price`, `slPrice`, `tpPrice`, `lots`, `leverage`,
`slUnit`/`tpUnit` ('price' | 'pips'), `sizeUnit` (null = aus `level` abgeleitet, sonst 'usdt' | 'lots'),
`sizeMode` ('size' | 'sl'), `targetMode` ('rr' | 'pct'), `minRR`, `minProfitPct`,
`level`, `riskPct`, `maxLev`, `requireSl`, `toast`.
Regeln sollten im Produkt pro Nutzer persistiert werden (Profil/Settings), Order-State nur lokal.
Preise (bid/ask) im Prototyp Mock — im Produkt aus dem Kurs-Stream.

## Design-Tokens (Nocturne)
Farben: bg `#161826`, surface `#232532`, text `#e9e9ed`, divider `rgba(233,233,237,0.16)`,
neutral-900 `#292b31`, neutral-800 `#34363f`, neutral-700 `#3b3d44`, neutral-600 `#6e7078`,
neutral-500 `#8b8d94`, neutral-400 `#a0a2a9`, neutral-300 `#cfd0d5`,
accent `#9184d9`, accent-900 `#2b2741`, accent-800 `#423a6a`, accent-700 `#5d5294`,
accent-600 `#796cbf`, accent-500 `#968ae0`, accent-400 `#b5abfc`, accent-300 `#d2cefd`,
accent-200 `#e7e5fe`, accent-100 `#f5f4ff`.
Semantisch: Verlust/Fehler `oklch(0.78 0.13 25)` (Flächen `oklch(0.70 0.14 25 / .10–.14)`,
Borders `oklch(0.70 0.14 25 / .5–.6)`), Gewinn/OK `oklch(0.76 0.11 160)`.
Kein reines Schwarz/Weiss; Akzent nur als Linie/Glow, nie als Vollfläche.
Typografie: Inter (Heading und Body), Gewichte 400/500 — Headings nie fetter als 500.
Grössen: 11px/11.5px (Meta), 12px/12.5px (Labels, Zeilen), 13px/13.5px (Regel-Titel),
15px (Inputs, Submit-Titel), 17px (Panel-Preise, Board-Titel).
Radien: 6px (Chips/kleine Buttons), 7px (Pills), 8px (Felder, Blöcke), 10px (Submit), 12px (Cards).
Abstände: 7/8/9/11/13/14/18/24/28px (Dichte 0.7×).

## Assets
Keine Bilddateien. Icons: **Phosphor Icons** (regular) — `dots-three`, `shield-check`, `target`,
`lock-simple`, `sliders-horizontal`, `warning`, `check-circle`, `x-circle`.
Im Zielprojekt die dort etablierte Icon-Library verwenden, wenn Phosphor nicht vorhanden ist.

## Dateien
- `Orderpanel.dc.html` — der vollständige HTML-Prototyp (Markup + Logik, inline gestylt).
- `PROMPTS.md` — vorgefertigte Prompts für Claude Code (schrittweise Umsetzung).
