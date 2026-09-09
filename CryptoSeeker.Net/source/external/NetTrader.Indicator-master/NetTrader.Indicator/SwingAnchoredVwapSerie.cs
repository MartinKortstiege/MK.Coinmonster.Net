using System.Collections.Generic;

namespace NetTrader.Indicator
{
    public class SwingAnchoredVwapSerie : IIndicatorSerie
    {
        public List<double?> FromLastSwingHigh { get; set; }
        public List<double?> FromLastSwingLow { get; set; }

        public SwingAnchoredVwapSerie()
        {
            FromLastSwingHigh = new List<double?>();
            FromLastSwingLow = new List<double?>();
        }
    }
}
