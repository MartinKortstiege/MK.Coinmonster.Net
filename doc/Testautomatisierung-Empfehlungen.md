# Empfehlungen: Automatisierte Playwright-Tests und Tests gegen Demokonten

Stand 09.11.2026. **Status: Schritte 3 und 4 aus Abschnitt 9 sind umgesetzt (nicht committet), der Rest ist
Vorschlag.** Grundlage: Bestandsaufnahme des Repos,
die Konfiguration aus `.github.zip` (Projekt STWEG-Wasserfurren) und die unten verlinkten Quellen.

**Entscheidungen (08./09.11.2026):**
- Die Quellen liegen in einem **Azure-DevOps-Repo**. GitHub Actions entfallen.
- Die UI-Tests laufen **automatisch und autonom**, also ohne dass jemand daneben sitzt.
- Dafür gibt es eine **eigene Server-Instanz „E2E“ mit eigener Datenbank** neben Debug und Runtime.
- Die E2E-Instanz läuft auf **LaptopMK**. Das ist der Live-Rechner, er läuft rund um die Uhr; entwickelt wird dort
  nicht.
- **Auslöser ist ein Pull Request.** LaptopMK holt sich den Stand aus dem Repo, baut und testet.
- Die Sperre `DemoOnly` bekommt **nur die E2E-Instanz**, die Runtime bleibt unverändert.
- **Die E2E-Instanz läuft komplett in Docker** (`docker compose`: SQL Server, API, UI, Playwright). Auf LaptopMK in
  einer abgeschotteten WSL2-Distribution, auf dem Entwicklungsrechner mit Docker Desktop für manuelle Läufe.

---

## 0. Kurzfassung

- **Vieles ist schon da:** Es gibt eine Playwright-Suite (`e2e/`, Playwright 1.62.1, 7 Specs, Copytrading gegen
  Bybit Demo Trading und Bitget Demo), drei .NET-Projekte mit Live-Tests (`*.LiveTests`), die interne
  Pseudo-Börse „Simulator“ und den Skill `run-coinmonstermaui` für die MAUI-App.
- **Was fehlt, damit Agenten und Zeitpläne die Tests selbst ausführen können:**
  1. eine **isolierte Testumgebung** in Docker, die sich per Skript starten und stoppen lässt. Heute läuft die Suite
     gegen die Runtime-Instanz (`https://localhost:7301`), die auch echte API-Keys halten kann,
  2. **Skills und Agenten**, die einem Agenten erklären, wie er sie startet, ausführt, auswertet und repariert,
  3. ein **Auslöser**: eine Azure-Pipeline mit einem selbst gehosteten Agent auf LaptopMK, gestartet durch einen Pull
     Request. Auf dem Entwicklungsrechner manuell bzw. über den Agenten `tester`. Beide nutzen dasselbe Skript
     `tools/e2e/Run-E2E.ps1` und dieselben Container,
  4. **technische Sperren** gegen Live-Keys in der E2E-Instanz. Heute schützt nur Disziplin, siehe
     `doc/Local-Runtime.md`.
- **Aus dem Zip übernehmen:** den Agenten `tester` und den Skill `e2e-testing`, beide stark angepasst. Optional
  `build-reparatur` sowie `sicherheits-reviewer` mit `security-review`. Die übrigen Teile (Azure Boards, Cosmos DB,
  Entra, App Insights, xUnit/Testcontainers) passen nicht zu diesem Repo.
- **Neu dazu:** die offiziellen **Playwright Test Agents** (planner, generator, healer). Sie werden mit
  `npx playwright init-agents --loop=vscode` erzeugt und gehören zur installierten Playwright-Version.

| Was | Art | Ort | Priorität |
|---|---|---|---|
| `e2e-playwright` | Skill | `.claude/skills/e2e-playwright/` | 1 |
| `e2e-umgebung` (Docker, Start/Stop) | Skill + Skripte | `.claude/skills/e2e-umgebung/`, `tools/e2e/` | 1 |
| `boersen-demotests` | Skill | `.claude/skills/boersen-demotests/` | 2 |
| `tester` | Agent | `.github/agents/tester.agent.md` | 1 |
| `playwright-test-planner` / `-generator` / `-healer` | Agenten (generiert) | `.github/agents/` (von `init-agents`) | 2 |
| `AGENTS.md` mit Sicherheitsregeln | Instructions | Repo-Wurzel | 1 |
| `tools/e2e/Run-E2E.ps1` + `tools/e2e/docker/` (Compose, Dockerfiles, nginx) | Orchestrierung | `tools/e2e/` | 1 |
| `azure-pipelines-e2e.yml` + Agent-Pool auf LaptopMK | Auslöser nach PR | Repo-Wurzel, LaptopMK | 1 |
| Azure DevOps MCP-Server | Agenten lesen Pipeline-Läufe und Berichte | `.vscode/mcp.json` | 2 |
| `build-reparatur`, `sicherheits-reviewer` | Agenten (optional) | `.github/agents/` | 4 |

---

## 1. Ausgangslage im Repo

| Bereich | Bestand | Fundstelle |
|---|---|---|
| Playwright-Suite | 7 nummerierte Specs, ein Worker, keine Retries, geteilter Zustand (`e2e/.auth/state.json`). Szenario über `E2E_MASTER_EXCHANGE`/`E2E_CHILD_EXCHANGE` (Bybit→Bybit, Bybit→Bitget). Funding-Skript `fund-demo-accounts.js` | [e2e/README.md](../e2e/README.md), [e2e/playwright.config.ts](../e2e/playwright.config.ts) |
| Ziel der Suite | Runtime-Instanz `https://localhost:7301`, muss schon laufen. Reset-Token per `sqlcmd` aus `CryptoManager-Runtime`, weil SendGrid dort echte Mails schickt | [e2e/utils/db.ts](../e2e/utils/db.ts) |
| .NET-Tests | NUnit: Bots (356), Bots.Indicators, Charts (36), Server.Tests (EF InMemory, `FakeChildTradingClient`) | `*.Tests` |
| Live-Tests | `Bybit.LiveTests`, `Copytrading.LiveTests`, `Signals.LiveTests` – `[Explicit]`, Keys aus Umgebungsvariablen, nicht in CI | `CryptoManager.Net.Server/*LiveTests` |
| Simulator-Börse | Exchange `"Simulator"` mit eigenen Tabellen (`SimulatorOrder/Position/Balance`), Master- und Child-Rolle, ohne Börsenzugriff | `Copytrading/Simulator/*` |
| MAUI-App | `run-coinmonstermaui`: `driver.mjs` steuert WebView2 über CDP (Port 9333); Smoke-Tests in `e2e/maui` (`Run-E2E.ps1 -Maui`) | [CoinMonsterMaui.Net/.claude/skills/run-coinmonstermaui/SKILL.md](../CoinMonsterMaui.Net/.claude/skills/run-coinmonstermaui/SKILL.md) |
| CI | `dotnet.yml`: Build + `dotnet test CryptoManager.Net.Server.sln` auf `ubuntu-latest`, Deploy dev. Kein E2E. **Läuft in Azure DevOps nicht**, eine Pipeline-Definition (`azure-pipelines*.yml`) gibt es nicht | [.github/workflows/dotnet.yml](../.github/workflows/dotnet.yml) |
| Runtime-Skripte | `Start-Runtime.ps1`, `DeployServer.Runtime.ps1`, `DeployUi.Runtime.ps1`, `UpdateDatabase.Runtime.ps1`: publish, PID-Dateien, Start ohne Fenster. Gute Vorlage für die E2E-Instanz | Repo-Wurzel |
| Agenten-Konfiguration | `.claude/skills/` (`release-commit`, `trading-docs`), `.claude/settings.json`. Keine `.github/agents`, kein `AGENTS.md`, keine `copilot-instructions.md` | |

**Was bei der Bestandsaufnahme auffiel:**
- In [doc/Local-Runtime.md](Local-Runtime.md) steht: *„Both instances can hold real Bybit API keys and run
  Copytrading independently … a manual discipline, not something the app enforces.“* Die E2E-Suite registriert zwar
  einen eigenen Benutzer, aber sie teilt sich Prozess, Datenbank und Hintergrunddienste mit einer Instanz, die echte
  Copy Groups bedienen kann. Für einen **unbeaufsichtigten** Lauf ist das das größte Risiko.
- Die Suite wartet an mehreren Stellen fest (`waitForTimeout`, bis zu 35 s; `04-copy-execution.spec.ts`,
  `05-stop-copying.spec.ts`). Das kostet Laufzeit und macht die Tests instabil.
- Die Selektoren hängen an MudBlazor-Klassen (`utils/mud.ts`), `data-testid` gibt es nicht. Nach UI-Änderungen
  brechen solche Selektoren leicht. Hier hilft der Healer, besser sind aber stabile Test-IDs.

---

## 2. Bewertung der Zip-Konfiguration (STWEG-Wasserfurren)

| Element | Empfehlung | Begründung |
|---|---|---|
| `copilot-instructions.md` | **Muster übernehmen**, Inhalt neu | Gute Struktur (verbindliche Dokumente, Regeln, Agenten-Tabelle). Inhalt ist Wasserfurren/Azure DevOps. Hier als `AGENTS.md` mit den Trading-Sicherheitsregeln |
| Agent `tester` | **Übernehmen, anpassen** | Rolle passt genau. Anpassen: NUnit statt xUnit, Demo-/Live-Regeln, Berichtsformat beibehalten, Quarantäne mit Verweis auf ein Work Item in Azure Boards (falls du Boards nutzt) oder auf einen Eintrag in der Doku |
| Skill `e2e-testing` | **Übernehmen, umschreiben** | Regeln (Locator-Reihenfolge, kein `waitForTimeout`, Daten je Test, `--repeat-each`) sind gut. Golden Master und zwei Benutzer gibt es hier nicht. Dafür nötig: Umgebung, Szenarien, Demo-Sicherheit, MudBlazor-Hilfen |
| Agent `build-reparatur` | Optional, anpassen | Nützlich bei roten Builds. Die Befehle müssen auf die drei Solutions, das MAUI-TFM und gesperrte Build-Ausgaben angepasst werden |
| Agent `sicherheits-reviewer` + Skill `security-review` | Optional, anpassen | Lohnt sich hier (API-Keys, JWT, Secrets in `appsettings*.json`, siehe Abschnitt 8). Checkliste neu schreiben |
| Agent `CSharpExpert` | Weglassen | Generisch. Das eingebaute Agentenwissen und `doc/AI/Architecture.md` reichen |
| Agenten `planer`, `entwickler`, `reviewer` | Weglassen (vorerst) | Eng an Azure Boards, User Stories und den PR-Ablauf gebunden. Dieses Repo arbeitet mit Prompt-Dateien und dem Commit durch dich. Erst interessant, wenn du Boards und Pull Requests in Azure DevOps nutzen willst |
| Skill `csharp-testing` | Weglassen | xUnit, NSubstitute, Testcontainers mit Cosmos. Hier ist NUnit mit EF InMemory Standard |
| Skill `tdd-workflow` | Optional | Passt nur, wenn du testgetrieben arbeiten willst. Die Prompt-Dateien regeln das schon |
| Skill `dotnet-patterns` | Weglassen | Cosmos DB, Minimal APIs |
| Azure-Skills (`azure-diagnostics`, `-compliance`, `-storage`, `-resource-lookup`, `appinsights-instrumentation`, `entra-app-registration`) | Weglassen, später bei Bedarf | Erst relevant, wenn die Produktion nach Azure zieht (`doc/Production-Readiness.md`). Bei Übernahme die MIT-Lizenzdateien mitnehmen |
| `instructions/csharp.instructions.md` | Prüfen | Nur übernehmen, wenn die Regeln zum Stil dieses Repos passen |

Lizenz: Teile stammen aus ECC, github/awesome-copilot und microsoft/azure-skills, alle MIT. Wer übernimmt, legt die
Lizenzdatei dazu, wie im Zip.

---

## 3. Zielbild: vier Testebenen

```mermaid
flowchart LR
  subgraph Lokal["LaptopMK: Run-E2E.ps1 (Pipeline nach PR; lokal auch auf Zuruf)"]
    U[".NET Unit-/Integrationstests"]
    S["E2E-Sim: Playwright gegen E2E-Instanz mit Simulator-Konten"]
    D["E2E-Demo: bestehende Suite gegen Bybit/Bitget Demo"]
    A["Adapter-Demotests (.NET): je Börse Order, TP/SL, Close, Balance"]
  end
  subgraph Spaeter["Später"]
    M["MAUI: Playwright connectOverCDP auf WebView2"]
  end
  U --> S --> D
  A --> D
```

| Ebene | Was | Börse | Wo und wann |
|---|---|---|---|
| **E2E-Sim** | UI-Abläufe (Registrierung, API-Key „Simulator“, Copy Group/Link, Kopieren, Stop-Copying, Equityguard) gegen eine frische E2E-Instanz | keine (Exchange `"Simulator"`) | LaptopMK, bei jedem PR. Deterministisch, ohne Demo-Keys, schnell |
| **E2E-Demo** | die bestehende `e2e/`-Suite, Szenarien Bybit→Bybit und Bybit→Bitget | Demo-Konten | LaptopMK, nach PR (oder nachts, falls die Latenz der Runtime leidet) |
| **Adapter-Demotests** | dünne .NET-Tests je Börse gegen `IChildTradingClient`: Order, Teil-Close, TP/SL setzen, Close, Balance-Parsing (Bitget-Workaround), Positionsmodus | Demo-Konten | wie E2E-Demo. Fehler einer Börse lassen sich so ohne UI eingrenzen |
| **MAUI** | CoinMonsterMaui-Seiten (Markets, `/bots`) als Playwright-Tests über `connectOverCDP` | keine Orders | lokal, später. `driver.mjs` zeigt, dass der Zugriff klappt |

Die Simulator-Ebene ist der wichtigste Hebel für „autonom“: Sie braucht keine Secrets und keine Börse, hängt also
nicht von Demo-Konten, Guthaben oder Börsenlatenz ab. Sie kann deshalb bei jedem Lauf zuerst kommen. Die Demo-Ebene
läuft danach, wenn die Simulator-Ebene grün ist. Zu prüfen ist, ob die UI das Anlegen von „Simulator“-Keys erlaubt
(`ApiKeysController.IsSimulator`, Zeile 334) und ob der Simulator alle Abläufe der Specs 04–06 abdeckt.

---

## 4. Empfohlene Skills, Agenten und Werkzeuge

### 4.1 Skills

| Skill | Inhalt | Quelle |
|---|---|---|
| `e2e-playwright` | Umgebung starten (Verweis auf `e2e-umgebung`), Suite und einzelne Specs ausführen, Szenarien, Bericht und Traces lesen (`npx playwright show-report`), Regeln für stabile Tests, MudBlazor-Hilfen (`utils/mud.ts`), Konvention `data-testid`, Umgang mit instabilen Tests (`--repeat-each`), **Demo-Sicherheitsregeln** | Zip `e2e-testing` + `e2e/README.md` |
| `e2e-umgebung` | `Run-E2E.ps1`/`Stop-E2E.ps1` und `docker compose` (Abschnitt 5 und 7.2): bauen, starten, Sperre prüfen, testen, Berichte, aufräumen; Fehlerbilder (Docker läuft nicht, Port belegt, Migration schlägt fehl) | neu |
| `boersen-demotests` | .NET-Adapter-Demotests und Live-Tests ausführen (`dotnet test … --filter TestCategory=Demo`), Variablennamen, Funding, Aufräumen offener Demo-Positionen, Grenzen je Börse (Abschnitt 6) | neu, aus `SIGNAL_SMOKETEST.md` und den Live-Tests |
| `run-coinmonstermaui` | bleibt. Später ergänzen: Playwright-Fixture statt `driver.mjs` für wiederholbare Tests | vorhanden |
| optional: JKorf `bybit-net`, `bitget-net`, `cryptoclients-net` | Kompakte Anleitungen zu den Bibliotheken (Ergebnis-Typen, Shared APIs, Credentials). Hilfreich beim Schreiben der Adapter-Tests | [cryptoexchange-skills-hub](https://github.com/JKorf/cryptoexchange-skills-hub), vor Übernahme lesen |
| optional: `playwright-cli` | Token-sparsames Erkunden der UI durch Agenten (`playwright-cli install --skills`) | [microsoft/playwright-cli](https://github.com/microsoft/playwright-cli) |

### 4.2 Agenten

| Agent | Aufgabe | Werkzeuge | Grenzen |
|---|---|---|---|
| `tester` | Startet bei Bedarf die E2E-Umgebung, führt Unit-, E2E-Sim-, E2E-Demo- und Adapter-Tests aus, ordnet Fehler ein (Test / Testdaten / Umgebung / Produktivcode) und liefert einen festen Testbericht | read, edit, search, execute | ändert nur Test- und Testkonfigurationscode. Keine Live-Keys, keine Order außerhalb von Demo/Simulator, startet nie die Runtime-Instanz |
| `playwright-test-planner` | erkundet die App über einen Seed-Test und schreibt Testpläne nach `specs/*.md` | von Playwright generiert | Pläne für Abläufe mit Demo-Orders nur gegen die E2E-Instanz |
| `playwright-test-generator` | macht aus einem Plan Specs und prüft Selektoren live | von Playwright generiert | neue Specs bekommen das Szenario- und Aufräummuster der Suite |
| `playwright-test-healer` | spielt fehlschlagende Tests nach und schlägt Korrekturen vor (Locator, Warten, Daten) | von Playwright generiert | **schwächt keine Prüfungen ab** und überspringt keine Tests stillschweigend. Bei Specs mit Orders erst den Zustand auf dem Demo-Konto prüfen |
| optional `build-reparatur` | roten Build mit minimalen Änderungen reparieren | read, edit, search, execute | kein Refactoring, keine unterdrückten Warnungen |
| optional `sicherheits-reviewer` | OWASP-Prüfung: API-Keys, JWT, Secrets, Abhängigkeiten | read, search, execute | ändert nichts, gibt Secrets nie im Klartext aus |

Die Playwright Test Agents brauchen Playwright ≥ 1.56; im Repo ist 1.62.1 installiert. Laut Doku legt
`init-agents` Agent-Definitionen unter `.github/` an, dazu einen Seed-Test und den Ordner `specs/`. Weil die Suite
in `e2e/` liegt, muss beim Einrichten geprüft werden, wo die Dateien landen. VS Code findet Agenten nur unter
`.github/agents/` der Workspace-Wurzel. Nach jedem Playwright-Update die Definitionen neu erzeugen.

### 4.3 MCP-Server und CLI

- Die Test Agents bringen ihren eigenen MCP-Server mit (`playwright-test`, von `init-agents` eingetragen). Mehr ist
  für die Testschleife nicht nötig.
- **Playwright MCP** (`@playwright/mcp`) **oder** **Playwright CLI mit Skill**, nicht beides. Das Playwright-Team
  empfiehlt für Coding-Agenten die CLI, weil sie weniger Tokens verbraucht. MCP lohnt sich bei langen, explorativen
  Sitzungen. Für dieses Repo reicht die CLI.
- Falls MCP: `--isolated`, `--allowed-origins` nur auf `http://localhost:7400;http://localhost:7401` (die mit
  `-KeepRunning` veröffentlichten Ports). Laut Doku ist Playwright MCP *keine* Sicherheitsgrenze.
- **Kein MCP-Server mit Börsenzugriff.** Agenten erreichen Börsen nur über die Tests mit Demo-Keys.

### 4.4 Ablageorte

| Datei | VS Code (Copilot, lokal) | Claude Code |
|---|---|---|
| Skills `.claude/skills/<name>/SKILL.md` | ja (lokale Sitzungen lesen `.claude/skills`) | ja |
| Skills `.github/skills/<name>/SKILL.md` | ja | nein |
| Agenten `.github/agents/*.agent.md` | ja | nein (Claude: `.claude/agents/*.md`) |
| `AGENTS.md` | ja | über `CLAUDE.md` mit Verweis |

Weil das Repo schon `.claude/skills` nutzt und du beide Werkzeuge einsetzt, sollten **Skills in
`.claude/skills/`** liegen, **Agenten in `.github/agents/`**. Wird ein Agent auch in Claude Code gebraucht, kommt
ein schlanker Zwilling nach `.claude/agents/`. Der Skill-Name muss dem Ordnernamen entsprechen (Kleinbuchstaben,
Bindestriche), sonst lädt VS Code ihn still nicht.

---

## 5. Isolierte Testumgebung „E2E“ in Docker

**Warum:** Ein unbeaufsichtigter Lauf darf nie in derselben Instanz laufen, die echte Keys hat. Außerdem verlangt
der Skill `run-coinmonstermaui` ausdrücklich: *„Never start a server runtime yourself – its background services can
trade on real accounts.“* Die E2E-Instanz läuft auf LaptopMK direkt neben der Runtime. Sie darf deshalb technisch
keine Live-Keys verarbeiten können und keinen Zugriff auf Dateien oder Datenbank der Runtime haben.

**Entschieden 09.11.2026: Die E2E-Instanz läuft vollständig in Docker** (`docker compose`), auf LaptopMK wie auf dem
Entwicklungsrechner gleich. Gegenüber Prozessen unter einem eigenen Windows-Benutzer bringt das:
- Abschottung von Dateien, Profil und Datenbank der Runtime ohne Arbeit an NTFS- und SQL-Rechten,
- harte Grenzen für CPU und RAM (Schutz der Kopier-Latenz),
- eine leere Datenbank bei jedem Lauf,
- keine Werkzeuge, Browser oder Zertifikate pro Benutzer,
- Aufräumen mit einem Befehl.

**Machbarkeit (geprüft 09.11.):** Der Server hat keine Windows-Abhängigkeiten. Build und Tests liefen bisher schon auf
`ubuntu-latest`. Windows-spezifisch ist nur `Integrated Security` in den Connection-Strings; im Container wird das ein
SQL-Login. Die UI besteht aus statischen Blazor-WASM-Dateien. Für SQL Server und Playwright gibt es offizielle
Linux-Images.

### 5.1 Container

```mermaid
flowchart LR
  subgraph Netz["Docker-Netz cm-e2e (Projektname fest)"]
    sql["sql<br/>SQL Server 2022 Developer"]
    api["api<br/>CryptoManager.Net, ASPNETCORE_ENVIRONMENT=E2E<br/>Migrationen beim Start"]
    web["web<br/>nginx: UI auf :7401, Proxy :7400 → api"]
    tests["tests<br/>Playwright 1.62.1 + sqlcmd"]
  end
  api --> sql
  web --> api
  tests --> web
  tests --> sql
  api -. Demo-Börsen .-> Internet
  tests -. Funding Bybit Demo .-> Internet
```

| Container | Image / Build | Aufgabe | Grenze |
|---|---|---|---|
| `sql` | `mcr.microsoft.com/mssql/server:2022-latest`, `MSSQL_PID=Developer` (für Tests kostenlos) | Datenbank `CryptoManager-E2E` in einem anonymen Volume, das `down -v` löscht. `tmpfs` geht nicht, SQL Server braucht `O_DIRECT` | 3 GB, 2 CPUs |
| `api` | `api.Dockerfile`: `sdk:10.0` → `aspnet:10.0`, zusätzlicher Build-Kontext `bitunix` | Server auf `http://+:8080`. Die Migrationen spielt der vorhandene `MigrationManager` beim Start ein, ein eigener Container ist dafür nicht nötig | 1,5 GB, 2 CPUs |
| `web` | `web.Dockerfile`: UI publish → `nginx:alpine` | liefert die UI auf Port 7401 aus (SPA-Fallback) und leitet Port 7400 an `api:8080` weiter, inkl. WebSocket | 256 MB, 0,5 CPU |
| `tests` | `tests.Dockerfile`: `mcr.microsoft.com/playwright:v1.62.1-noble` + `mssql-tools18` | Playwright, Berichte in den eingehängten Ordner `e2e/runs/<Zeitstempel>` | 2 GB, 2 CPUs |

Die Dateien liegen unter `tools/e2e/docker/`: `compose.yml`, `compose.keep.yml`, drei Dockerfiles, `nginx.conf`
und die beiden UI-Konfigurationen. Dazu kommt eine `.dockerignore` an der Repo-Wurzel ohne `bin`, `obj`,
`node_modules`, `.git` und `.env`. Der Build-Kontext ist der Arbeitsstand bzw. der Checkout. Docker friert ihn beim
Build ein. Visual Studio oder die MAUI-App sperren dabei keine Build-Ausgaben.

**Bitunix.Net liegt außerhalb des Repos.** Die Server-Projekte verweisen auf `..\..\..\Bitunix.Net` (eigenes
GitHub-Repo `MK.Bitunix.net`). `compose.yml` reicht es als zusätzlichen Build-Kontext `bitunix` herein (Vorgabe
`../Bitunix.Net` neben diesem Repo, anders über `BITUNIX_NET_PATH`). Auf LaptopMK muss die Pipeline dieses Repo
deshalb mit auschecken.

### 5.2 Adressen, CORS und JWT

Der Browser läuft im Container `tests` und erreicht die App über `http://web:7401`. Für einen Blick von außen
(`-KeepRunning`) veröffentlicht `compose.keep.yml` dieselben Ports **nur auf `127.0.0.1`** des Rechners. Damit beide
Wege funktionieren, ohne Code zu ändern:

| Punkt | Festlegung |
|---|---|
| UI-Konfiguration | `appsettings.json` → `ApiAddress: http://web:7400/`, `WSAddress: ws://web:7400`. `appsettings.Local.json` → `http://localhost:7400/`. Die UI wählt `.Local.json` heute schon automatisch, wenn der Hostname `localhost` enthält (siehe `DeployUi.Runtime.ps1`). `SAME_HOST` geht nicht, weil `CryptoManager.Net.UI/Program.cs` (Zeile 107) Port 7300 fest einträgt |
| CORS | `CorsOrigins: "http://web:7401;http://localhost:7401"`. Mehrere Ursprünge mit `;` unterstützt `Program.cs` schon |
| JWT | Der Server prüft weder Issuer noch Audience (`JwtService`). Es reicht ein `JwtSecret`, das `Run-E2E.ps1` je Lauf zufällig erzeugt |
| Sicherer Kontext | `http://web:7401` ist für Chromium kein „secure context“, `localhost` schon. `utils/browser.ts` startet Chromium im Container deshalb mit `--unsafely-treat-insecure-origin-as-secure` für beide Ursprungsadressen (`E2E_SECURE_ORIGINS`) |
| HTTPS | nicht nötig, alles bleibt im Docker-Netz bzw. auf `127.0.0.1` |

### 5.3 Konfiguration der E2E-Instanz

| Punkt | Festlegung |
|---|---|
| Umgebung | `ASPNETCORE_ENVIRONMENT=E2E`, neue `appsettings.E2E.json` ohne Secrets |
| Datenbank | `Server=sql;Database=CryptoManager-E2E;User Id=sa;Password=…;TrustServerCertificate=True`. Das SA-Passwort erzeugt `Run-E2E.ps1` bei jedem Lauf zufällig und gibt es nur als Umgebungsvariable weiter |
| Mail | SendGrid-Key leer, der Mail-Sender protokolliert dann den Link. Das Reset-Token liest `utils/db.ts` weiter per `sqlcmd`, im Container mit SQL-Login statt Windows-Anmeldung (`E2E_DB_SERVER`, `E2E_DB_USER`, `E2E_DB_NAME`, Passwort über `SQLCMDPASSWORD`) |
| Telegram | ausdrücklich leer. Die Basis-`appsettings.json` enthält den Live-Bot (Abschnitt 8), sonst würde jeder E2E-Start dorthin melden |
| TradingView | aus |
| Börsen | alle wie Basis-Config (Marktdaten u. a. Binance für die MAUI-Watchlist); Trading per DemoOnly-Guard nur Demo/Simulator |
| Limits | `Copytrading:DailyLinkTradeLimit` klein (z. B. 50) |
| Suite | `E2E_BASE_URL=http://web:7401`. Neues Playwright-Projekt `sim` (Simulator-Konten) neben `demo` |
| Demo-Keys | nur als Umgebungsvariablen in `api` und `tests`, nie in Dateien oder Images |

**Sperre gegen Live-Keys – nur in der E2E-Instanz (entschieden 08.11.):**
- Neue Option `Testing:DemoOnly`, Vorgabe `false`. Gesetzt wird sie **nur** in `appsettings.E2E.json`.
  `appsettings.Runtime.json` und `appsettings.Production.json` setzen sie nicht. Die Runtime verhält sich also genau
  wie heute, obwohl sie dieselbe Server-DLL nutzt.
- Wirkung bei `true`:
  - `ApiKeysController` (Anlegen, Ändern, Prüfen) lehnt Keys ab, deren Environment nicht nach Demo aussieht. Geprüft
    wird per Positivliste (`demo`, `test`, `sandbox`, `paper` im Namen). Ein „alles außer `live`“ würde regionale
    Live-Umgebungen wie `eu` oder `us` durchlassen. Exchange „Simulator“ bleibt erlaubt.
  - `DemoOnlyChildTradingClientFactory` und `DemoOnlyMasterEventSourceFactory` werfen bei einem Live-Key. Sie
    werden nur registriert, wenn die Sperre aktiv ist. Im Container kann die Instanz die Runtime-Datenbank zwar gar
    nicht erreichen. Die Sperre bleibt trotzdem die letzte Sicherung, falls doch einmal Live-Keys in die
    E2E-Datenbank gelangen.
  - Beim Start schreibt der Server „E2E: nur Demo/Simulator“ ins Log.
- Umgesetzt 09.11.2026: `CryptoManager.Net/Safety/` und `Safety/DemoOnlyGuardTests.cs` (Positivliste, Vorgabe aus,
  beide Fabriken, `ApiKeysController.AddAsync`).
- Testseitig zusätzlich: Vor jeder Order prüft ein Helper, dass das Environment `demo`/`testnet` ist bzw. der Host
  `api-demo.bybit.com` (in `bybit-client.ts` schon so).

---

## 6. Tests gegen Demokonten echter Börsen

### 6.1 Börsen

| Börse | Umgebung | Gesicherte Fakten | Im Repo |
|---|---|---|---|
| **Bybit** | Demo Trading | REST `https://api-demo.bybit.com`. Privater WS `wss://stream-demo.bybit.com`; öffentliche Daten kommen vom Mainnet-Stream. WS-Trade wird nicht unterstützt. Key wird im Mainnet-Konto unter „Demo Trading“ erzeugt (eigene UID). Guthaben per `POST /v5/account/demo-apply-money` (1 Anfrage/Minute, USDT max. 100 000 je Anfrage). Orders bleiben 7 Tage sichtbar. Standard-Ratelimit, nicht erhöhbar. Nicht jeder Endpunkt ist verfügbar | e2e-Suite, `fund-demo-accounts.js` |
| Bybit | Testnet | eigene Plattform `testnet.bybit.com` mit eigenen Preisen. Laut Bybit ergibt Demo Trading *im* Testnet keinen Sinn | `SIGNAL_SMOKETEST.md` und die Live-Tests sprechen von „Testnet“ |
| **Bitget** | Demo | wird über das Environment `demo` aus CryptoClients.Net angesprochen. Konto ist vorfinanziert (laut `e2e/README.md`). Protokolldetails habe ich nicht unabhängig geprüft | e2e-Szenario Bybit→Bitget, nur Child |
| Binance | Testnet/Demo | Binance.Net unterstützt eine Testnet-Umgebung. Details zu Futures-Demo habe ich nicht verifiziert | Backtests nutzen nur das Datenarchiv |
| weitere | je nach Bibliothek | `GET /exchanges` liefert `ApiEnvironments` je Börse (`ExchangesController`, Zeile 77) | – |

**Empfehlung:** Für Bybit überall **Demo Trading** verwenden: Mainnet-Preise, realistische Liquidität, und die
Suite nutzt es schon. Die Live-Tests und `SIGNAL_SMOKETEST.md` daraufhin prüfen und angleichen.

### 6.2 Regeln für Demo-Läufe

1. **Eigene Demo-Konten nur für Automatisierung.** Nicht dieselben wie bei manuellen Tests, sonst stören offene
   Positionen die Prüfungen.
2. **Ein Lauf je Konto gleichzeitig.** Auf LaptopMK sorgt der eine Agent dafür: Weitere Läufe warten in der
   Warteschlange. Auf dem Entwicklungsrechner andere Demo-Konten nehmen oder nur `-Suite Sim` (Abschnitt 7.6).
3. **Kleine Ordergrößen** (heute `E2E_ORDER_SIZE_USDT=15`) und eine harte Obergrenze im Test-Helper.
4. **Aufräumen in `globalTeardown`:** Alle offenen Demo-Positionen und Orders der Testkonten schließen, auch nach
   einem Abbruch. Heute macht das `07-cleanup`, das bei einem Abbruch in 04–06 nicht läuft.
5. **Funding vor dem Lauf** (`fund-demo-accounts.js`, idempotent).
6. **Positionsmodus festlegen** (One-Way) und am Anfang prüfen.
7. **Keine festen Wartezeiten.** Auf Zustände pollen (`expect.poll`, `toPass`). Die 35-s- und 10-s-Wartezeiten in 04/05
   ersetzen.
8. **Ergebnisse protokollieren**, ohne Keys: Symbol, Ordergröße, Latenz Master→Child. So werden Ausreißer in den
   nächtlichen Läufen sichtbar.

### 6.3 Einheitliche Namen für die Keys

Heute gibt es drei Schemata: `Bybit_API_KEY_TEST01_DEMO`, `BYBIT_API_KEY_MASTER`/`_CHILD` und
`BITGET_API_KEY_TEST01_DEMO`. Vorschlag für alle Ebenen:

```
CM_DEMO_<BÖRSE>_<ROLLE>_KEY / _SECRET / _PASSPHRASE
z. B. CM_DEMO_BYBIT_MASTER_KEY, CM_DEMO_BITGET_CHILD_PASSPHRASE
```

`scenario.ts` und die Live-Tests lesen dann dieselben Namen. Für eine Übergangszeit können sie die alten Namen als
Fallback lesen.

### 6.4 Standort

Die Läufe kommen von LaptopMK, also von deinem Internetanschluss in CH. Damit entfällt das Problem gehosteter
Build-Agenten in US-Rechenzentren, deren IP-Adressen Bybit und Binance.com sperren. Ein von Microsoft gehosteter
Azure-DevOps-Agent kommt für die Demo-Ebenen deshalb nicht in Frage. Zu beachten ist nur, dass ein aktives VPN mit
Ausgang in einem gesperrten Land die Demo-Läufe genauso scheitern lässt.

---

## 7. Ausführung: autonom auf LaptopMK, manuell auf dem Entwicklungsrechner

### 7.1 Überblick

```mermaid
flowchart LR
  Dev["Entwicklungsrechner<br/>Commit + Push, Pull Request"] --> ADO["Azure DevOps<br/>Repo + Pipeline"]
  ADO -- "Build-Validierung (optional)" --> Agent["LaptopMK: Pipeline-Agent (Linux)<br/>in eigener WSL2-Distribution cm-e2e"]
  Agent --> Run["Run-E2E.ps1 → docker compose<br/>build → sql/api/web → tests"]
  Run --> Res["Ergebnisse in Azure DevOps<br/>Tests-Reiter, Artefakt mit Report/Traces"]
  Res --> Tester["Agent tester auf dem Entwicklungsrechner<br/>liest Lauf per Azure DevOps MCP, ordnet Fehler ein, Healer"]
  Local["Entwicklungsrechner: Docker Desktop<br/>Run-E2E.ps1 gegen den Arbeitsstand"] --> Tester
  Runtime["LaptopMK: Runtime 7300/7301<br/>(Live, Windows, unverändert)"]
```

| Ort | Docker | Was | Auslöser | KI beteiligt |
|---|---|---|---|---|
| **LaptopMK** | Docker Engine in einer eigenen WSL2-Distribution | Pipeline-Agent, E2E-Container (Sim + Demo) | Pull Request, optional nachts | nein, deterministisch |
| **Entwicklungsrechner** | Docker Desktop (WSL2 mit Ubuntu ist schon vorhanden, Docker noch nicht) | dieselben Container gegen den Arbeitsstand; Agent `tester` wertet Läufe aus, Healer korrigiert Testcode | du, auf Zuruf | ja |

LaptopMK führt nur aus, was im Repo steht. Dort laufen weder KI noch Entwicklung.

### 7.2 Ablauf von `tools/e2e/Run-E2E.ps1`

Das Skript läuft unter Windows PowerShell 5.1 und PowerShell 7, also auch in der Linux-Distribution auf LaptopMK
(dort mit `pwsh`). Die eigentliche Arbeit macht `docker compose`.

```
Run-E2E.ps1 [-TestArgs <Spec/--grep …>] [-ReportDir <Pfad>] [-KeepRunning] [-NoTests]
```

1. **Sperre:** Läuft das Compose-Projekt `cm-e2e` schon, bricht das Skript ab. Ein Lauf je Rechner.
2. **Geheimnisse:** zufälliges SA-Passwort und `JwtSecret` erzeugen. Die Demo-Keys reicht `compose.yml` aus der
   Umgebung durch. Alles nur als Umgebungsvariablen, nie in Dateien.
3. **Bauen:** `docker compose build`. Der Build-Kontext ist der Arbeitsstand (Entwicklungsrechner) bzw. der Checkout
   (Pipeline). Der NuGet-Cache liegt als BuildKit-Cache vor, damit Folgeläufe schnell sind.
4. **Starten:** `docker compose up -d --wait web` startet `sql`, `api` und `web` und wartet, bis `web` die UI
   ausliefert und die API antwortet (Zeitlimit 5 Minuten).
5. **Sperre prüfen:** Steht im `api`-Log nicht „E2E: nur Demo/Simulator“, bricht das Skript ab, bevor ein Test
   läuft.
6. **Testen:** `docker compose run --rm tests` mit `-TestArgs` (ohne Angabe die ganze Suite). Berichte (HTML, JUnit,
   JSON, Traces) und das `api`-Log landen in `-ReportDir`, Vorgabe `e2e/runs/<Zeitstempel>`. Sobald das
   Simulator-Szenario steht (Schritt 5 in Abschnitt 9), kommen `-Suite Sim|Demo|All` als Kurzform dazu.
7. **Aufräumen:** Danach `docker compose down -v`. Container, Netz und Datenbank sind weg. Bei `-KeepRunning` bleibt
   alles stehen, und `compose.keep.yml` veröffentlicht `127.0.0.1:7401` (UI) und `127.0.0.1:7400` (API) zum Ansehen
   im Browser. `globalTeardown` für offene Demo-Positionen folgt mit dem Härten der Suite.
8. **Bericht:** `summary.md` (bestanden, fehlgeschlagen, instabil, Dauer, je Fehler Spec und Meldung). Exit-Code des
   Playwright-Laufs.

Manuell auf dem Entwicklungsrechner:
```powershell
./tools/e2e/Run-E2E.ps1 -TestArgs tests/01-auth.spec.ts   # nur Registrierung/Login, ohne Börse
./tools/e2e/Run-E2E.ps1 -KeepRunning                      # ganze Suite, danach http://localhost:7401 im Browser
./tools/e2e/Run-E2E.ps1 -NoTests                          # nur die Instanz starten, z. B. für die Playwright-Agenten
./tools/e2e/Run-E2E.ps1 -Headed -SlowMo 500 -TestArgs tests/01-auth.spec.ts   # sichtbarer Browser auf diesem Rechner
./tools/e2e/Stop-E2E.ps1                                  # beendet eine mit -KeepRunning/-NoTests gestartete Instanz
```

**UI ansehen:** Mit `-Headed` läuft Playwright nicht im Container, sondern auf dem Rechner selbst, mit sichtbarem
Chromium. Die App bleibt in Docker; `compose.keep.yml` veröffentlicht dafür UI, API und SQL Server (für
`utils/db.ts`) nur auf `127.0.0.1`. `-SlowMo` verlangsamt jede Aktion. Unabhängig davon nimmt jeder Lauf ein Video je
Spec auf (`videos/` im Berichtsordner), auch in der Pipeline auf LaptopMK.

**MAUI-App gegen die E2E-Instanz:** `./tools/e2e/Use-MauiWithE2E.ps1` (bei laufender Instanz und beendeter App)
sichert `%APPDATA%\CoinMonsterMaui.Net\AppSettings.json` und stellt `ServerUrl` auf `http://127.0.0.1:7400` sowie
`ConnectionMode` auf `ServerAccount`. So laufen Orders über den E2E-Server und seine Sperre. Im Modus `Standalone`
gingen sie mit dem lokal gespeicherten Key direkt an die Börse. `-Restore` spielt die Sicherung zurück. Bewusst
`127.0.0.1` statt `localhost`: `localhost` löst unter Windows zuerst nach `::1` auf, dort lauschen die
veröffentlichten Docker-Ports nicht, Anfragen hängen dann bis zum Timeout. `bots.db`/`backtest.db` bleiben die
echten Daten der App.

**MAUI-Tests (umgesetzt 10.11.):** `./tools/e2e/Run-E2E.ps1 -Maui` baut die App, startet die Instanz, schaltet die
App per `Use-MauiWithE2E.ps1` um, wartet auf den Binance-Symbolimport und führt `e2e/maui` mit
`playwright.maui.config.ts` aus (Playwright `connectOverCDP` auf WebView2, Port 9334). Danach werden die
Einstellungen zurückgespielt und die Instanz beendet. Die Fixture verweigert den Start, wenn die App läuft oder nicht
auf `http://127.0.0.1:7400` im Modus `ServerAccount` zeigt. Die Tests sind rein lesend (Markets, Symbol-/
Intervallwechsel, DCA-Seite, Konfiguration ins Panel laden, Konto): kein Speichern, Löschen, Backtest oder Order.
Videos gibt es hier nicht, dafür einen Screenshot je Test im HTML-Bericht.

**Abnahmetests (`@abnahme`):** `./tools/e2e/Run-E2E.ps1 -Maui -Acceptance -TestArgs 02-abnahme` führt zusätzlich
Abnahmen aus, die in die echte `bots.db` schreiben (Optimierungs-Job, Vergleichs-Backtests), z. B. Y4 (DCA-19). Vorher
legt das Skript einmal pro Tag `bots.before-e2e-<Datum>.db` an. `E2E_MAUI_EFFORT=Schnell` verkürzt den Lauf,
`E2E_MAUI_REUSE_LAST_JOB=1` prüft nur den letzten passenden Job erneut.

**Y5 (DCA-20):** `e2e/maui/03-levels-y5.spec.ts` prüft die Chart-Gruppe „Volumenprofil“ (POC Vortag/Vorwoche, die
Schalter werden zurückgestellt) und Bedingungen auf POC/Anchored VWAP im Panel (wieder entfernt). Mit `-Acceptance`
läuft dazu ein 30-Tage-Backtest BTCUSDT mit „Kurs über poc(day)@1h“ und „Kurs über avwap(ath)@1h“ (lädt beim ersten
Mal die 1h-Archivdateien, wird nicht gespeichert).

**Y6 (DCA-21):** `e2e/maui/04-level-tp-y6.spec.ts` schaltet im Panel „TP am Level“ ein, wendet die Korrekturen an (Stop
Loss, regulärer TP), prüft die Häkchen und die Vorschau (Level-Linien, beschrifteter TP) und schaltet den Baustein
wieder ab. Mit `-Acceptance` dazu ein 30-Tage-Backtest mit „Ohne Level: Prozent-TP“ und dem Ergebnisabschnitt.

**Y7 (DCA-22):** `e2e/maui/05-level-sl-y7.spec.ts` schaltet im Panel „SL am Level“ und „Einstand“ ein, wendet die
Korrekturen an, prüft die Karte und die Vorschau („SL · …“ bzw. „Kein SL-Level hinter der Leiter – kein Start“) und
schaltet den Baustein wieder ab. Schalter und Korrekturen klicken die Specs 04/05 per `expect.poll` (direkt nach
„Dynamisch“ sind die Schalter kurz gesperrt, und eine Korrektur kann beim Neuzeichnen verschwinden). Die Jahresabnahme
läuft als [Explicit]-Test `AcceptanceY6Tests.LevelStopAndBreakEven_AgainstStatic_BtcUsdt_OneYear` auf der App-`backtest.db`.

**Y8 (DCA-23):** der zweite Test in `e2e/maui/05-level-sl-y7.spec.ts` wählt „Leiter bis zum Level“, prüft die
Mindestabdeckung und in der Vorschau, dass alle MOs über dem Stop liegen („SL · … · Leiter bis zum Level“ bzw. „Leiter passt
über kein Level“), und stellt „Leiter fest“ zurück. Jahresabnahme Long und Short:
`AcceptanceY6Tests.LadderToLevel_LongAndShort_BtcUsdt_OneYear`.

**Y9 (DCA-24):** `e2e/maui/06-level-retest-y9.spec.ts` schaltet „Einstieg nach Level-Retest“ ein, prüft die Vorgaben (Wochen-VWAP,
240 Kerzen, 0,1 %), den Schalter „Nur impulsiver Durchbruch“ und die Zeile „Wirksam“, und schaltet ihn wieder ab. Jahresabnahme:
`AcceptanceY6Tests.LevelRetest_AgainstImmediateStart_BtcUsdt_OneYear`.

### 7.3 Auslöser in Azure DevOps

- Bei **Azure Repos** wird die Auslösung durch einen PR nicht im YAML (`pr:`) festgelegt, sondern als
  **Branch-Policy „Build Validation“** auf `main`. Die Pipeline baut und testet dann den Merge-Stand des PR. Das
  Ergebnis erscheint direkt im PR.
- **Entschieden 08.11.: nur anzeigen** (Policy optional). Ein Demo-Lauf dauert 30–60 Minuten und hängt von der Börse
  ab. Ein Börsenproblem soll den Merge nicht blockieren.
- Zusätzlich möglich:
  - ein Lauf nach dem Merge auf `main` (`trigger: main`),
  - ein nächtlicher Lauf (`schedules`, nur wenn sich etwas geändert hat).
- Es gibt **einen** Agent, also immer nur einen Lauf gleichzeitig. Weitere warten in der Warteschlange.
- Kosten: Nach meinem Kenntnisstand enthält Azure DevOps für private Projekte einen selbst gehosteten Parallel-Job ohne
  Minutenbegrenzung kostenlos. Vor dem Einrichten in den Organisationseinstellungen prüfen.

Skizze (nur zur Veranschaulichung, wird erst nach deinem OK angelegt):

```yaml
# azure-pipelines-e2e.yml – PR-Auslösung über Branch-Policy "Build Validation" auf main
trigger: none
pool:
  name: LaptopMK-E2E
variables:
  - group: e2e-demo            # geheime Demo-Keys, CM_DEMO_*
jobs:
  - job: e2e
    timeoutInMinutes: 90
    steps:
      - checkout: self
        clean: true
        fetchDepth: 1
      - pwsh: ./tools/e2e/Run-E2E.ps1 -Suite All -ReportDir "$(Build.ArtifactStagingDirectory)"
        env:                     # geheime Variablen müssen explizit gemappt werden
          CM_DEMO_BYBIT_MASTER_KEY: $(CM_DEMO_BYBIT_MASTER_KEY)
          CM_DEMO_BYBIT_MASTER_SECRET: $(CM_DEMO_BYBIT_MASTER_SECRET)
          # … weitere Demo-Keys
      - task: PublishTestResults@2
        condition: always()
        inputs:
          testResultsFormat: JUnit
          testResultsFiles: '$(Build.ArtifactStagingDirectory)/**/junit.xml'
      - publish: $(Build.ArtifactStagingDirectory)
        artifact: e2e-report
        condition: always()
```

### 7.4 Docker auf LaptopMK und Sicherheit auf dem Live-Rechner

Eine Pipeline führt Code aus dem Repo aus, bei einem PR auch Code aus dem PR-Branch. Wer Docker steuern darf, hat
praktisch Administratorrechte über alles, was der Docker-Host sieht. Deshalb bekommt die E2E-Umgebung auf LaptopMK
ihren **eigenen, abgeschotteten Docker-Host**:

- **Eigener lokaler Windows-Benutzer** `svc-cm-e2e` ohne Administratorrechte (entschieden 08.11.). Die Runtime läuft
  unter deinem persönlichen Microsoft-Konto, getrennt davon.
- **Eigene WSL2-Distribution `cm-e2e`** (Ubuntu), registriert unter `svc-cm-e2e`. Darin laufen die Docker Engine und
  der Azure-Pipelines-Agent für Linux als `systemd`-Dienste. Deine vorhandene Ubuntu-Distribution bleibt unberührt.
- **`/etc/wsl.conf` der Distribution:**
  - `[automount] enabled=false`: Die Windows-Laufwerke sind nicht eingehängt. Container und Agent sehen weder den
    Runtime-Ordner noch dein Profil noch User-Secrets.
  - `[interop] enabled=false`: Aus Linux lassen sich keine Windows-Programme starten.
  - `[boot] systemd=true`.
- **`.wslconfig` von `svc-cm-e2e`** begrenzt die VM: `memory=8GB`, `processors=6`. Dazu kommen die Grenzen je
  Container (Abschnitt 5.1). Ein Lauf nutzt damit höchstens etwa ein Viertel von LaptopMK.
- **Netz:** Die Container veröffentlichen in der Pipeline keine Ports. Zusätzlich eine Windows-Firewall-Regel, die
  aus dem WSL-Netz Verbindungen zu SQL Server (1433) und zur Runtime (7300/7301) blockiert.
- **Demo-Keys** nur in der geheimen Variablengruppe `e2e-demo`. Nie in Logs ausgeben, nie Live-Keys dort ablegen.
- **Agent-Pool** nur für diese eine Pipeline freigeben. Nur deine Branches im privaten Projekt, keine Forks.
- `DemoOnly` in der E2E-Instanz (Abschnitt 5.3) als letzte Sicherung.

**Beim Einrichten zu prüfen:** WSL hält eine Distribution nur am Leben, solange sie benutzt wird, und startet nicht
von selbst mit Windows. Vorgesehen ist eine geplante Aufgabe beim Systemstart unter `svc-cm-e2e` („unabhängig von der
Anmeldung“), die die Distribution startet und offen hält. Dazu `vmIdleTimeout` in `.wslconfig`. Ob das mit der
installierten WSL-Version ohne angemeldeten Benutzer zuverlässig läuft, zeigt erst ein Test auf LaptopMK.

**Rückfallvariante**, falls WSL ohne Anmeldung nicht stabil läuft: Docker Desktop unter deinem Konto, das wegen der
Runtime ohnehin angemeldet ist, und der Windows-Agent unter `svc-cm-e2e` in der Gruppe `docker-users`. Das ist
einfacher, aber schwächer abgeschottet: Docker Desktop hängt die Windows-Laufwerke ein, ein Container könnte also
Dateien der Runtime einbinden. Vertretbar nur, weil allein du PRs erstellst.

### 7.5 Auswirkungen auf den Live-Betrieb

Die Runtime kopiert rund um die Uhr. Hardware von LaptopMK (Stand 09.11.):

| Komponente | Wert |
|---|---|
| CPU | Intel Core i7-13700H: 14 Kerne (6 Performance, 8 Effizienz), 20 Threads |
| RAM | 32 GB |
| Grafik | 128 MB, für die Tests ohne Bedeutung: Chromium läuft im Container ohne Bildschirm |

- Ein Lauf braucht etwa 3–4 GB RAM (SQL Server ~2 GB, API ~1 GB, Chromium ~1 GB). Die WSL-VM ist auf 8 GB und 6
  Kerne begrenzt.
- Am meisten fordert der erste Build. Danach greift der Docker-Cache.
- Vor dem ersten Lauf im Task-Manager notieren, wie viel CPU und RAM die beiden `dotnet`-Prozesse der Runtime im
  Alltag belegen.
- Nach den ersten Läufen im Runtime-Log prüfen, wie lange ein Master-Trade bis zur Kopie während eines Laufs braucht,
  im Vergleich zu sonst. Das Ergebnis hier nachtragen. Steigt die Latenz spürbar: Grenzen enger setzen, im PR nur die
  Sim-Ebene, die Demo-Ebene nachts.
- Speicherplatz: Images und Build-Cache brauchen einige GB. Ein wöchentliches `docker system prune` in der Pipeline
  (oder als geplanter Job) hält das klein.

### 7.6 Voraussetzungen

**LaptopMK** (.NET-SDK, Node und Git sind installiert, werden für Docker aber nicht gebraucht):
- WSL2-Distribution `cm-e2e` unter `svc-cm-e2e` mit Docker Engine, PowerShell 7 und dem Azure-Pipelines-Agent für
  Linux, Pool `LaptopMK-E2E`.
- `wsl.conf`, `.wslconfig`, Firewall-Regel und die geplante Aufgabe zum Starten der Distribution (Abschnitt 7.4).
- Ein Einrichtungsskript `tools/e2e/Setup-LaptopMK-E2E.ps1` mit Prüfungen. Die Schritte mit Administratorrechten
  führst du selbst aus.

**Entwicklungsrechner** (WSL2 mit Ubuntu läuft, 62 GB RAM, Docker noch nicht installiert):
- Docker Desktop mit WSL2-Backend (für private Nutzung kostenlos). Die Installation machst du selbst, sie braucht
  Administratorrechte.
- PowerShell 7 (`winget install Microsoft.PowerShell`).
- Zum Nachstellen roter Pipeline-Läufe: Dieselben Container laufen hier gegen den Arbeitsstand. Wer hier Demo-Läufe
  macht, nimmt andere Demo-Konten als LaptopMK, damit sich offene Positionen nicht stören. Oder führt hier nur
  `-Suite Sim` aus.

### 7.7 KI-Agenten auf dem Entwicklungsrechner

- **Azure DevOps MCP-Server** (`@azure-devops/mcp`, im Zip schon konfiguriert) in `.vscode/mcp.json`, nur lesend.
  Damit kann der Agent `tester` sagen: „Lauf zu PR 42 ist rot, Spec 05 schlägt fehl, hier der Trace.“
- `tester` startet auf Zuruf `Run-E2E.ps1` lokal. Mit `-KeepRunning` kann der Healer gegen dieselbe laufende Instanz
  arbeiten (`http://localhost:7401`).
- Der Healer korrigiert Testcode nur auf dem Entwicklungsrechner. Committen tust du, die nächste Pipeline prüft das
  Ergebnis.

`.github/workflows/dotnet.yml` läuft in Azure DevOps nicht. Die Pipeline lässt sich um Build und Unit-Tests erweitern
(`dotnet test` in einem `sdk:10.0`-Container vor dem E2E-Lauf), dann kann die Datei entfallen.

---

## 8. Befunde nebenbei (Sicherheit und Stabilität)

| Befund | Stufe | Empfehlung |
|---|---|---|
| `appsettings.json` (Zeile 79) enthält einen echten Telegram-Bot-Token im Klartext und ist eingecheckt | **hoch** | Token bei BotFather widerrufen und neu erzeugen. In User-Secrets bzw. eine Umgebungsvariable verschieben, in der Datei leer lassen |
| `appsettings.Runtime.json` enthält ein eingechecktes `JwtSecret` | **hoch** | neues Secret erzeugen, aus dem Repo nehmen (User-Secrets/Umgebungsvariable). Danach sind alle Runtime-Tokens ungültig |
| Die Runtime-Instanz kann echte Keys halten, die E2E-Suite läuft dagegen | hoch | Abschnitt 5 (Docker-Instanz) |
| `waitForTimeout` in den Specs 04/05 | mittel | auf Bedingungen warten (`expect.poll`) |
| keine `data-testid` in der UI | mittel | schrittweise an den Elementen ergänzen, die die Specs nutzen |
| `temp/` und `test-results/` (Wurzel) stehen nicht in `.gitignore` | niedrig | ergänzen. `temp/github-ref` enthält jetzt die entpackte Zip-Konfiguration aus dieser Recherche |
| `07-cleanup` läuft nach einem Abbruch nicht | mittel | Aufräumen nach `globalTeardown` verschieben |

---

## 9. Vorschlag zur Reihenfolge

| Schritt | Inhalt | Ergebnis |
|---|---|---|
| 1 | Secrets aus Abschnitt 8 rotieren und aus dem Repo nehmen | kein Risiko mehr durch eingecheckte Secrets |
| 2 | `AGENTS.md` (+ `CLAUDE.md` mit Verweis): Pflichtlektüre `doc/AI/Architecture.md`, Sicherheitsregeln (nie Live-Orders, nie die Runtime starten, die Docker-E2E-Instanz ja; Nicht-Committen-Regel), Agenten-Tabelle | alle Agenten kennen die Regeln |
| 3 | Server: `appsettings.E2E.json`, `DemoOnly`-Sperre (Vorgabe aus, nur E2E an) mit Tests. **Umgesetzt 09.11.**, 927 Server-Tests grün | Sperre gegen Live-Keys |
| 4 | Docker-Dateien (`tools/e2e/docker/`, `.dockerignore`), `Run-E2E.ps1`/`Stop-E2E.ps1`, `utils/db.ts`, `utils/browser.ts` und `playwright.config.ts` für den Container. **Umgesetzt 09.11.**: erster Lauf auf dem Entwicklungsrechner mit `tests/01-auth.spec.ts` grün (5 von 5, 24 s), Aufräumen geprüft | ein Befehl für den ganzen Lauf, hier erprobt |
| 5 | Simulator-Szenario (`E2E_MASTER_EXCHANGE=Simulator`) als Playwright-Projekt `sim` | Läufe ohne Börse |
| 6 | LaptopMK einrichten (Abschnitt 7.4 und 7.6): `svc-cm-e2e`, WSL2-Distribution `cm-e2e` mit Docker und Agent, Firewall, Autostart; `azure-pipelines-e2e.yml`, Variablengruppe, Branch-Policy (optional) | Lauf nach jedem PR |
| 7 | Erste Läufe beobachten, Latenz der Runtime messen (7.5), Ergebnis hier nachtragen | Gewissheit, dass Live nicht leidet |
| 8 | Skills `e2e-umgebung`, `e2e-playwright`, Agent `tester`, Azure DevOps MCP (nur lesend) | „Warum ist der Lauf zu PR 42 rot?“ |
| 9 | Suite härten: `globalTeardown`, Wartezeiten ersetzen, einheitliche Key-Namen, erste `data-testid`; Demo als Projekt `demo` | stabile Demo-Läufe |
| 10 | `npx playwright init-agents --loop=vscode`, Seed-Test gegen `http://localhost:7401` (`-KeepRunning`), Ablage prüfen | Planner, Generator und Healer einsatzbereit |
| 11 | Adapter-Demotests (.NET, `[Category("Demo")]`) für Bybit und Bitget, Skill `boersen-demotests`, in die Pipeline einhängen; Build und Unit-Tests ebenfalls | Börsenfehler ohne UI eingrenzbar |
| 12 | MAUI-Smoke-Tests über `connectOverCDP` (umgesetzt 10.11., `Run-E2E.ps1 -Maui`); später Demo-Tests für den DCA-Bot ab Stufe 2 (Live-Betrieb) | – |

---

## 10. Offene Fragen an dich

Beantwortet am 08.11.2026: Repo in Azure DevOps. Ausführung automatisch und autonom auf LaptopMK (Live-Rechner, 24/7,
keine Entwicklung dort), ausgelöst durch einen Pull Request mit frischem Stand aus dem Repo. Eigene E2E-Instanz mit
eigener Datenbank. `DemoOnly` nur für die E2E-Instanz, nicht für die Runtime. PR-Lauf nur anzeigen, nicht
blockieren. Die Runtime läuft unter deinem persönlichen Microsoft-Konto. .NET-SDK, Node und Git sind auf LaptopMK
installiert. Ein eigener lokaler Windows-Benutzer für den Pipeline-Agent ist in Ordnung. Die E2E-Instanz läuft in
Docker (09.11.).

1. Ist dein Konto auf LaptopMK dauerhaft angemeldet (wegen der Runtime)? Das ist nur für die Docker-Desktop-
   Rückfallvariante wichtig (Abschnitt 7.4).
2. Zusätzlich zum PR-Lauf: auch nach dem Merge auf `main` oder nachts laufen?
3. Welche Börsen sollen Demo-Tests bekommen: nur Bybit und Bitget (wie heute) oder auch Binance bzw. weitere?
4. Nutzt du künftig vor allem Copilot in VS Code, vor allem Claude Code oder beide? Davon hängt ab, ob die Agenten
   doppelt (`.github/agents` und `.claude/agents`) angelegt werden.
5. Gibt es eigene Demo-Konten nur für die Automatisierung, oder sollen die bestehenden TEST01/TEST02 dafür reserviert
   werden? Und ein zweites Paar für manuelle Demo-Läufe auf dem Entwicklungsrechner?
6. Wie möchtest du über das Ergebnis informiert werden: nur im PR, zusätzlich per E-Mail von Azure DevOps oder per
   eigenem Telegram-Test-Bot (nicht dem Live-Bot)?

---

## Quellen

- Playwright Test Agents: https://playwright.dev/docs/test-agents
- Playwright mit WebView2: https://playwright.dev/docs/webview2
- Playwright MCP: https://github.com/microsoft/playwright-mcp
- Playwright CLI mit Skills: https://github.com/microsoft/playwright-cli
- VS Code Agent Skills: https://code.visualstudio.com/docs/copilot/customization/agent-skills
- VS Code Custom Agents: https://code.visualstudio.com/docs/copilot/customization/custom-agents
- Bybit Demo Trading: https://bybit-exchange.github.io/docs/v5/demo
- CryptoExchange.Net Skills Hub: https://github.com/JKorf/cryptoexchange-skills-hub
- Binance.Net (Umgebungen inkl. Testnet): https://github.com/JKorf/Binance.Net
- Azure-Pipelines-Agent unter Windows (selbst gehostet): https://learn.microsoft.com/azure/devops/pipelines/agents/windows-agent
- Azure DevOps MCP-Server: https://github.com/microsoft/azure-devops-mcp
- SQL Server in Linux-Containern: https://learn.microsoft.com/sql/linux/quickstart-install-connect-docker
- Playwright in Docker: https://playwright.dev/docs/docker
- WSL-Konfiguration (`wsl.conf`, `.wslconfig`): https://learn.microsoft.com/windows/wsl/wsl-config
- Azure-Pipelines-Agent unter Linux: https://learn.microsoft.com/azure/devops/pipelines/agents/linux-agent
