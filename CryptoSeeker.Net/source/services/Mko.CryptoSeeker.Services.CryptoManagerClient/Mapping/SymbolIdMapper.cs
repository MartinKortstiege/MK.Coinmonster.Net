using Mko.CryptoSeeker.DomainModel.Enums;

namespace Mko.CryptoSeeker.Services.CryptoManagerClient.Mapping
{
    /// <summary>
    /// Maps between CryptoSeeker's bare pair symbols (e.g. "ETHUSDT" + <see cref="ExchangeEnum.Binance"/>)
    /// and the CryptoManager server's symbol id format ("{Exchange}-{BaseAsset}-{QuoteAsset}", e.g.
    /// "Binance-ETH-USDT" - see ExchangeSymbol.Id on the server).
    /// </summary>
    public static class SymbolIdMapper
    {
        public static readonly string[] DefaultQuoteAssets = ["USDT", "USDC", "FDUSD", "BUSD", "BTC", "ETH", "EUR", "TRY"];

        public static string ToSymbolId(string pairSymbol, ExchangeEnum exchange, IEnumerable<string>? knownQuoteAssets = null)
        {
            var (baseAsset, quoteAsset) = SplitPair(pairSymbol, knownQuoteAssets ?? DefaultQuoteAssets);
            return $"{exchange}-{baseAsset}-{quoteAsset}";
        }

        public static (string PairSymbol, ExchangeEnum Exchange) FromSymbolId(string symbolId)
        {
            var parts = symbolId.Split('-');
            if (parts.Length != 3)
                throw new ArgumentException($"'{symbolId}' is not a valid CryptoManager symbol id (expected Exchange-Base-Quote)", nameof(symbolId));

            var exchange = Enum.Parse<ExchangeEnum>(parts[0], ignoreCase: true);
            return ($"{parts[1]}{parts[2]}", exchange);
        }

        private static (string BaseAsset, string QuoteAsset) SplitPair(string pairSymbol, IEnumerable<string> knownQuoteAssets)
        {
            var quote = knownQuoteAssets
                .Where(x => pairSymbol.EndsWith(x, StringComparison.OrdinalIgnoreCase) && pairSymbol.Length > x.Length)
                .OrderByDescending(x => x.Length)
                .FirstOrDefault();

            if (quote == null)
                throw new ArgumentException($"Could not determine base/quote asset for symbol '{pairSymbol}'", nameof(pairSymbol));

            var baseAsset = pairSymbol[..^quote.Length];
            return (baseAsset, quote);
        }
    }
}
