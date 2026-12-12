using Mko.CryptoSeeker.DomainModel.Enums;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Mapping;
using Xunit;

namespace Mko.CryptoSeeker.Services.CryptoManagerClientTests.Mapping
{
    public class SymbolIdMapperTests
    {
        [Theory]
        [InlineData("ETHUSDT", ExchangeEnum.Binance, "Binance-ETH-USDT")]
        [InlineData("BTCUSDT", ExchangeEnum.Bybit, "Bybit-BTC-USDT")]
        [InlineData("BTCUSDT", ExchangeEnum.Bitget, "Bitget-BTC-USDT")]
        [InlineData("BTCUSDT", ExchangeEnum.OKX, "OKX-BTC-USDT")]
        [InlineData("ETHBTC", ExchangeEnum.Binance, "Binance-ETH-BTC")]
        [InlineData("USDCUSDT", ExchangeEnum.Binance, "Binance-USDC-USDT")]
        public void ToSymbolId_ProducesExpectedId(string pairSymbol, ExchangeEnum exchange, string expected)
        {
            var symbolId = SymbolIdMapper.ToSymbolId(pairSymbol, exchange);
            Assert.Equal(expected, symbolId);
        }

        [Theory]
        [InlineData("Binance-ETH-USDT", "ETHUSDT", ExchangeEnum.Binance)]
        [InlineData("Bybit-BTC-USDT", "BTCUSDT", ExchangeEnum.Bybit)]
        [InlineData("OKX-BTC-USDT", "BTCUSDT", ExchangeEnum.OKX)]
        [InlineData("Binance-ETH-BTC", "ETHBTC", ExchangeEnum.Binance)]
        public void FromSymbolId_ProducesExpectedPairAndExchange(string symbolId, string expectedPair, ExchangeEnum expectedExchange)
        {
            var (pair, exchange) = SymbolIdMapper.FromSymbolId(symbolId);
            Assert.Equal(expectedPair, pair);
            Assert.Equal(expectedExchange, exchange);
        }

        [Theory]
        [InlineData("ETHUSDT", ExchangeEnum.Binance)]
        [InlineData("BTCUSDT", ExchangeEnum.Bybit)]
        [InlineData("USDCUSDT", ExchangeEnum.OKX)]
        [InlineData("ETHBTC", ExchangeEnum.Bitget)]
        public void RoundTrip_RecoversOriginalPairAndExchange(string pairSymbol, ExchangeEnum exchange)
        {
            var symbolId = SymbolIdMapper.ToSymbolId(pairSymbol, exchange);
            var (pair, recoveredExchange) = SymbolIdMapper.FromSymbolId(symbolId);

            Assert.Equal(pairSymbol, pair);
            Assert.Equal(exchange, recoveredExchange);
        }

        [Fact]
        public void FromSymbolId_InvalidFormat_Throws()
        {
            Assert.Throws<ArgumentException>(() => SymbolIdMapper.FromSymbolId("NotAValidId"));
        }

        [Fact]
        public void ToSymbolId_UnknownQuoteAsset_Throws()
        {
            Assert.Throws<ArgumentException>(() => SymbolIdMapper.ToSymbolId("XYZ123", ExchangeEnum.Binance));
        }
    }
}
