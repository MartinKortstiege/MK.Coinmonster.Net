using System.Globalization;

namespace CoinMonsterMaui.Net.Components.Bots
{
    /// <summary>de-CH display formatting for the bot panel (story DCA-5, AK 6) - "1’234.56", never a decimal comma.</summary>
    public static class BotFormat
    {
        public static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("de-CH");

        public static string Money(decimal value) => value.ToString("N2", Culture);

        public static string Percent(decimal value) => value.ToString("0.##", Culture);

        public static string Quantity(decimal value) => value.ToString("0.########", Culture);

        /// <summary>A price with as many decimals as the symbol's tick size has.</summary>
        public static string Price(decimal value, decimal tickSize) => value.ToString("N" + Decimals(tickSize), Culture);

        public static int Decimals(decimal step)
        {
            if (step <= 0)
            {
                return 2;
            }

            // Dividing by 1.000… drops trailing zeros (0.10 -> 0.1); the scale is then the number of decimals.
            var normalized = step / 1.000000000000000000000000000000000m;
            return (decimal.GetBits(normalized)[3] >> 16) & 0xFF;
        }
    }
}
