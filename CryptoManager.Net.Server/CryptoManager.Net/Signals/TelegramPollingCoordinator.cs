using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace CryptoManager.Net.Signals
{
    public class TelegramPollingCoordinator : ITelegramPollingCoordinator
    {
        private sealed class TokenLoop
        {
            public required string Token { get; init; }
            public required CancellationTokenSource Cts { get; init; }
            public Task LoopTask { get; set; } = Task.CompletedTask;
            public readonly List<(long ChatId, ITelegramChatHandler Handler)> Handlers = new();
            public long? LastUpdateId;
            public int ConsecutiveFailures;
        }

        private sealed class Registration : IDisposable
        {
            private readonly TelegramPollingCoordinator _owner;
            private readonly string _token;
            private readonly long _chatId;
            private readonly ITelegramChatHandler _handler;
            private bool _disposed;

            public Registration(TelegramPollingCoordinator owner, string token, long chatId, ITelegramChatHandler handler)
            {
                _owner = owner;
                _token = token;
                _chatId = chatId;
                _handler = handler;
            }

            public void Dispose()
            {
                if (_disposed)
                    return;
                _disposed = true;
                _owner.Unregister(_token, _chatId, _handler);
            }
        }

        private readonly ILogger<TelegramPollingCoordinator> _logger;
        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;
        private readonly ITelegramBotApiClient _apiClient;
        private readonly int _pollTimeoutSeconds;
        private readonly TimeSpan _minBackoff;
        private readonly TimeSpan _maxBackoff;

        private readonly object _lock = new();
        private readonly Dictionary<string, TokenLoop> _loops = new();

        public TelegramPollingCoordinator(ILogger<TelegramPollingCoordinator> logger, IConfiguration configuration, IDbContextFactory<TrackerContext> dbContextFactory, ITelegramBotApiClient apiClient)
        {
            _logger = logger;
            _dbContextFactory = dbContextFactory;
            _apiClient = apiClient;
            _pollTimeoutSeconds = configuration.GetValue<int?>("Signals:TelegramPollTimeoutSeconds") ?? 25;
            _minBackoff = TimeSpan.FromSeconds(configuration.GetValue<int?>("Signals:TelegramPollMinBackoffSeconds") ?? 5);
            _maxBackoff = TimeSpan.FromSeconds(configuration.GetValue<int?>("Signals:TelegramPollMaxBackoffSeconds") ?? 60);
        }

        public IDisposable RegisterChat(string token, long chatId, ITelegramChatHandler handler)
        {
            lock (_lock)
            {
                if (!_loops.TryGetValue(token, out var loop))
                {
                    loop = new TokenLoop { Token = token, Cts = new CancellationTokenSource() };
                    _loops[token] = loop;
                    loop.LoopTask = Task.Run(() => RunLoopAsync(loop, loop.Cts.Token));
                }
                loop.Handlers.Add((chatId, handler));
            }

            return new Registration(this, token, chatId, handler);
        }

        private void Unregister(string token, long chatId, ITelegramChatHandler handler)
        {
            lock (_lock)
            {
                if (!_loops.TryGetValue(token, out var loop))
                    return;

                loop.Handlers.RemoveAll(x => x.ChatId == chatId && ReferenceEquals(x.Handler, handler));
                if (loop.Handlers.Count == 0)
                {
                    _loops.Remove(token);
                    loop.Cts.Cancel();
                    // Not awaited - Dispose is synchronous, and the loop observes cancellation and exits on
                    // its own (same fire-and-forget-on-teardown posture as SignalEngineService's group
                    // workers). Any fault after this point is only logged, never surfaced here.
                    _ = loop.LoopTask.ContinueWith(t =>
                    {
                        if (t.Exception != null)
                            _logger.LogWarning(t.Exception, "TelegramPollingCoordinator: loop for a token faulted during/after shutdown");
                    }, TaskScheduler.Default);
                    loop.Cts.Dispose();
                }
            }
        }

        private async Task RunLoopAsync(TokenLoop loop, CancellationToken ct)
        {
            var tokenHash = HashToken(loop.Token);
            loop.LastUpdateId = await LoadOffsetAsync(tokenHash, ct);
            var backoff = _minBackoff;

            while (!ct.IsCancellationRequested)
            {
                TelegramApiResult<IReadOnlyList<TelegramUpdate>> result;
                try
                {
                    result = await _apiClient.GetUpdatesAsync(loop.Token, loop.LastUpdateId != null ? loop.LastUpdateId + 1 : null, _pollTimeoutSeconds, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (ct.IsCancellationRequested)
                    break;

                if (result.Success)
                {
                    loop.ConsecutiveFailures = 0;
                    backoff = _minBackoff;
                    await DispatchBatchAsync(loop, result.Data!, ct);
                    await NotifyHealthAsync(loop, success: true, isHardAuthError: false, error: null, ct);
                }
                else
                {
                    loop.ConsecutiveFailures++;
                    var isHardAuthError = result.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
                    await NotifyHealthAsync(loop, success: false, isHardAuthError, result.Error, ct);

                    _logger.LogWarning("TelegramPollingCoordinator: poll failed (consecutive={Count}, hardAuthError={Hard}): {Error}", loop.ConsecutiveFailures, isHardAuthError, result.Error);

                    // A bad token won't fix itself by retrying quickly - still re-checked periodically (the
                    // user might fix the config), but not hammered like a transient network blip.
                    var delay = isHardAuthError ? _maxBackoff : backoff;
                    try { await Task.Delay(delay, ct); }
                    catch (OperationCanceledException) { break; }

                    if (!isHardAuthError)
                        backoff = TimeSpan.FromSeconds(Math.Min(backoff.TotalSeconds * 2, _maxBackoff.TotalSeconds));
                }
            }
        }

        private async Task DispatchBatchAsync(TokenLoop loop, IReadOnlyList<TelegramUpdate> updates, CancellationToken ct)
        {
            if (updates.Count == 0)
                return;

            List<(long ChatId, ITelegramChatHandler Handler)> handlersSnapshot;
            lock (_lock) { handlersSnapshot = loop.Handlers.ToList(); }

            long maxUpdateId = loop.LastUpdateId ?? 0;
            foreach (var update in updates)
            {
                maxUpdateId = Math.Max(maxUpdateId, update.UpdateId);

                var isEdit = update.Kind is TelegramUpdateKind.EditedMessage or TelegramUpdateKind.EditedChannelPost;
                var isChannelPost = update.Kind is TelegramUpdateKind.ChannelPost or TelegramUpdateKind.EditedChannelPost;
                var flat = new TelegramFlatMessage(update.Chat.Id, update.MessageId, update.Text ?? update.Caption, update.Date, isChannelPost, update.ReplyToMessageId);

                foreach (var (_, handler) in handlersSnapshot.Where(x => x.ChatId == update.Chat.Id))
                {
                    try
                    {
                        await handler.HandleMessageAsync(flat, isEdit, ct);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "TelegramPollingCoordinator: a chat handler threw while processing chat {ChatId} message {MessageId}", update.Chat.Id, update.MessageId);
                    }
                }
            }

            loop.LastUpdateId = maxUpdateId;
            await SaveOffsetAsync(HashToken(loop.Token), maxUpdateId, ct);
        }

        private async Task NotifyHealthAsync(TokenLoop loop, bool success, bool isHardAuthError, string? error, CancellationToken ct)
        {
            List<ITelegramChatHandler> handlersSnapshot;
            lock (_lock) { handlersSnapshot = loop.Handlers.Select(x => x.Handler).Distinct().ToList(); }

            foreach (var handler in handlersSnapshot)
            {
                try
                {
                    await handler.OnPollHealthAsync(success, loop.ConsecutiveFailures, isHardAuthError, error, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "TelegramPollingCoordinator: a chat handler threw from OnPollHealthAsync");
                }
            }
        }

        private async Task<long?> LoadOffsetAsync(string tokenHash, CancellationToken ct)
        {
            using var db = _dbContextFactory.CreateDbContext();
            var state = await db.TelegramPollStates.AsNoTracking().SingleOrDefaultAsync(x => x.TokenHash == tokenHash, ct);
            return state?.LastUpdateId;
        }

        private async Task SaveOffsetAsync(string tokenHash, long lastUpdateId, CancellationToken ct)
        {
            using var db = _dbContextFactory.CreateDbContext();
            var state = await db.TelegramPollStates.SingleOrDefaultAsync(x => x.TokenHash == tokenHash, ct);
            if (state == null)
            {
                state = new TelegramPollState { TokenHash = tokenHash };
                db.TelegramPollStates.Add(state);
            }
            state.LastUpdateId = lastUpdateId;
            state.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        private static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }
}
