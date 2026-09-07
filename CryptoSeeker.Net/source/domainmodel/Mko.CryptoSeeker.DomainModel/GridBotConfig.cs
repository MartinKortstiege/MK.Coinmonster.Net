using Mko.CryptoSeeker.DomainModel.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mko.CryptoSeeker.DomainModel
{
    public class GridBotConfig
    {
        public enum BotCloseTypeEnum
        {
            None = 0,
            StopLoss = 1,
            TakeProfit  = 2,
            LimitOrder = 3,
            MarketPrice = 4,
        }

        public enum BotStatusEnum
        {
            None = 0,
            Check = 1,
            Running = 2,
            Ended = 3,
        }

        
        public DateTime CheckDate { get; set; }
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public double Low { get; set; }
        public double High { get; set; }
        public double StartPrice { get; set; }
        public double StopLossPrice { get; set; }
        public double BepPrice { get; set; }
        public int GridLines { get; set; }
        public double ExAmount { get; set; }

        public BotCloseTypeEnum CloseType { get; set;}

        public BotStatusEnum BotStatus { get; set; }
        public string Symbol { get; set; }
        public string ExCurrency { get; set; }
        public ExchangeEnum Exchange { get; set; }
    }
}
