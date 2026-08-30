using CryptoExchange.Net.SharedApis;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database.Models
{
    [Index(nameof(UserApiKeyId), nameof(Symbol), nameof(PositionSide), IsUnique = true)]
    public class FuturesTrailingTp
    {
        public int Id { get; set; }
        public int UserApiKeyId { get; set; }
        public virtual UserApiKey UserApiKey { get; set; } = default!;
        public string Symbol { get; set; } = string.Empty;
        public SharedPositionSide PositionSide { get; set; }
        [Precision(28, 8)]
        public decimal ActivationPrice { get; set; }
        /// <summary>Absolute price distance, NOT a percentage - matches Bybit's own native trailingStop unit
        /// (see IChildTradingClient.SetNativeTrailingStopAsync) so a value entered/read here never needs a
        /// lossy %-conversion against a moving price. For the app-side polling emulation (Bitget/Bitunix -
        /// exchanges with no native trailing-stop attribute), the ratchet math is simply watermark ± this.</summary>
        [Precision(28, 8)]
        public decimal TrailingDistance { get; set; }
        [Precision(28, 8)]
        public decimal? HighWatermark { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}
