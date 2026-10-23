using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace CryptoManager.Net.Bots.Core;

public enum OrderRole
{
    /// <summary>"B" - the first order of a cycle.</summary>
    Base,

    /// <summary>"M" - averaging order ("mittelwertbildende Order"), Index 1..N.</summary>
    Averaging,

    /// <summary>"T" - resting reduce-only take-profit limit order.</summary>
    TakeProfit,

    /// <summary>"C" - reduce-only market order closing the whole position.</summary>
    Close
}

public enum OrderSide
{
    Buy,
    Sell
}

public enum OrderKind
{
    Limit,
    Market
}

/// <summary>
/// Deterministic engine-side order reference "{Cycle}-{Role}{Index}r{Revision}" (e.g. "3-M2r0") - ARCHITEKTUR §6.1.
/// The live adapter derives the exchange ClientOrderId from it ("DCA-{botId:x8}-{cycle:x}-{role}{idx}r{rev}"), so a
/// restarted bot finds its own orders again. A new revision is used whenever an order is replaced (re-priced base
/// order, moved take profit, retried close).
/// </summary>
[JsonConverter(typeof(OrderRefJsonConverter))]
public readonly partial record struct OrderRef(int Cycle, OrderRole Role, int Index, int Revision)
{
    public string RoleCode => Role switch
    {
        OrderRole.Base => "B",
        OrderRole.Averaging => "M",
        OrderRole.TakeProfit => "T",
        OrderRole.Close => "C",
        _ => throw new ArgumentOutOfRangeException(nameof(Role), Role, null)
    };

    public bool IsEntry => Role is OrderRole.Base or OrderRole.Averaging;

    public OrderRef NextRevision() => this with { Revision = Revision + 1 };

    public override string ToString()
        => string.Create(CultureInfo.InvariantCulture, $"{Cycle}-{RoleCode}{Index}r{Revision}");

    public static OrderRef Parse(string value)
        => TryParse(value, out var orderRef) ? orderRef : throw new FormatException($"'{value}' is not a valid order reference.");

    public static bool TryParse(string? value, out OrderRef orderRef)
    {
        orderRef = default;
        var match = value == null ? null : Pattern().Match(value);
        if (match is not { Success: true })
        {
            return false;
        }

        var role = match.Groups[2].Value switch
        {
            "B" => OrderRole.Base,
            "M" => OrderRole.Averaging,
            "T" => OrderRole.TakeProfit,
            _ => OrderRole.Close
        };

        orderRef = new OrderRef(
            int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
            role,
            int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture));
        return true;
    }

    [GeneratedRegex("^([0-9]{1,9})-([BMTC])([0-9]{1,9})r([0-9]{1,9})$")]
    private static partial Regex Pattern();
}

/// <summary>Serializes an <see cref="OrderRef"/> as its string form - readable in snapshots and journals.</summary>
public sealed class OrderRefJsonConverter : JsonConverter<OrderRef>
{
    public override OrderRef Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => OrderRef.Parse(reader.GetString() ?? string.Empty);

    public override void Write(Utf8JsonWriter writer, OrderRef value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}
