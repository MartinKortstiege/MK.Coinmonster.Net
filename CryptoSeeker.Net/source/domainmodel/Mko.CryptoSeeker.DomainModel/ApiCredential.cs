using Mko.CryptoSeeker.DomainModel.Enums;

namespace Mko.CryptoSeeker.DomainModel
{
    public class ApiCredential
    {
        public ExchangeEnum ExchangeType { get; set; }
        public string Key { get; set; }
        public string Secret { get; set; }
        public string? PassPhrase { get; set; }

        public ApiCredential(ExchangeEnum exchangeType, string key, string secret, string? passPhrase)
        {
            ExchangeType = exchangeType;
            Key = key;
            Secret = secret;
            PassPhrase = passPhrase;
        }
    }
    
    
}