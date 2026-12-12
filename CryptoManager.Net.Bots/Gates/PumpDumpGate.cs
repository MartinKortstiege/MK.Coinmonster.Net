using System.Globalization;
using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Gates;

/// <summary>
/// "Schutz vor Pump/Dump" (ARCHITEKTUR §5.7): on the latest closed 1m candle t, a move of
/// |Close_t / Close_{t−W} − 1| · 100 ≥ X % blocks the cycle start until t + cooldown. Only the START of a cycle is
/// blocked (Bitsgap semantics) - averaging orders of a running cycle are unaffected.
/// </summary>
/// <remarks>
/// The cooldown is anchored at the abnormal candle's close time, not at the evaluation time, so evaluating the same
/// window again (every price tick) yields the same result. While the abnormal move is still inside the window, each
/// new candle re-detects it and pushes the cooldown further out - the start is allowed again <c>cooldown</c> minutes
/// after the move has left the window. Without enough history the gate is open (Bitsgap starts immediately too).
/// </remarks>
public sealed class PumpDumpGate(PumpDumpSettings settings) : IEntryGate
{
    public const string GateName = "PumpDump";

    public string Name => GateName;

    public int RequiredHistoryMinutes => settings.WindowMinutes + 1;

    public GateDecision Evaluate(GateContext context)
    {
        var closes = context.RecentCloses;
        if (closes.Count < 2)
        {
            return GateDecision.Open(Name, "Pump/Dump-Schutz: noch zu wenig Kurshistorie");
        }

        var latest = closes[^1];
        var referenceTime = latest.CloseTime.AddMinutes(-settings.WindowMinutes);
        CloseSample? reference = null;
        for (var i = closes.Count - 2; i >= 0; i--)
        {
            if (closes[i].CloseTime <= referenceTime)
            {
                reference = closes[i];
                break;
            }
        }

        if (reference is not { Close: > 0 } start)
        {
            return GateDecision.Open(Name, "Pump/Dump-Schutz: noch zu wenig Kurshistorie");
        }

        var changePct = Math.Abs(latest.Close / start.Close - 1) * 100;
        if (changePct >= settings.ThresholdPct)
        {
            return GateDecision.Blocked(Name,
                string.Create(CultureInfo.InvariantCulture,
                    $"Pump/Dump-Schutz: Kursbewegung ≥ {settings.ThresholdPct} % in {settings.WindowMinutes} min"),
                latest.CloseTime.AddMinutes(settings.CooldownMinutes));
        }

        return GateDecision.Open(Name, "Pump/Dump-Schutz: keine ungewöhnliche Kursbewegung");
    }
}
