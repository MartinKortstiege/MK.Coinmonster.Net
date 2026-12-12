using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace CryptoManager.Net.Signals
{
    public class TelegramBotApiClient : ITelegramBotApiClient
    {
        private const string BaseUrl = "https://api.telegram.org";

        private readonly HttpClient _httpClient;
        private readonly ILogger<TelegramBotApiClient> _logger;

        public TelegramBotApiClient(HttpClient httpClient, ILogger<TelegramBotApiClient> logger)
        {
            _httpClient = httpClient;
            _logger = logger;
        }

        public Task<TelegramApiResult<TelegramBotInfo>> GetMeAsync(string botToken, CancellationToken ct)
            => CallAsync(botToken, "getMe", result => new TelegramBotInfo(
                result.GetProperty("id").GetInt64(),
                result.TryGetProperty("username", out var u) ? u.GetString() ?? "" : ""), ct);

        public Task<TelegramApiResult<TelegramChatInfo>> GetChatAsync(string botToken, long chatId, CancellationToken ct)
            => CallAsync(botToken, $"getChat?chat_id={chatId}", result => new TelegramChatInfo(
                result.GetProperty("id").GetInt64(),
                result.GetProperty("type").GetString() ?? "",
                result.TryGetProperty("title", out var t) ? t.GetString() : null,
                result.TryGetProperty("username", out var u) ? u.GetString() : null), ct);

        public Task<TelegramApiResult<TelegramChatMemberInfo>> GetChatMemberAsync(string botToken, long chatId, long userId, CancellationToken ct)
            => CallAsync(botToken, $"getChatMember?chat_id={chatId}&user_id={userId}", result => new TelegramChatMemberInfo(
                result.GetProperty("status").GetString() ?? ""), ct);

        private static readonly (string Field, TelegramUpdateKind Kind)[] MessageFields =
        [
            ("message", TelegramUpdateKind.Message),
            ("channel_post", TelegramUpdateKind.ChannelPost),
            ("edited_message", TelegramUpdateKind.EditedMessage),
            ("edited_channel_post", TelegramUpdateKind.EditedChannelPost)
        ];

        public async Task<TelegramApiResult<IReadOnlyList<TelegramUpdate>>> GetUpdatesAsync(string botToken, long? offset, int timeoutSeconds, CancellationToken ct)
        {
            var allowedUpdates = string.Join(",", MessageFields.Select(x => $"\"{x.Field}\""));
            var offsetParam = offset != null ? $"&offset={offset.Value}" : "";
            var url = $"getUpdates?timeout={timeoutSeconds}&allowed_updates=[{allowedUpdates}]{offsetParam}";

            return await CallAsync(botToken, url, result =>
            {
                var updates = new List<TelegramUpdate>();
                foreach (var update in result.EnumerateArray())
                {
                    var updateId = update.GetProperty("update_id").GetInt64();

                    foreach (var (field, kind) in MessageFields)
                    {
                        if (!update.TryGetProperty(field, out var message) || !message.TryGetProperty("chat", out var chatElement))
                            continue;

                        var chat = new TelegramChatInfo(
                            chatElement.GetProperty("id").GetInt64(),
                            chatElement.GetProperty("type").GetString() ?? "",
                            chatElement.TryGetProperty("title", out var t) ? t.GetString() : null,
                            chatElement.TryGetProperty("username", out var u) ? u.GetString() : null);

                        updates.Add(new TelegramUpdate(
                            updateId, kind, chat,
                            message.GetProperty("message_id").GetInt64(),
                            message.TryGetProperty("text", out var text) ? text.GetString() : null,
                            message.TryGetProperty("caption", out var caption) ? caption.GetString() : null,
                            message.TryGetProperty("date", out var date) ? date.GetInt64() : 0,
                            message.TryGetProperty("reply_to_message", out var reply) && reply.TryGetProperty("message_id", out var replyId) ? replyId.GetInt64() : null,
                            message.TryGetProperty("message_thread_id", out var threadId) ? threadId.GetInt64() : null));
                        break; // a single update only ever carries one of the MessageFields
                    }
                }
                return (IReadOnlyList<TelegramUpdate>)updates;
            }, ct, resultIsArray: true);
        }

        /// <summary>Shared request/response/error-parsing plumbing for every Telegram Bot API call - "result"
        /// passed to parseResult is either the "result" object (default) or the "result" array
        /// (resultIsArray, for getUpdates) from Telegram's {"ok":true,"result":...} envelope. StatusCode is
        /// always set from the real HTTP response (even on a Telegram-level ok:false failure) - null only
        /// when the request itself never completed (caught below).</summary>
        private async Task<TelegramApiResult<T>> CallAsync<T>(string botToken, string methodAndQuery, Func<JsonElement, T> parseResult, CancellationToken ct, bool resultIsArray = false)
        {
            try
            {
                using var response = await _httpClient.GetAsync($"{BaseUrl}/bot{botToken}/{methodAndQuery}", ct);
                var body = await response.Content.ReadAsStringAsync(ct);

                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                var ok = root.TryGetProperty("ok", out var okProp) && okProp.GetBoolean();
                if (!ok)
                {
                    var description = root.TryGetProperty("description", out var d) ? d.GetString() : null;
                    return new TelegramApiResult<T>(false, default, description ?? $"Telegram returned {(int)response.StatusCode} {response.StatusCode}", response.StatusCode);
                }

                if (!root.TryGetProperty("result", out var result) || (resultIsArray && result.ValueKind != JsonValueKind.Array))
                    return new TelegramApiResult<T>(false, default, "Telegram response missing 'result'", response.StatusCode);

                return new TelegramApiResult<T>(true, parseResult(result), null, response.StatusCode);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "TelegramBotApiClient: call to {Method} failed", methodAndQuery);
                return new TelegramApiResult<T>(false, default, ex.Message);
            }
        }
    }
}
