using Bitunix.Net;
using Bitunix.Net.Clients;
using Bitunix.Net.Enums;
using Bitunix.Net.Interfaces.Clients;
using Bitunix.Net.Objects.Models;
using CryptoClients.Net.Models;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CryptoManager.Net.Copytrading.Bitunix
{
    public class BitunixMasterEventSourceFactory : IMasterEventSourceFactory
    {
        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;
        private readonly ILoggerFactory _loggerFactory;
        private readonly TimeSpan _pollInterval;

        public BitunixMasterEventSourceFactory(IDbContextFactory<TrackerContext> dbContextFactory, ILoggerFactory loggerFactory, IConfiguration configuration)
        {
            _dbContextFactory = dbContextFactory;
            _loggerFactory = loggerFactory;
            _pollInterval = TimeSpan.FromSeconds(configuration.GetValue<int?>("Bitunix:PollIntervalSeconds") ?? 5);
        }

        public IMasterEventSource Create(string exchange, TradingMode tradingMode, string userIdentifier, ExchangeCredentials credentials, string? environment)
        {
            // userIdentifier is always "copygroup-{group.Id}" - see MasterTrackerService.StartSessionAsync.
            // credentials is deliberately ignored - Bitunix isn't registered with CryptoClients.Net at all
            // (see MasterTrackerService's own defensive bypass for this exchange), so this looks up the
            // Master's real Key/Secret itself, straight off the CopyGroup, exactly like
            // SimulatorMasterEventSourceFactory already does for the same reason.
            var groupId = int.Parse(userIdentifier.Split('-')[1]);
            return new BitunixMasterEventSource(_dbContextFactory, _loggerFactory.CreateLogger<BitunixMasterEventSource>(), groupId, tradingMode, _pollInterval);
        }
    }

    /// <summary>
    /// IMasterEventSource for Bitunix - REST polling, not WebSocket. Bitunix.Net's private WebSocket channel
    /// only delivers untyped raw JSON (no documented schema or sample fixtures anywhere in the repo) - not an
    /// acceptable foundation for a real-money event source, confirmed decision with the user. Polls
    /// GetOrderHistoryAsync(status: Filled) on a fixed interval (Bitunix:PollIntervalSeconds, default 5s) and
    /// raises newly-seen fills as FuturesOrdersUpdated, mirroring SimulatorMasterEventSource's detached-loop
    /// shape (StartAsync must return almost immediately - MasterTrackerService.StartSessionAsync awaits every
    /// group's StartAsync sequentially, so blocking here would stall every other group's startup).
    /// </summary>
    public class BitunixMasterEventSource : IMasterEventSource
    {
        private const string MarginAsset = "USDT";

        private readonly IDbContextFactory<TrackerContext> _dbContextFactory;
        private readonly ILogger _logger;
        private readonly int _groupId;
        private readonly TimeSpan _pollInterval;

        private CancellationTokenSource? _cts;
        private Task? _pollTask;

        public TradingMode TradingMode { get; }

        public event Action<bool>? ConnectedChanged;
        public event Func<SharedSpotOrder[], Task>? SpotOrdersUpdated;
        public event Func<SharedFuturesOrder[], Task>? FuturesOrdersUpdated;
        public event Func<SharedPosition[], Task>? PositionsUpdated;

        public BitunixMasterEventSource(IDbContextFactory<TrackerContext> dbContextFactory, ILogger logger, int groupId, TradingMode tradingMode, TimeSpan pollInterval)
        {
            _dbContextFactory = dbContextFactory;
            _logger = logger;
            _groupId = groupId;
            TradingMode = tradingMode;
            _pollInterval = pollInterval;
        }

        public async Task<(bool Success, string? Error)> StartAsync(CancellationToken ct)
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            var group = await db.CopyGroups.Include(x => x.MasterAccount).SingleOrDefaultAsync(x => x.Id == _groupId, ct);
            if (group == null)
                return (false, "CopyGroup not found");

            // Defense-in-depth - only the dispatching factory should ever route here for a Bitunix account,
            // but this class must never poll against anything else regardless of how it got constructed.
            if (!string.Equals(group.MasterAccount.Exchange, "Bitunix", StringComparison.OrdinalIgnoreCase))
                return (false, "Master account is not a Bitunix account");

            var master = group.MasterAccount;
            var client = new BitunixRestClient(options =>
            {
                options.ApiCredentials = new BitunixApiCredentials(master.Key, master.Secret);
                options.Environment = BitunixEnvironment.Live;
            });

            // Fail the whole start if credentials don't actually work, matching
            // SdkMasterEventSource.WarmSymbolCacheAsync's identical "fail fast, retried on the next
            // config-watch pass" posture - a read-only call, places nothing.
            var check = await client.FuturesApi.Trading.GetPositionsAsync(ct: ct);
            if (!check.Success)
                return (false, $"Failed to connect to Bitunix: {check.Error?.Message}");

            var startTime = DateTime.UtcNow;

            _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var pollCts = _cts;
            _pollTask = Task.Run(() => PollLoopAsync(client.FuturesApi, startTime, pollCts.Token));

            ConnectedChanged?.Invoke(true);
            return (true, null);
        }

        public async Task StopAsync()
        {
            if (_cts == null)
                return;

            _cts.Cancel();
            if (_pollTask != null)
            {
                try
                {
                    await _pollTask;
                }
                catch (OperationCanceledException)
                {
                }
            }
            ConnectedChanged?.Invoke(false);
        }

        public ValueTask DisposeAsync()
        {
            _cts?.Cancel();
            return ValueTask.CompletedTask;
        }

        /// <summary>
        /// Detached background loop - nothing else ever awaits this, so every exception must be caught and
        /// logged here rather than left to crash silently (mirrors SimulatorMasterEventSource.RunReplayAsync's
        /// own reasoning for the same shape). A single failed poll iteration is logged and retried next tick
        /// rather than ending the loop - a transient Bitunix API hiccup must not permanently stop tracking a
        /// real Master account until the group is deactivated and reactivated by hand.
        /// </summary>
        private async Task PollLoopAsync(IBitunixRestClientFuturesApi futuresApi, DateTime startTime, CancellationToken ct)
        {
            var lastPollTime = startTime;

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    lastPollTime = await PollOnceAsync(futuresApi, lastPollTime, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "BitunixMasterEventSource: poll iteration failed for group {GroupId}", _groupId);
                }

                try
                {
                    await Task.Delay(_pollInterval, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        /// <summary>
        /// One poll iteration, split out from PollLoopAsync purely so it's independently testable against a
        /// fake IBitunixRestClientFuturesApi - returns the lastPollTime to use for the next iteration (advanced
        /// only if the poll found something newer, otherwise unchanged). The backward overlap (2x the poll
        /// interval) tolerates clock/latency slop between successive polls - relies on MasterTrackerService's
        /// own ProcessedMasterEvents dedup (keyed by (CopyGroupId, ExchangeEventId=OrderId)) to silently absorb
        /// any order re-returned by the overlap, rather than needing a second local dedup layer here.
        /// </summary>
        public async Task<DateTime> PollOnceAsync(IBitunixRestClientFuturesApi futuresApi, DateTime lastPollTime, CancellationToken ct)
        {
            var overlap = _pollInterval + _pollInterval;
            var result = await futuresApi.Trading.GetOrderHistoryAsync(status: OrderStatus.Filled, startTime: lastPollTime - overlap, ct: ct);
            if (!result.Success)
            {
                _logger.LogWarning("BitunixMasterEventSource: poll failed for group {GroupId}: {Error}", _groupId, result.Error?.Message);
                return lastPollTime;
            }

            if (result.Data.Orders.Length == 0)
                return lastPollTime;

            var withUpdateTime = result.Data.Orders.Where(x => x.UpdateTime != null).OrderBy(x => x.UpdateTime).ToList();
            var events = new List<SharedFuturesOrder>();
            foreach (var order in withUpdateTime)
                events.Add(await BuildSharedFuturesOrderAsync(futuresApi, order, ct));

            if (events.Count > 0 && FuturesOrdersUpdated != null)
                await FuturesOrdersUpdated.Invoke(events.ToArray());

            var maxUpdateTime = withUpdateTime.Max(x => x.UpdateTime);
            return maxUpdateTime != null && maxUpdateTime.Value > lastPollTime ? maxUpdateTime.Value : lastPollTime;
        }

        /// <summary>
        /// Side/ReduceOnly are read straight off the Bitunix order (unlike Simulator, which derives them from
        /// EventType+PositionSide) - MasterOrderClassifier only ever reads Side+ReduceOnly/IsCloseOrder off the
        /// order itself, never a separate PositionSide, so this transfers directly. AveragePrice needs an
        /// extra GetUserTradesAsync call - Bitunix's order model has no avg-fill-price field at all (only the
        /// order's own target Price, which is frequently absent for a Market order) - see
        /// BitunixChildTradingClient.ToSnapshotAsync's identical reasoning.
        /// </summary>
        private static async Task<SharedFuturesOrder> BuildSharedFuturesOrderAsync(IBitunixRestClientFuturesApi futuresApi, BitunixOrder order, CancellationToken ct)
        {
            decimal? averagePrice = order.Price;
            if ((order.QuantityFilled ?? 0m) > 0m)
            {
                var trades = await futuresApi.Trading.GetUserTradesAsync(orderId: order.OrderId, ct: ct);
                if (trades.Success && trades.Data.Trades.Length > 0)
                {
                    var totalQty = trades.Data.Trades.Sum(x => x.Quantity);
                    if (totalQty > 0m)
                        averagePrice = trades.Data.Trades.Sum(x => x.Quantity * x.Price) / totalQty;
                }
            }

            var baseAsset = SplitBase(order.Symbol);
            var quoteAsset = SplitQuote(order.Symbol);
            var sharedSymbol = new SharedSymbol(TradingMode.PerpetualLinear, baseAsset, quoteAsset);
            var side = order.Side == OrderSide.Sell ? SharedOrderSide.Sell : SharedOrderSide.Buy;

            return new SharedFuturesOrder(sharedSymbol, order.Symbol, order.OrderId, order.OrderType == OrderType.Market ? SharedOrderType.Market : SharedOrderType.Limit, side, SharedOrderStatus.Filled, order.CreateTime)
            {
                ClientOrderId = order.ClientOrderId,
                ReduceOnly = order.ReduceOnly,
                IsCloseOrder = order.ReduceOnly,
                QuantityFilled = new SharedOrderQuantity(baseAssetQuantity: order.QuantityFilled ?? order.Quantity),
                AveragePrice = averagePrice,
                UpdateTime = order.UpdateTime
            };
        }

        // Bitunix's order model only ever gives a combined "BTCUSDT"-style symbol string - USDT-margined-only
        // assumption, matching BitunixChildTradingClient's identical helper.
        private static string SplitBase(string symbol) => symbol.EndsWith(MarginAsset, StringComparison.OrdinalIgnoreCase) ? symbol[..^MarginAsset.Length] : symbol;
        private static string SplitQuote(string symbol) => symbol.EndsWith(MarginAsset, StringComparison.OrdinalIgnoreCase) ? MarginAsset : string.Empty;
    }
}
