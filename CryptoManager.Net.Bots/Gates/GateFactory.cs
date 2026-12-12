using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Gates;

/// <summary>Builds the engine's gate list from a configuration: the stage-1 risk gates from <c>config.Risk</c>, plus
/// one gate per <c>config.EntryGates</c> entry - since I2 the indicator conditions (<see cref="IndicatorGates"/>). All of
/// them must allow a start (AND).</summary>
public static class GateFactory
{
    /// <exception cref="NotSupportedException">An entry gate kind this version does not know, or invalid settings
    /// (validation rule V01 reports the same before a bot is ever started).</exception>
    public static IReadOnlyList<IEntryGate> Create(DcaBotConfig config)
    {
        var gates = new List<IEntryGate>(2 + config.EntryGates.Count);
        if (config.Risk.PumpDump.Enabled)
        {
            gates.Add(new PumpDumpGate(config.Risk.PumpDump));
        }

        if (config.Risk.MinPrice != null || config.Risk.MaxPrice != null)
        {
            gates.Add(new PriceRangeGate(config.Risk.MinPrice, config.Risk.MaxPrice));
        }

        foreach (var definition in config.EntryGates)
        {
            if (!IndicatorGates.IsIndicatorGate(definition))
            {
                throw new NotSupportedException($"Unbekannter Gate-Typ „{definition.Kind}“.");
            }

            var spec = IndicatorGates.TryParse(definition, out var errors)
                       ?? throw new NotSupportedException($"Einstiegsbedingung ungültig: {string.Join(" ", errors)}");
            gates.Add(spec.CreateGate());
        }

        return gates;
    }

    /// <summary>How many minutes of 1m closes the engine must keep for these gates.</summary>
    public static int RequiredHistoryMinutes(IReadOnlyList<IEntryGate> gates)
        => gates.Count == 0 ? 0 : gates.Max(g => g.RequiredHistoryMinutes);
}
