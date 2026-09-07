using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace NetTrader.Indicator
{
    public class HAMASerie : IIndicatorSerie
    {
        public List<double?> High { get; set; }
        public List<double?> Low { get; set; }
        public List<double?> Open { get; set; }
        public List<double?> Close { get; set; }


        public HAMASerie() 
        {
            this.High = new List<double?>();
            this.Low = new List<double?>();
            this.Open = new List<double?>();
            this.Close = new List<double?>();
        }
    }
}
