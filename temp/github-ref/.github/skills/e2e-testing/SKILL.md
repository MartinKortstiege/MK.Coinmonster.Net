---
name: e2e-testing
description: "Playwright-Tests für die Wasserfurren-Projektsteuerung: Golden Master der bestehenden HTML-App, E2E-Abläufe, zwei Benutzer gleichzeitig (Konflikt, Live-Aktualisierung), Upload und Versionen, Konfiguration für CI, instabile Tests. Use when: Playwright, E2E, Golden Master, Snapshot, zwei Benutzer, flaky test, Browser-Test."
---
# E2E-Tests mit Playwright

Angepasst aus ECC `e2e-testing`.

## Aufbau

```
tests/e2e/
  golden-master/     Referenzwerte der bestehenden App
  ablaeufe/          Anmeldung, Register bearbeiten, Konflikt, Dokumente
  seiten/            Page Objects
  hilfen/            Test-Anmeldung, Testdaten laden
playwright.config.ts
```

## Golden Master der Altdatei

Ziel: Jeder Umbau liefert dieselben Werte wie heute.

- Die Altdatei im Repository enthält eingebettet nur Testdaten aus `testdaten/`, nie die Originaldaten.
- Zeit einfrieren, damit datumsabhängige Berechnungen stabil sind.
- Jedes Register über die Navigation (`[data-page]`) öffnen und den Inhalt von `#wrap` als Text festhalten.
- Exporte (CSV, HTML-Dokumente) ebenfalls als Referenz speichern.

```typescript
import { test, expect } from '@playwright/test';

test('Golden Master: alle Register', async ({ page }) => {
  await page.clock.setFixedTime(new Date('2026-06-30T10:00:00'));
  await page.goto('/legacy/Wasserfurren_Projektsteuerung.html');

  const seiten = await page.locator('[data-page]').evaluateAll(
    els => [...new Set(els.map(e => e.getAttribute('data-page')))]);

  for (const id of seiten) {
    await page.locator(`[data-page="${id}"]`).first().click();
    const text = await page.locator('#wrap').innerText();
    expect(text.replace(/\s+/g, ' ').trim()).toMatchSnapshot(`register-${id}.txt`);
  }
});
```

Referenzen nur mit Begründung im Pull Request aktualisieren (`npx playwright test --update-snapshots`).

## Zwei Benutzer gleichzeitig

```typescript
test('Konflikt: gleiches Feld zeigt Konfliktdialog', async ({ browser }) => {
  const anna = await (await browser.newContext()).newPage();
  const beat = await (await browser.newContext()).newPage();
  await anmelden(anna, 'Bearbeitung', 'anna');
  await anmelden(beat, 'Bearbeitung', 'beat');

  await oeffneDatensatz(anna, 'rechnungen', 'RG-26-001');
  await oeffneDatensatz(beat, 'rechnungen', 'RG-26-001');

  await feld(anna, 'betrag').fill('1200');
  await speichern(anna);
  await feld(beat, 'betrag').fill('1300');
  await speichern(beat);

  await expect(beat.getByTestId('konflikt-dialog')).toBeVisible();
});
```

Gleiches Muster für Live-Aktualisierung: Änderung bei Anna, Erwartung bei Beat ohne Neuladen.

## Regeln für stabile Tests

- Locator-Reihenfolge: `getByTestId` → `getByRole` → CSS. Kein XPath.
- Neue Elemente erhalten `data-testid`.
- Auf Bedingungen warten (`expect(...).toBeVisible()`, `waitForResponse`), nie `waitForTimeout`.
- Jeder Test legt seine Daten selbst an. Keine Abhängigkeit zwischen Tests.
- Test-Anmeldung nur gegen lokale Umgebung bzw. CI, nie gegen Produktion.

## Konfiguration

```typescript
import { defineConfig, devices } from '@playwright/test';

export default defineConfig({
  testDir: './tests/e2e',
  forbidOnly: !!process.env.CI,
  retries: process.env.CI ? 2 : 0,
  workers: process.env.CI ? 1 : undefined,
  reporter: [['html', { open: 'never' }], ['junit', { outputFile: 'playwright-results.xml' }]],
  use: {
    baseURL: process.env.BASE_URL ?? 'http://localhost:5000',
    trace: 'on-first-retry',
    screenshot: 'only-on-failure',
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'] } }],
});
```

Nur Chromium, um Pipeline-Minuten zu sparen. Weitere Browser bei Bedarf vor dem Go-Live.

## Instabile Tests

```bash
npx playwright test ablaeufe/konflikt.spec.ts --repeat-each=10
```

Häufige Ursachen: Wettlauf mit Rendering (auto-wartende Locator verwenden), Netzwerk (auf Antwort warten), Live-Aktualisierung (auf SignalR-Ereignis bzw. sichtbare Änderung warten). Quarantäne nur mit Bug in Azure Boards: `test.fixme(true, 'Instabil – Bug #123')`.

## In der Pipeline

- `npx playwright install --with-deps chromium`
- Variable `CI: 'true'` für den Testschritt setzen. Azure Pipelines setzt sie nicht selbst, die Konfiguration oben braucht sie aber.
- `playwright-results.xml` mit `PublishTestResults@2` (Format JUnit) veröffentlichen
- Bericht und Traces bei Fehlschlag als Pipeline-Artefakt hochladen
