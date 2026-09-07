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
        MKO_BOS
    }
}
