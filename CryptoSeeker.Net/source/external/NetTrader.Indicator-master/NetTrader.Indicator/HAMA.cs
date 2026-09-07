using System;
using System.Collections.Generic;
using System.Linq;

namespace NetTrader.Indicator
{
    public class HAMA : IndicatorCalculatorBase<HAMASerie>
    {
        protected override List<Ohlc> OhlcList { get; set; }
        protected int Period { get; set; } = 20;


        public HAMA()
        {

        }


        public HAMA(int period)
        {
            Period = period;
        }



        public override HAMASerie Calculate()
        {
            HAMASerie hamaSerie = new HAMASerie();

            List<double?> OpenEmaValues;
            List<double?> CloseEmaValues;
            List<double?> HighEmaValues;
            List<double?> LowEmaValues;

            if (Period > 1)
            { 
            EMA ema = new EMA(Period, false, ColumnType.Open);
            ema.Load(OhlcList);
            OpenEmaValues = ema.Calculate().Values;

            ema = new EMA(Period, false, ColumnType.Close);
            ema.Load(OhlcList);
            CloseEmaValues = ema.Calculate().Values;

            ema = new EMA(Period, false, ColumnType.High);
            ema.Load(OhlcList);
            HighEmaValues = ema.Calculate().Values;

            ema = new EMA(Period, false, ColumnType.Low);
            ema.Load(OhlcList);
            LowEmaValues = ema.Calculate().Values;
            }
            else
            {
                OpenEmaValues = OhlcList.Select(x => (double?)x.Open).ToList();
                CloseEmaValues = OhlcList.Select(x => (double?)x.Close).ToList();
                HighEmaValues = OhlcList.Select(x => (double?)x.High).ToList();
                LowEmaValues = OhlcList.Select(x => (double?)x.Low).ToList();
            }

            for (int i = 0; i < OhlcList.Count; i++)
            {
                // HAMA Candle
                if (OpenEmaValues[i].HasValue && CloseEmaValues[i].HasValue && HighEmaValues[i].HasValue && LowEmaValues[i].HasValue)
                {
                    double close = ((double)OpenEmaValues[i] + (double)HighEmaValues[i] + (double)LowEmaValues[i] + (double)CloseEmaValues[i]) / 4;
                    double open;
                    if (i == 0 || !OpenEmaValues[i-1].HasValue || !CloseEmaValues[i - 1].HasValue)
                    {
                        open = ((double)OpenEmaValues[i] + (double)CloseEmaValues[i] ) / 2;
                    }
                    else
                    {
                        open = ((double)OpenEmaValues[i-1] + (double)CloseEmaValues[i-1]) / 2;
                    }
                    double high = new List<double> { (double)HighEmaValues[i], (double)OpenEmaValues[i], (double)CloseEmaValues[i] }.Max();
                    double low = new List<double> { (double)LowEmaValues[i], (double)OpenEmaValues[i], (double)CloseEmaValues[i] }.Min();
                    

                    hamaSerie.Open.Add(open);
                    hamaSerie.Close.Add(close);
                    hamaSerie.High.Add(high);
                    hamaSerie.Low.Add(low);
                }
                else
                {
                    hamaSerie.Open.Add(null);
                    hamaSerie.Close.Add(null);
                    hamaSerie.High.Add(null);
                    hamaSerie.Low.Add(null);

                }
            }

          
            return hamaSerie;
        }
    }
}
