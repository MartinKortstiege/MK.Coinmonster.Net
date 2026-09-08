namespace Mko.CryptoSeeker.Services.CryptoManagerClient.Dto
{
    public class ApiUser
    {
        public int Id { get; set; }
        public string Email { get; set; } = string.Empty;
        public string Jwt { get; set; } = string.Empty;
    }
}
