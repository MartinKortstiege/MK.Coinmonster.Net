namespace Mko.CryptoSeeker.Extensions
{
    /// <summary>
    /// Provides utility extension methods for converting between <see cref="TimeSpan"/> objects,
    /// string representations of time intervals, and integer minute values.
    /// This static class simplifies handling common time interval conversions within the application.
    /// </summary>
    public static class DateTimeConverter
    {
        /// <summary>
        /// Converts a predefined string representation of a time interval into its corresponding <see cref="TimeSpan"/> object.
        /// This method supports specific interval strings defined in the <c>TimeIntervals</c> class (e.g., "1m", "5m", "1h").
        /// If the input string does not match any known interval, a default TimeSpan of 4 hours is returned.
        /// </summary>
        /// <param name="timeSpanSting">The string representation of the time interval to convert.
        /// Expected values include constants from the <c>TimeIntervals</c> class like <c>TimeIntervals.Minute</c>,
        /// <c>TimeIntervals.FourHours</c>, etc.</param>
        /// <returns>A <see cref="TimeSpan"/> object representing the specified interval. Returns a TimeSpan
        /// corresponding to 4 hours if the input string is not recognized.</returns>
        public static TimeSpan GetTimeSpan(this string timeSpanSting)
        {
            switch (timeSpanSting)
            {
                case TimeIntervals.Minute         : return new TimeSpan(0, 0, 1, 0);
                case TimeIntervals.FiveMinutes    : return new TimeSpan(0, 0, 5, 0);
                case TimeIntervals.FifteenMinutes : return new TimeSpan(0, 0, 15, 0);
                case TimeIntervals.ThirtyMinutes  : return new TimeSpan(0, 0, 30, 0);
                case TimeIntervals.Hour           : return new TimeSpan(0, 1, 0, 0);
                case TimeIntervals.FourHours      : return new TimeSpan(0, 4, 0, 0);
                case TimeIntervals.Day            : return new TimeSpan(1, 0, 0, 0);
                default: return new TimeSpan(0, 4, 0, 0);
            }
        }

        /// <summary>
        /// Converts a <see cref="TimeSpan"/> object into its corresponding predefined string representation.
        /// This method maps specific <see cref="TimeSpan"/> durations (e.g., 1 minute, 5 minutes, 1 hour)
        /// to string constants defined in the <c>TimeIntervals</c> class.
        /// If the input <see cref="TimeSpan"/> does not match any known interval, a default string "4h" is returned.
        /// </summary>
        /// <param name="timeSpan">The <see cref="TimeSpan"/> object to convert into a string representation.</param>
        /// <returns>A string representing the time interval (e.g., "1m", "5m", "1h"). Returns
        /// <c>TimeIntervals.FourHours</c> if the <see cref="TimeSpan"/> does not match any predefined interval.</returns>
        public static string GetTimeSpanString(this TimeSpan timeSpan)
        {

            if (timeSpan.Equals(new TimeSpan(0, 0, 1, 0))){ return  TimeIntervals.Minute          ; }
            if (timeSpan.Equals(new TimeSpan(0, 0, 5, 0))){ return  TimeIntervals.FiveMinutes     ; }
            if (timeSpan.Equals(new TimeSpan(0, 0, 15, 0))){ return TimeIntervals.FifteenMinutes  ; }
            if (timeSpan.Equals(new TimeSpan(0, 0, 30, 0))){ return TimeIntervals.ThirtyMinutes   ; }
            if (timeSpan.Equals(new TimeSpan(0, 1, 0, 0))){ return  TimeIntervals.Hour            ; }
            if (timeSpan.Equals(new TimeSpan(0, 4, 0, 0))){ return  TimeIntervals.FourHours       ; }
            if (timeSpan.Equals(new TimeSpan(1, 0, 0, 0))){ return  TimeIntervals.Day             ; }
            return TimeIntervals.FourHours;

        }

        /// <summary>
        /// Converts a predefined string representation of a time interval into its total number of minutes.
        /// This method supports specific interval strings defined in the <c>TimeIntervals</c> class (e.g., "1m", "5m", "1h").
        /// If the input string does not match any known interval, a default value of 1 minute is returned.
        /// </summary>
        /// <param name="timeSpanString">The string representation of the time interval to convert to minutes.
        /// Expected values include constants from the <c>TimeIntervals</c> class like <c>TimeIntervals.Minute</c>,
        /// <c>TimeIntervals.FourHours</c>, etc.</param>
        /// <returns>An integer representing the total number of minutes for the specified interval. Returns
        /// 1 minute if the input string is not recognized.</returns>
        public static int GetTimeSpanMinutes(this string timeSpanString)
        {
            switch (timeSpanString)
            {
                case TimeIntervals.Minute         :  return 1;
                case TimeIntervals.FiveMinutes    :  return 5;
                case TimeIntervals.FifteenMinutes : return 15;
                case TimeIntervals.ThirtyMinutes  : return 30;
                case TimeIntervals.Hour           :  return 60;
                case TimeIntervals.FourHours      :  return 240;
                case TimeIntervals.Day            : return 24*60;
                default:    return 1;
            }
        }
    }
}

