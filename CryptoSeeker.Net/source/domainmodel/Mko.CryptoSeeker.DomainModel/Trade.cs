using Mko.CryptoSeeker.DomainModel.Enums;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mko.CryptoSeeker.DomainModel
{
    public sealed class Trade 
    {
        /// <summary>
        /// Exchange the trade belongs to. 
        /// </summary>
        public ExchangeEnum Exchange { get; set; } 
        
        /// <summary>
        /// The id of the trade
        /// </summary>
        public string Id { get; set; }

        /// <summary>
        /// The id of the trade
        /// </summary>
        public string OrderId { get; set; }

        /// <summary>
        /// The symbol the trade is for
        /// </summary>
        public string Symbol { get; set; } = string.Empty;
        /// <summary>
        /// Price of the trade.
        /// </summary>
        public decimal Price { get; set; }
        public decimal Quantity { get; set; }
        public DateTime TradeTime { get; set; }
        public bool IsBuyer { get; set; }
        /// <summary>
        /// Whether account was the maker in the trade
        /// </summary>
        

        /// <summary>
        /// The fee paid for the trade
        /// </summary>
        public decimal Fee { get; set; }

        /// <summary>
        /// The asset the fee is paid in
        /// </summary>
        public string FeeCurrency { get; set; } = string.Empty;

       
        public string ExchangeCurrency { get; set; }
        public string BaseCurrency { get; set; }
        

        public decimal BaseChangeAmount { get => GetBaseChangeAmount(); }

        public decimal ExchangeChangeAmount { get; set; }

        public decimal BaseFee { get => GetBaseFee(); }

        public decimal ExchangeFee { get => GetExchangeFee(); }

        public string PairSymbol { get => $"{Symbol}{ExchangeCurrency}"; }

        private decimal GetBaseChangeAmount()
        {
            if (IsBuyer && FeeCurrency == BaseCurrency)
            {
                return Quantity - GetBaseFee();
            }
            //if (!IsBuyer && FeeCurrency == BaseCurrency)
            //{
            //    return Quantity + GetBaseFee();
            //}

            return Quantity;

        }

        //private decimal GetExchangeChangeAmount()
        //{
        //    if (IsBuyer && FeeCurrency == ExchangeCurrency)
        //    {
        //        return Quantity*Price - GetExchangeFee();
        //    }
        //    if (!IsBuyer && FeeCurrency == ExchangeCurrency)
        //    {
        //        return Quantity * Price - GetExchangeFee();
        //    }

        //    return Quantity * Price;
        //}

        private decimal GetBaseFee() 
        { 
            if (FeeCurrency == BaseCurrency) 
            {
                return Fee;
            }
            return 0;
           
        }

        private decimal GetExchangeFee()
        {
            if (FeeCurrency == ExchangeCurrency)
            {
                return Fee;
            }
            return 0;
            
        }


    }
}
