namespace CryptoManager.Net.Models.Requests
{
    public class UpdateSignalSourceRequest
    {
        public string Label { get; set; } = string.Empty;
        public bool Enabled { get; set; } = true;

        /// <summary>Secret-declared keys: empty/missing value means "keep the existing stored value
        /// unchanged" - see SignalSourceConfigProtector.BuildForUpdate.</summary>
        public Dictionary<string, string> Config { get; set; } = [];
    }
}
