---
name: csharp-testing
description: "C#-Tests für die Wasserfurren-API mit xUnit, AwesomeAssertions, NSubstitute, WebApplicationFactory und Testcontainers (Cosmos-DB-Emulator, Azurite): Unit-Tests, Integrationstests, Berechtigungstests, Konflikt- und Parallelitätstests. Use when: xUnit-Test schreiben, Integrationstest, Mock, Testdaten, Berechtigung testen, csharp testing."
---
# C#-Tests

Angepasst aus ECC `csharp-testing`.

## Werkzeuge

| Werkzeug | Zweck |
|---|---|
| xUnit | Testframework |
| AwesomeAssertions | Lesbare Prüfungen |
| NSubstitute | Ersatzobjekte |
| `WebApplicationFactory<Program>` | API über HTTP testen |
| Testcontainers | Cosmos-DB-Emulator und Azurite |

## Aufbau

```
tests/
  Api.Tests/
    Unit/            Fachlogik, Validierung, Zusammenführen
    Integration/     Endpunkte gegen Emulatoren
    Hilfen/          Builder, Fixtures, Test-Anmeldung
```

Namen: `Methode_Ergebnis_WennBedingung`. Arrange – Act – Assert.

## Unit-Test

```csharp
public sealed class ZusammenfuehrenTests
{
    [Fact]
    public void Zusammenfuehren_UebernimmtBeideAenderungen_WennVerschiedeneFelder()
    {
        var basis = new RechnungBuilder().Build();
        var meine = basis with { Betrag = 1200m };
        var fremde = basis with { Status = "Geprüft" };

        var result = Zusammenfuehren.Ausfuehren(basis, meine, fremde);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Betrag.Should().Be(1200m);
        result.Value.Status.Should().Be("Geprüft");
    }
}
```

## Berechtigung: «erlaubt» und «verboten»

Die Test-Anmeldung setzt Rolle und Benutzer per Header. Sie existiert nur im Testprojekt.

```csharp
[Theory]
[InlineData("Lesen", HttpStatusCode.Forbidden)]
[InlineData("Bearbeitung", HttpStatusCode.OK)]
public async Task Put_LiefertErwartetenStatus_JeRolle(string rolle, HttpStatusCode erwartet)
{
    var client = _factory.MitRolle(rolle);
    var (satz, etag) = await _seed.RechnungAsync();

    var request = new HttpRequestMessage(HttpMethod.Put, $"/api/daten/rechnungen/{satz.Id}")
    {
        Content = JsonContent.Create(satz with { Betrag = 1m })
    };
    request.Headers.IfMatch.Add(new EntityTagHeaderValue(etag));

    var response = await client.SendAsync(request);

    response.StatusCode.Should().Be(erwartet);
}

[Fact]
public async Task Get_Liefert401_WennNichtAngemeldet()
{
    var response = await _factory.CreateClient().GetAsync("/api/daten/rechnungen");
    response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
}
```

## Integration mit Emulatoren

```csharp
public sealed class CosmosFixture : IAsyncLifetime
{
    private readonly CosmosDbContainer _cosmos = new CosmosDbBuilder().Build();

    public string ConnectionString => _cosmos.GetConnectionString();

    public Task InitializeAsync() => _cosmos.StartAsync();
    public Task DisposeAsync() => _cosmos.DisposeAsync().AsTask();
}
```

Gleiches Muster für Azurite (`AzuriteBuilder`). Jeder Test legt seine Daten selbst an, z. B. mit eindeutiger Datenbank oder eindeutigen IDs.

## Konflikt und Parallelität

```csharp
[Fact]
public async Task Put_Liefert409_WennEtagVeraltet()
{
    var (satz, etagAlt) = await _seed.RechnungAsync();
    await _client.PutMitEtagAsync(satz with { Betrag = 1m }, etagAlt);

    var response = await _client.PutMitEtagAsync(satz with { Betrag = 2m }, etagAlt);

    response.StatusCode.Should().Be(HttpStatusCode.Conflict);
}

[Fact]
public async Task NeueNummer_IstEindeutig_WennGleichzeitigAngefordert()
{
    var antworten = await Task.WhenAll(Enumerable.Range(0, 50)
        .Select(_ => _client.PostAsync("/api/nummern/rechnungen", null)));

    var nummern = await Task.WhenAll(antworten.Select(a => a.Content.ReadAsStringAsync()));
    nummern.Should().OnlyHaveUniqueItems();
}
```

## Testdaten

- Nur aus `testdaten/` oder mit Buildern erzeugt. Keine echten Namen, Adressen, E-Mails oder IBAN.
- Builder mit sinnvollen Standardwerten: `new RechnungBuilder().MitBetrag(500m).Build()`.

## Vermeiden

| Muster | Stattdessen |
|---|---|
| Interne Details prüfen | Verhalten und Ergebnis prüfen |
| Geteilter veränderbarer Zustand | Neue Instanz pro Test |
| `Thread.Sleep` | Auf Bedingung warten |
| `ToString()` vergleichen | Typisierte Eigenschaften prüfen |
| Test-Anmeldung im Produktivcode | Nur im Testprojekt registrieren |

## Befehle

```bash
dotnet test
dotnet test --filter "FullyQualifiedName~Zusammenfuehren"
dotnet test --collect:"XPlat Code Coverage"
```
