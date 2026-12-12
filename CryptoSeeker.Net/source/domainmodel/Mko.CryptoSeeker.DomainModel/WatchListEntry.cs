using Mko.CryptoSeeker.DomainModel.Enums;
using System;
using System.Collections.Generic;

namespace Mko.CryptoSeeker.DomainModel
{
    public enum BotTypeEnum
    {
        None = 0,
        SpotGrid = 1,
        FutureGrid = 2

    }
    public enum BotManagedOnEnum
    {
        None = 0,
        Binance = 1,
        BitsGap = 2,
        BitsGapDemo = 3
    }
    public class WatchListEntry
    {
        public DateTime CreatedOn { get; set; }
        public string Symbol { get; set; }

        public BotTypeEnum BotType { get; set; } = BotTypeEnum.None;
        public BotManagedOnEnum ManagedOn { get; set; } = BotManagedOnEnum.None;

        public ExchangeEnum Exchange { get; set; } = ExchangeEnum.Binance;
        
        public GridBotConfig GridBotConfig { get; set; }

        public List<GridBotConfig> GridBotConfigs { get; set; } = new();

        public int Rank { get; set; }

        public List<CheckResult> CheckResults { get; set; } = new();

        public List<ExchangeEnum> AvailableOnExchanges { get; set; } = new();

        public DateTime LastCheckDate { get; set; }
        public int CheckValue { get; set; }

        public Dictionary<WatchListCheckEnum, int> Checks { get; set; } = new();

        public string Name { get; set; }

        public string CoinGeckoId { get; set; }
        public string CoinGeckoSymbol { get; set; }

        public DateTime? GenesisDate { get; set; }
        
        public ImageUrls Image { get; set; } = new();

        public List<Range> Ranges { get; set; } = new();

       


    }


}
