using System.Text;

namespace Mko.CryptoSeeker.Services.CryptoManagerClient.Internal
{
    internal class QueryStringBuilder
    {
        private readonly StringBuilder _builder = new();

        public QueryStringBuilder Add(string key, string? value)
        {
            if (string.IsNullOrEmpty(value))
                return this;

            _builder.Append(_builder.Length == 0 ? '?' : '&');
            _builder.Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(value));
            return this;
        }

        public override string ToString() => _builder.ToString();
    }
}
