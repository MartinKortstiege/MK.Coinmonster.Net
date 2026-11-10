---
name: security-review
description: "Sicherheits-Checkliste für die Wasserfurren-Projektsteuerung: Geheimnisse und Managed Identity, Anmeldung über App Service Authentication und Entra External ID, Rollenprüfung, Eingaben, Cosmos-Abfragen, Upload und SAS, XSS im Altcode, CSRF, Rate Limiting, Logging, Abhängigkeiten. Use when: neuer Endpunkt, Anmeldung, Berechtigung, Upload, Personendaten, Geheimnisse, Sicherheitsreview, vor Go-Live, OWASP."
---
# Sicherheits-Checkliste

Angepasst aus ECC `security-review` und `rules/csharp/security.md`.

## 1. Geheimnisse

- [ ] Keine Schlüssel, Tokens oder Verbindungszeichenfolgen in Code, `appsettings*.json`, Tests oder Logs
- [ ] Cosmos DB, Blob Storage und Key Vault nur über Managed Identity und Azure RBAC
- [ ] Shared Key des Storage-Kontos deaktiviert
- [ ] Pipeline nur über OIDC, keine gespeicherten Azure-Geheimnisse
- [ ] Lokal Emulatoren bzw. `dotnet user-secrets`

## 2. Anmeldung

- [ ] Anmeldung über App Service Authentication (Easy Auth) mit Entra External ID
- [ ] Identität aus `X-MS-CLIENT-PRINCIPAL` nur auswerten, wenn `WEBSITE_AUTH_ENABLED=True`
- [ ] Test-Login nur in `Development` registriert; die App bricht den Start ab, wenn er anderswo aktiv ist; ein Test prüft das
- [ ] Erstverknüpfung nur über die bestätigte E-Mail, danach nur über die Object-ID

## 3. Berechtigung

- [ ] Jede Route mit Rollen-Policy, auch Lese-Endpunkte
- [ ] Rolle und Status aus Container `benutzer` bei jedem Request; gesperrt oder unbekannt → `403`
- [ ] Register und Ordner nur aus fester Liste
- [ ] SignalR-Meldungen nur an Gruppen mit Leserecht
- [ ] Phase 2: Eigentümer erhalten nur freigegebene Register, gefiltert auf dem Server
- [ ] Tests «erlaubt» und «verboten» für jeden Endpunkt

## 4. Eingaben und Abfragen

- [ ] DTOs an der API-Grenze validiert, unbekannte Felder abgewiesen
- [ ] IDs nach Format geprüft (z. B. `RG-26-001`)
- [ ] Cosmos-Abfragen nur mit `QueryDefinition` und `WithParameter`
- [ ] Fehlermeldungen ohne interne Details

## 5. Upload und Download

- [ ] Ordner nur aus der Liste `01 Sitzungen und Protokolle` … `09 Plaene und Konzepte`
- [ ] Dateiname ohne `/`, `\`, `..`, Steuerzeichen; Länge begrenzt
- [ ] Endungen nur PDF, DOCX, XLSX, JPG, PNG, DWG; Grösse höchstens 100 MB
- [ ] User Delegation SAS, genau ein Blob, minimale Rechte: Upload nur Schreiben auf `eingang` (15 Min.), Download nur Lesen (5 Min.)
- [ ] Commit prüft Grösse und SHA-256 der hochgeladenen Datei erneut

```csharp
[Theory]
[InlineData("../secret.pdf")]
[InlineData("a/b.pdf")]
[InlineData("a\\b.pdf")]
[InlineData("datei.exe")]
public async Task Upload_Liefert400_WennDateinameUngueltig(string datei)
{
    var response = await _client.PostAsJsonAsync("/api/dokumente/upload",
        new { ordner = "02 Offerten", datei, basisVersion = 0 });
    response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
}
```

## 6. XSS

- [ ] Die Altdatei erzeugt HTML per String-Verkettung: jeder Benutzerwert läuft durch `esc()`
- [ ] Kein neues `innerHTML` mit Rohwerten; für reinen Text `textContent`
- [ ] Content Security Policy ohne `unsafe-eval`; nach dem Auslagern der Skripte (Etappe 2.1) auch ohne `unsafe-inline` für Skripte
- [ ] Downloads mit `Content-Disposition: attachment`

## 7. CSRF und CORS

- [ ] Die Anmeldung läuft per Cookie: zustandsändernde Anfragen (POST, PUT, DELETE) verlangen einen Pflicht-Header oder ein Antiforgery-Token
- [ ] CORS nur für die eigene Domain, auch beim Storage-Konto

## 8. Missbrauch

- [ ] Rate Limiting (`AddRateLimiter`) für Upload, Export und Nummernvergabe
- [ ] Grössenlimit für Request-Bodys

## 9. Logging und Personendaten

- [ ] Keine Passwörter, Tokens, E-Mails, Adressen oder IBAN im Log; nur IDs
- [ ] Fehlerantworten als `ProblemDetails` ohne Stacktrace
- [ ] Testdaten anonymisiert; keine Daten aus `01`–`09`, `99 Backup` oder der echten Projektdatei

## 10. Abhängigkeiten

```bash
dotnet list package --vulnerable --include-transitive
npm audit --audit-level=high
gitleaks detect
```

- [ ] Wöchentliche Paketprüfung in der Pipeline aktiv, Lock-Dateien eingecheckt, `npm ci` in der Pipeline
- [ ] Neue Pakete nur mit Begründung

## Vor jeder Produktivsetzung

- [ ] Abschnitte 1–10 ohne offenen Befund KRITISCH oder HOCH
- [ ] Nur HTTPS, TLS 1.2, HSTS, CSP
- [ ] Alle Container privat, anonymer Zugriff aus
- [ ] Budget-Alarm aktiv
