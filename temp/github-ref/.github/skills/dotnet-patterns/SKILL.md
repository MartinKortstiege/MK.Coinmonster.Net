---
name: dotnet-patterns
description: "C#- und .NET-Muster für die Wasserfurren-API: Minimal APIs mit Rollen-Policies, Dependency Injection, async mit CancellationToken, Options, Result, Cosmos DB mit ETag und Partition Key, Managed Identity, ProblemDetails. Use when: C# schreiben oder prüfen, API-Endpunkt, Cosmos DB, Konflikt, ETag, .NET patterns."
---
# .NET-Muster

Angepasst aus ECC `dotnet-patterns`.

## Grundsätze

- Unveränderliche Daten als `record`, Dienste als `sealed class` mit Konstruktor-Injektion.
- Nullbarkeit explizit. Öffentliche asynchrone Methoden mit `CancellationToken`.
- Schnittstellen an Dienstgrenzen (`IDatenRepository`), Registrierung im DI-Container.

## Minimal API mit Berechtigung

```csharp
var daten = app.MapGroup("/api/daten")
    .RequireAuthorization()
    .WithTags("Daten");

daten.MapPut("/{register}/{id}", async (
    string register, string id, DatensatzDto dto,
    [FromHeader(Name = "If-Match")] string etag,
    IDatenService service, CancellationToken ct) =>
{
    var result = await service.ErsetzenAsync(register, id, dto, etag, ct);
    return result switch
    {
        { IsSuccess: true } => Results.Ok(result.Value),
        { Error: Fehler.Konflikt } => Results.Conflict(),
        { Error: Fehler.NichtGefunden } => Results.NotFound(),
        _ => Results.ValidationProblem(result.Details!)
    };
})
.RequireAuthorization(Policies.Bearbeiten);
```

- Jede Route hat eine Rollen-Policy (`Policies.Lesen`, `Policies.Bearbeiten`, `Policies.Freigeben`, `Policies.Admin`).
- `register` nur aus der festen Liste im Datenmodell, sonst `400`.

## Cosmos DB: optimistisches Sperren

```csharp
public sealed class DatenRepository(Container container) : IDatenRepository
{
    public async Task<Result<Datensatz>> ErsetzenAsync(
        Datensatz satz, string etag, CancellationToken ct)
    {
        try
        {
            var response = await container.ReplaceItemAsync(
                satz, satz.Id, new PartitionKey(satz.Register),
                new ItemRequestOptions { IfMatchEtag = etag }, ct);
            return Result<Datensatz>.Success(response.Resource with { ETag = response.ETag });
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.PreconditionFailed)
        {
            return Result<Datensatz>.Failure(Fehler.Konflikt);
        }
    }
}
```

- Ohne `If-Match` keine Änderung. `412` von Cosmos wird zu `409` an den Client.
- Immer mit Partition Key lesen und schreiben (`/register` im Container `daten`).
- Abfragen nur parametrisiert:

```csharp
var query = new QueryDefinition("SELECT * FROM c WHERE c.register = @register")
    .WithParameter("@register", register);
```

## Verbindung zu Azure

```csharp
builder.Services.AddSingleton(sp =>
{
    var options = sp.GetRequiredService<IOptions<CosmosOptions>>().Value;
    return new CosmosClient(options.Endpoint, new ManagedIdentityCredential());
});
```

- `CosmosClient` und `BlobServiceClient` als Singleton.
- In Azure Managed Identity, lokal Emulator bzw. Azurite. Nie Schlüssel in Konfigurationsdateien.

## Options

```csharp
public sealed class CosmosOptions
{
    public const string Section = "Cosmos";
    public required string Endpoint { get; init; }
    public required string Datenbank { get; init; }
}

builder.Services.AddOptions<CosmosOptions>()
    .BindConfiguration(CosmosOptions.Section)
    .ValidateDataAnnotations()
    .ValidateOnStart();
```

## Result statt Ausnahmen für erwartbare Fälle

```csharp
public sealed record Result<T>
{
    public bool IsSuccess { get; private init; }
    public T? Value { get; private init; }
    public Fehler? Error { get; private init; }
    public IDictionary<string, string[]>? Details { get; private init; }

    public static Result<T> Success(T value) => new() { IsSuccess = true, Value = value };
    public static Result<T> Failure(Fehler error) => new() { Error = error };
}
```

Ausnahmen nur für Unerwartetes. Globale Fehlerbehandlung liefert `ProblemDetails` ohne Stacktrace.

## Guard Clauses

```csharp
ArgumentNullException.ThrowIfNull(dto);
if (!Register.Erlaubt.Contains(register))
    return Result<Datensatz>.Failure(Fehler.UngueltigesRegister);
```

## Vermeiden

| Muster | Stattdessen |
|---|---|
| `async void` | `Task` zurückgeben |
| `.Result`, `.Wait()` | `await` |
| `catch (Exception) { }` | behandeln oder mit Kontext weiterwerfen |
| `new Service()` im Code | Konstruktor-Injektion |
| Statischer veränderbarer Zustand | DI-Lebensdauer, `ConcurrentDictionary` |
| Zählerstände im Speicher | Zähler-Dokument in Cosmos mit ETag |
| Cosmos-Abfrage ohne Partition Key | Partition Key angeben |
