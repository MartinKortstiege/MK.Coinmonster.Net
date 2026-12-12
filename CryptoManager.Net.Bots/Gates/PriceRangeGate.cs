namespace CryptoManager.Net.Bots.Gates;

/// <summary>"Max. Preis" / "Min. Preis" (ARCHITEKTUR §5.7): no cycle start above the max or below the min price.
/// Averaging orders outside the range are skipped by the engine, not by this gate.</summary>
public sealed class PriceRangeGate(decimal? minPrice, decimal? maxPrice) : IEntryGate
{
    public const string GateName = "PriceRange";

    public string Name => GateName;

    public int RequiredHistoryMinutes => 0;

    public GateDecision Evaluate(GateContext context)
    {
        if (context.LastPrice is not { } price)
        {
            return GateDecision.Blocked(Name, "Preisspanne: noch kein aktueller Preis");
        }

        if (maxPrice is { } max && price > max)
        {
            return GateDecision.Blocked(Name, "Preisspanne: Preis über dem Max. Preis");
        }

        if (minPrice is { } min && price < min)
        {
            return GateDecision.Blocked(Name, "Preisspanne: Preis unter dem Min. Preis");
        }

        return GateDecision.Open(Name, "Preisspanne: Preis innerhalb");
    }
}
