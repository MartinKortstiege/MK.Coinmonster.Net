namespace Mko.CryptoSeeker.DomainModel.Enums
{
    //[JsonConverter(typeof(StringEnumConverter))]
    public enum WatchListCheckEnum
    {
        KlineChecksGreen,
        KlineChecksRed, 
        KlineChecksChangeRed,
        KlineChecksChangeGreen,
    }


}
