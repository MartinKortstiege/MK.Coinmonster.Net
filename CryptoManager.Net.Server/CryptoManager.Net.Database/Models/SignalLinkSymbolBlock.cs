using CryptoExchange.Net.SharedApis;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    /// <summary>Per-(link, symbol, side) blocklist entry - mirrors CopyLinkSymbolBlock exactly. A row's mere
    /// existence blocks new Opens for that (SignalLinkId, Symbol, PositionSide) once execution exists (ST-4);
    /// no enforcement yet in S3, this is CRUD-only.</summary>
    [Index(nameof(SignalLinkId), nameof(Symbol), nameof(PositionSide), IsUnique = true)]
    public class SignalLinkSymbolBlock
    {
        public int Id { get; set; }

        public int SignalLinkId { get; set; }
        public virtual SignalLink SignalLink { get; set; } = default!;

        public string Symbol { get; set; } = string.Empty;
        public SharedPositionSide PositionSide { get; set; }

        public DateTime CreatedAt { get; set; }
    }
}
