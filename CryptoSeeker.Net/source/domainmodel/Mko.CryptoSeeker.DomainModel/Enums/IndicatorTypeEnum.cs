namespace Mko.CryptoSeeker.DomainModel.Enums
{
    //[JsonConverter(typeof(StringEnumConverter))]
    public enum IndicatorTypeEnum
    {
        None,
        RSI_14, //default
        DEMA_20,
        DEMA_50,
        RSI_7,
        BollingerBand_20_2, //default
        MACD_12_26_9, //default
        HAMA_20, //default
        HAMA_5,
        HAMA,
        MKO_BOS,

        // Periodic-reset VWAP: cumulative (typical price * volume) / volume, restarting at each period's
        // first candle (UTC calendar day / ISO week starting Monday / calendar month).
        VWAP_Day,
        VWAP_Week,
        VWAP_Month,

        // VWAP re-anchored every time a new significant zigzag swing high/low is confirmed (see
        // SwingAnchoredVwap - "significant" means at least SwingAnchoredVwap's minSwingPercent away from the
        // prior pivot, not just any single-candle reversal).
        VWAP_SwingHigh,
        VWAP_SwingLow,

        // VWAP re-anchored every time a new high is made within the currently loaded candle window. Not a
        // true, whole-history all-time-high (this method only ever sees whatever date range the caller
        // requested), but the highest point reached so far within that window.
        VWAP_AllTimeHigh,

        // Fixed Range Volume Profile Point of Control (the price bucket with the most traded volume) of the
        // immediately preceding COMPLETED day/week (Monday-Sunday), stored as a flat reference level on every
        // candle of the CURRENT day/week - null until a full prior period exists in the loaded window.
        VolumeProfilePoc_Day,
        VolumeProfilePoc_Week
    }
}
