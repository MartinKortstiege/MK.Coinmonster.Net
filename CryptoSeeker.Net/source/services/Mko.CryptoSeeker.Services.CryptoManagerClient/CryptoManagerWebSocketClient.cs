using Mko.CryptoSeeker.Services.CryptoManagerClient.Auth;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Dto;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Internal;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;

namespace Mko.CryptoSeeker.Services.CryptoManagerClient
{
    /// <summary>
    /// Client for the CryptoManager server's /ws protocol (Authenticate/Subscribe/Unsubscribe envelope).
    /// Only the Ticker topic is exposed today - that's all CryptoSeeker needs (see SI-3 AC4); historical
    /// candles stay REST-only via <see cref="CryptoManagerRestClient.GetKlinesAsync"/>, there is no Kline
    /// streaming topic on the server. Reconnects with a fixed backoff and resubscribes every topic that was
    /// still active at the time of the drop.
    /// </summary>
    public class CryptoManagerWebSocketClient : IAsyncDisposable
    {
        private readonly Uri _wsUri;
        private readonly ICryptoManagerAuthStore _authStore;
        private readonly ConcurrentDictionary<string, Action<ApiTicker>> _tickerCallbacks = new();
        private readonly ConcurrentDictionary<string, string> _tickerSymbolsBySubscriptionId = new();
        private readonly SemaphoreSlim _connectLock = new(1, 1);

        private ClientWebSocket? _socket;
        private CancellationTokenSource? _receiveLoopCts;
        private bool _disposed;

        public CryptoManagerWebSocketClient(Uri serverBaseAddress, ICryptoManagerAuthStore authStore)
        {
            var scheme = serverBaseAddress.Scheme == "https" ? "wss" : "ws";
            _wsUri = new UriBuilder(serverBaseAddress) { Scheme = scheme, Path = "/ws" }.Uri;
            _authStore = authStore;
        }

        public async Task<IDisposable> SubscribeTickerAsync(string symbolId, Action<ApiTicker> onUpdate, CancellationToken ct = default)
        {
            await EnsureConnectedAsync(ct);

            var subscriptionId = Guid.NewGuid().ToString("N");
            _tickerCallbacks[subscriptionId] = onUpdate;
            _tickerSymbolsBySubscriptionId[subscriptionId] = symbolId;
            await SendSubscribeAsync(subscriptionId, symbolId, ct);
            return new Subscription(this, subscriptionId);
        }

        private async Task UnsubscribeAsync(string subscriptionId)
        {
            if (!_tickerSymbolsBySubscriptionId.TryRemove(subscriptionId, out var symbolId))
                return;

            _tickerCallbacks.TryRemove(subscriptionId, out _);
            try
            {
                await SendAsync(new { id = subscriptionId, action = "Unsubscribe", topic = "Ticker", symbol = symbolId }, CancellationToken.None);
            }
            catch
            {
                // Best effort - if the socket is down there's nothing to unsubscribe from server-side anyway,
                // and a reconnect will simply not resubscribe this id since it's already removed above.
            }
        }

        private async Task EnsureConnectedAsync(CancellationToken ct)
        {
            await _connectLock.WaitAsync(ct);
            try
            {
                if (_socket?.State == WebSocketState.Open)
                    return;

                _socket?.Dispose();
                _socket = new ClientWebSocket();
                await _socket.ConnectAsync(_wsUri, ct);

                var jwt = await _authStore.GetJwtAsync();
                if (!string.IsNullOrEmpty(jwt))
                    await SendAsync(new { id = "0", action = "Authenticate", jwt }, ct);

                _receiveLoopCts?.Cancel();
                _receiveLoopCts = new CancellationTokenSource();
                var socket = _socket;
                var loopToken = _receiveLoopCts.Token;
                _ = Task.Run(() => ReceiveLoopAsync(socket, loopToken));

                foreach (var (subscriptionId, symbolId) in _tickerSymbolsBySubscriptionId.ToArray())
                    await SendSubscribeAsync(subscriptionId, symbolId, ct);
            }
            finally
            {
                _connectLock.Release();
            }
        }

        private Task SendSubscribeAsync(string subscriptionId, string symbolId, CancellationToken ct)
            => SendAsync(new { id = subscriptionId, action = "Subscribe", topic = "Ticker", symbol = symbolId }, ct);

        private async Task SendAsync(object message, CancellationToken ct)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message, CryptoManagerJson.Options);
            await _socket!.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
        }

        private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken ct)
        {
            var buffer = new byte[16 * 1024];
            using var messageBuffer = new MemoryStream();
            try
            {
                while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
                {
                    var result = await socket.ReceiveAsync(buffer, ct);
                    if (result.MessageType == WebSocketMessageType.Close)
                        break;

                    messageBuffer.Write(buffer, 0, result.Count);
                    if (!result.EndOfMessage)
                        continue;

                    HandleMessage(messageBuffer.ToArray());
                    messageBuffer.SetLength(0);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                // Falls through to the reconnect attempt below - any socket error (drop, reset, timeout)
                // is recovered the same way: reconnect, re-authenticate, resubscribe everything active.
            }

            if (!ct.IsCancellationRequested && !_disposed)
                _ = ReconnectWithBackoffAsync();
        }

        private async Task ReconnectWithBackoffAsync()
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (_disposed)
                return;

            try
            {
                await EnsureConnectedAsync(CancellationToken.None);
            }
            catch
            {
                _ = ReconnectWithBackoffAsync();
            }
        }

        private void HandleMessage(byte[] bytes)
        {
            if (bytes.Length == 0)
                return;

            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            if (!root.TryGetProperty("id", out var idProperty) || !root.TryGetProperty("data", out var dataProperty))
                return;

            var subscriptionId = idProperty.GetString();
            if (subscriptionId == null || !_tickerCallbacks.TryGetValue(subscriptionId, out var callback))
                return;

            var ticker = dataProperty.Deserialize<ApiTicker>(CryptoManagerJson.Options);
            if (ticker != null)
                callback(ticker);
        }

        public async ValueTask DisposeAsync()
        {
            _disposed = true;
            _receiveLoopCts?.Cancel();
            if (_socket != null)
            {
                try { await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Client shutdown", CancellationToken.None); }
                catch { /* already closed/broken - nothing to clean up on the wire */ }
                _socket.Dispose();
            }
        }

        private class Subscription(CryptoManagerWebSocketClient client, string subscriptionId) : IDisposable
        {
            public void Dispose() => _ = client.UnsubscribeAsync(subscriptionId);
        }
    }
}
