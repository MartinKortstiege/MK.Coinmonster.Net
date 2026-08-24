using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    /// <summary>
    /// One user's mapping of a Master-side asset pair to what that coin is actually called on one of their
    /// Child exchanges - needed when the same coin is listed under different ticker names across exchanges
    /// (e.g. "1000BONK" vs "BONKUSDT"). Scoped per (User, ChildExchange), NOT per individual account/API key
    /// or per CopyLink - the same mapping applies to every Child account this user has on that exchange, and
    /// to every CopyLink that routes through one. ChildExchange matches UserApiKey.Exchange's own string
    /// convention (e.g. "Bybit", "Bitget", "Bitunix"), not a foreign key - a mapping is independent of any
    /// specific account row so it survives an account being removed/re-added.
    ///
    /// Every user maintains their own independent row here, even for the same (ChildExchange, MasterBaseAsset,
    /// MasterQuoteAsset) combination another user already mapped - CopyController's symbol-mapping-candidates
    /// endpoint surfaces another user's existing mapping only as a search suggestion, never copies it in.
    /// </summary>
    [Index(nameof(UserId), nameof(ChildExchange), nameof(MasterBaseAsset), nameof(MasterQuoteAsset), IsUnique = true)]
    public class CopySymbolMapping
    {
        public int Id { get; set; }

        public int UserId { get; set; }
        public virtual User User { get; set; } = default!;

        public string ChildExchange { get; set; } = string.Empty;

        public string MasterBaseAsset { get; set; } = string.Empty;
        public string MasterQuoteAsset { get; set; } = string.Empty;

        public string ChildBaseAsset { get; set; } = string.Empty;
        public string ChildQuoteAsset { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; }
    }
}
