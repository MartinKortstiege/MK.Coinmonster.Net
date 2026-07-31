namespace CryptoManager.Net.UI.Models.ApiModels.Response
{
    public record ApiCopyGroupTradesToday
    {
        public int GroupId { get; set; }
        public int MasterTotal { get; set; }
        public int MasterLong { get; set; }
        public int MasterShort { get; set; }
        public int ChildTotal { get; set; }
        public int ChildLong { get; set; }
        public int ChildShort { get; set; }
    }
}
