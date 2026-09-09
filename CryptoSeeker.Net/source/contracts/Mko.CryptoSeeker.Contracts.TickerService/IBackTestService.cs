using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel.Enums;

namespace Mko.CryptoSeeker.Contracts
{
    public interface IBackTestService
    {
        DateTime StartTime { get; }
        DateTime EndTime { get; }
        string Symbol { get;  }

        double Min { get;  }
        double Max { get;  }
        double AvgDelta1h { get;  }
        double MinDelta1h { get; }
        double MaxDelta1h { get;  }

        Task<BackTestBot> CalculateBot(BackTestBot config);
        Task<BackTestGridBot> CalculateGridBot(GridBotConfig botConfig);

        Task<bool> Load(GridBotConfig botConfig);
        Task<bool> Load(string symbol, DateTime startDate, DateTime endDate, TimeSpan? entryInterval = null);

        Task<List<Candle>> GetResistancZonesCandles(Memory<Candle> klines, PriceTypeEnum priceType);
    }
}