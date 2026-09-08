using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mko.CryptoSeeker.Services.CryptoManagerClient.Internal
{
    internal static class CryptoManagerJson
    {
        public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter() }
        };
    }
}
