using Bybit.Net.Clients;
using Bybit.Net.Enums;
using Bybit.Net.Objects.Models.V5;

namespace CryptoManager.Net.Copytrading.MasterSimulator
{
    /// <summary>Sync-in-sync tolerance for position size, matching CopySyncCalculator.SyncThresholdPct in the main app (kept as a separate literal here - this tool deliberately doesn't reference the Server project to stay a small, self-contained standalone console app).</summary>
    public class MasterSimulatorRunner
    {
        private const decimal QtyTolerancePct = 0.02m;
        private const decimal PriceTolerancePct = 0.01m;

        private enum ExistingAction { SetTp, SetSl, Enlarge, Reduce, Close }
        private static readonly ExistingAction[] Actions = Enum.GetValues<ExistingAction>();

        private readonly SimulatorOptions _options;
        private readonly BybitRestClient _masterClient;
        private readonly List<(int ChildAccountId, BybitRestClient Client, decimal Factor)> _children;
        private readonly CsvActionLogger _csv;
        private readonly Random _random = new();
        private readonly List<SimulatedPosition> _positions = new();
        private readonly HashSet<string> _hedgeModeEnsured = new();
        private readonly Dictionary<string, (decimal QtyStep, decimal MinQty, int PriceScale)> _symbolRulesCache = new();
        private List<string> _topCoinPool = new();
        private int _tradeIdCounter;

        public MasterSimulatorRunner(SimulatorOptions options, BybitRestClient masterClient, List<(int, BybitRestClient, decimal)> children, CsvActionLogger csv)
        {
            _options = options;
            _masterClient = masterClient;
            _children = children;
            _csv = csv;
        }

        public async Task RunAsync(CancellationToken ct)
        {
            await LoadTopCoinPoolAsync(ct);
            Console.WriteLine($"Loaded {_topCoinPool.Count} candidate coins (top {_options.TopCoinCount} by 24h turnover).");
            Console.WriteLine("Running - Ctrl+C to stop.\n");

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await TickAsync(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  [error] Tick failed unexpectedly: {ex.Message}");
                }

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(_options.IntervalSeconds), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            Console.WriteLine($"\nStopped. {_positions.Count} position(s) left open on the Master (not auto-closed) - see the CSV for the full action log.");
        }

        private async Task TickAsync(CancellationToken ct)
        {
            var openSymbols = _positions.Select(x => x.Symbol).Distinct().ToList();
            // Hedge mode: a symbol with exactly one side open still counts as one "coin" toward the
            // concurrency limit, but the missing side can always be opened regardless of that limit -
            // it's the same coin, not a new one.
            var hedgeCandidates = _options.Mode == SimulatorMode.Hedge
                ? openSymbols.Where(s => _positions.Count(p => p.Symbol == s) == 1).ToList()
                : [];
            var canOpenBrandNewSymbol = openSymbols.Count < _options.ConcurrentCoins;
            var canOpenAnything = canOpenBrandNewSymbol || hedgeCandidates.Count > 0;

            if (_positions.Count == 0 || (canOpenAnything && _random.Next(2) == 0))
            {
                if (hedgeCandidates.Count > 0 && (!canOpenBrandNewSymbol || _random.Next(2) == 0))
                    await OpenOppositeSideAsync(hedgeCandidates[_random.Next(hedgeCandidates.Count)], ct);
                else if (canOpenBrandNewSymbol)
                    await OpenNewSymbolAsync(ct);
                else
                    Console.WriteLine("  Nothing available to open this tick (coin limit reached).");
                return;
            }

            var target = _positions[_random.Next(_positions.Count)];
            switch (Actions[_random.Next(Actions.Length)])
            {
                case ExistingAction.SetTp: await SetTpAsync(target, ct); break;
                case ExistingAction.SetSl: await SetSlAsync(target, ct); break;
                case ExistingAction.Enlarge: await EnlargePositionAsync(target, ct); break;
                case ExistingAction.Reduce: await ReducePositionAsync(target, ct); break;
                case ExistingAction.Close: await ClosePositionAsync(target, ct); break;
            }
        }

        private async Task OpenNewSymbolAsync(CancellationToken ct)
        {
            var candidates = _topCoinPool.Where(b => !_positions.Any(p => p.BaseAsset == b)).ToList();
            if (candidates.Count == 0)
            {
                Console.WriteLine("  No fresh coins left in the pool.");
                return;
            }

            var baseAsset = candidates[_random.Next(candidates.Count)];
            var side = _options.Mode switch
            {
                SimulatorMode.Short => SimSide.Short,
                SimulatorMode.Hedge => _random.Next(2) == 0 ? SimSide.Long : SimSide.Short,
                _ => SimSide.Long
            };
            await OpenPositionAsync($"{baseAsset}USDT", baseAsset, side, ct);
        }

        private async Task OpenOppositeSideAsync(string symbol, CancellationToken ct)
        {
            var existing = _positions.First(p => p.Symbol == symbol);
            var newSide = existing.Side == SimSide.Long ? SimSide.Short : SimSide.Long;
            await OpenPositionAsync(symbol, existing.BaseAsset, newSide, ct);
        }

        private async Task OpenPositionAsync(string symbol, string baseAsset, SimSide side, CancellationToken ct)
        {
            await EnsureHedgeModeAsync(symbol, ct);

            var rules = await GetSymbolRulesAsync(symbol, ct);
            var price = rules != null ? await GetLastPriceAsync(symbol, ct) : null;
            if (rules == null || price == null)
            {
                Console.WriteLine($"  Could not fetch rules/price for {symbol}, skipping open.");
                return;
            }

            var positionIdx = _options.Mode == SimulatorMode.Hedge
                ? (side == SimSide.Long ? PositionIdx.BuyHedgeMode : PositionIdx.SellHedgeMode)
                : PositionIdx.OneWayMode;
            var qty = RoundToStep(_options.OrderSizeUsdt / price.Value, rules.Value.QtyStep, rules.Value.MinQty);
            var orderSide = side == SimSide.Long ? OrderSide.Buy : OrderSide.Sell;

            var result = await _masterClient.V5Api.Trading.PlaceOrderAsync(Category.Linear, symbol, orderSide, NewOrderType.Market, qty, positionIdx: positionIdx, ct: ct);

            var position = new SimulatedPosition
            {
                TradeId = $"SIM-{++_tradeIdCounter}",
                Symbol = symbol,
                BaseAsset = baseAsset,
                Side = side,
                PositionIdx = positionIdx,
                Quantity = qty,
                EntryPrice = price.Value,
                QuantityStep = rules.Value.QtyStep,
                MinOrderQuantity = rules.Value.MinQty
            };
            if (result.Success)
                _positions.Add(position);

            await VerifyAndLogAsync(position, "OpenPosition", result.Success, $"qty={qty} @~{price}", result.Error?.Message,
                (pos, factor) => pos != null && WithinTolerance(pos.Quantity, qty * factor, QtyTolerancePct),
                (pos, factor) => $"qty~{qty * factor:0.########}",
                pos => pos == null ? "no position" : $"qty={pos.Quantity}",
                ct);
        }

        private async Task EnlargePositionAsync(SimulatedPosition position, CancellationToken ct)
        {
            var price = await GetLastPriceAsync(position.Symbol, ct);
            if (price == null)
            {
                Console.WriteLine($"  Could not fetch price for {position.Symbol}, skipping enlarge.");
                return;
            }

            var addQty = RoundToStep(_options.OrderSizeUsdt / price.Value, position.QuantityStep, position.MinOrderQuantity);
            var orderSide = position.Side == SimSide.Long ? OrderSide.Buy : OrderSide.Sell;
            var result = await _masterClient.V5Api.Trading.PlaceOrderAsync(Category.Linear, position.Symbol, orderSide, NewOrderType.Market, addQty, positionIdx: position.PositionIdx, ct: ct);

            var newQty = position.Quantity + (result.Success ? addQty : 0m);
            if (result.Success)
                position.Quantity = newQty;

            await VerifyAndLogAsync(position, "EnlargePosition", result.Success, $"+{addQty} -> {newQty}", result.Error?.Message,
                (pos, factor) => pos != null && WithinTolerance(pos.Quantity, newQty * factor, QtyTolerancePct),
                (pos, factor) => $"qty~{newQty * factor:0.########}",
                pos => pos == null ? "no position" : $"qty={pos.Quantity}",
                ct);
        }

        private async Task ReducePositionAsync(SimulatedPosition position, CancellationToken ct)
        {
            // Random 20-60% of current size - ClosePosition is the dedicated "reduce to zero" action, this
            // one must always leave something open behind.
            var reduceFraction = 0.2m + (decimal)_random.NextDouble() * 0.4m;
            var reduceQty = RoundToStep(position.Quantity * reduceFraction, position.QuantityStep, position.QuantityStep);
            if (reduceQty >= position.Quantity)
                reduceQty = Math.Max(position.QuantityStep, position.Quantity - position.MinOrderQuantity);
            if (reduceQty <= 0)
            {
                Console.WriteLine($"  {position.Symbol} {position.Side} too small to reduce further, skipping.");
                return;
            }

            var orderSide = position.Side == SimSide.Long ? OrderSide.Sell : OrderSide.Buy;
            var result = await _masterClient.V5Api.Trading.PlaceOrderAsync(Category.Linear, position.Symbol, orderSide, NewOrderType.Market, reduceQty, positionIdx: position.PositionIdx, reduceOnly: true, ct: ct);

            var newQty = position.Quantity - (result.Success ? reduceQty : 0m);
            if (result.Success)
                position.Quantity = newQty;

            await VerifyAndLogAsync(position, "ReducePosition", result.Success, $"-{reduceQty} -> {newQty}", result.Error?.Message,
                (pos, factor) => pos != null && WithinTolerance(pos.Quantity, newQty * factor, QtyTolerancePct),
                (pos, factor) => $"qty~{newQty * factor:0.########}",
                pos => pos == null ? "no position" : $"qty={pos.Quantity}",
                ct);
        }

        private async Task ClosePositionAsync(SimulatedPosition position, CancellationToken ct)
        {
            var orderSide = position.Side == SimSide.Long ? OrderSide.Sell : OrderSide.Buy;
            var result = await _masterClient.V5Api.Trading.PlaceOrderAsync(Category.Linear, position.Symbol, orderSide, NewOrderType.Market, position.Quantity, positionIdx: position.PositionIdx, reduceOnly: true, ct: ct);
            if (result.Success)
                _positions.Remove(position);

            await VerifyAndLogAsync(position, "ClosePosition", result.Success, $"closed {position.Quantity}", result.Error?.Message,
                (pos, factor) => pos == null || pos.Quantity == 0,
                (pos, factor) => "flat",
                pos => pos == null || pos.Quantity == 0 ? "flat" : $"qty={pos.Quantity}",
                ct);
        }

        private async Task SetTpAsync(SimulatedPosition position, CancellationToken ct)
        {
            var offsetPct = 0.02m + (decimal)_random.NextDouble() * 0.03m; // 2-5% from entry
            var priceScale = await GetPriceScaleAsync(position.Symbol, ct);
            var tpPrice = Math.Round(position.Side == SimSide.Long ? position.EntryPrice * (1 + offsetPct) : position.EntryPrice * (1 - offsetPct), priceScale);

            var result = await _masterClient.V5Api.Trading.SetTradingStopAsync(Category.Linear, position.Symbol, position.PositionIdx, takeProfit: tpPrice, ct: ct);
            if (result.Success)
                position.TpPrice = tpPrice;

            // Mirrors CopyTradeExecutor.HandleTpSlEventAsync: the Child's TP is set at the same *percentage
            // offset from its own entry*, not a raw copy of the Master's price.
            await VerifyAndLogAsync(position, "SetTp", result.Success, $"TP={tpPrice} ({offsetPct:P1} from entry {position.EntryPrice})", result.Error?.Message,
                (pos, factor) => pos?.TakeProfit is > 0 && pos.AveragePrice is > 0 && WithinTolerance(pos.TakeProfit.Value, ExpectedChildPrice(pos.AveragePrice.Value, position.Side, offsetPct), PriceTolerancePct),
                (pos, factor) => pos?.AveragePrice is > 0 ? $"TP~{ExpectedChildPrice(pos.AveragePrice.Value, position.Side, offsetPct):0.####} ({offsetPct:P1} from its own entry {pos.AveragePrice})" : "unknown (no Child entry price yet)",
                pos => pos?.TakeProfit is > 0 ? $"TP={pos.TakeProfit}" : "no TP set",
                ct);
        }

        private async Task SetSlAsync(SimulatedPosition position, CancellationToken ct)
        {
            var offsetPct = 0.02m + (decimal)_random.NextDouble() * 0.03m; // 2-5% from entry, opposite direction from TP
            var priceScale = await GetPriceScaleAsync(position.Symbol, ct);
            var slPrice = Math.Round(position.Side == SimSide.Long ? position.EntryPrice * (1 - offsetPct) : position.EntryPrice * (1 + offsetPct), priceScale);

            var result = await _masterClient.V5Api.Trading.SetTradingStopAsync(Category.Linear, position.Symbol, position.PositionIdx, stopLoss: slPrice, ct: ct);
            if (result.Success)
                position.SlPrice = slPrice;

            var negatedOffsetPct = -offsetPct;
            await VerifyAndLogAsync(position, "SetSl", result.Success, $"SL={slPrice} ({offsetPct:P1} from entry {position.EntryPrice})", result.Error?.Message,
                (pos, factor) => pos?.StopLoss is > 0 && pos.AveragePrice is > 0 && WithinTolerance(pos.StopLoss.Value, ExpectedChildPrice(pos.AveragePrice.Value, position.Side, negatedOffsetPct), PriceTolerancePct),
                (pos, factor) => pos?.AveragePrice is > 0 ? $"SL~{ExpectedChildPrice(pos.AveragePrice.Value, position.Side, negatedOffsetPct):0.####} ({offsetPct:P1} from its own entry {pos.AveragePrice})" : "unknown (no Child entry price yet)",
                pos => pos?.StopLoss is > 0 ? $"SL={pos.StopLoss}" : "no SL set",
                ct);
        }

        private static decimal ExpectedChildPrice(decimal childEntryPrice, SimSide side, decimal offsetPct)
            => side == SimSide.Long ? childEntryPrice * (1 + offsetPct) : childEntryPrice * (1 - offsetPct);

        /// <summary>
        /// Polls every enabled Child until the given condition is met or the configured verify-timeout
        /// elapses, then writes one CSV row + console line per Child - independent of whether it matched,
        /// so a timeout still leaves a full "expected vs actual" record behind rather than nothing.
        /// </summary>
        private async Task VerifyAndLogAsync(SimulatedPosition position, string action, bool masterSuccess, string masterDetail, string? masterError,
            Func<BybitPosition?, decimal, bool> isExpected, Func<BybitPosition?, decimal, string> describeExpected, Func<BybitPosition?, string> describeActual,
            CancellationToken ct)
        {
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} {action} {position.Symbol} {position.Side} [{position.TradeId}] - master {(masterSuccess ? "ok" : "FAILED: " + masterError)}");

            foreach (var (childAccountId, childClient, factor) in _children)
            {
                BybitPosition? childPos = null;
                var ok = false;
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(_options.VerifyTimeoutSeconds);
                do
                {
                    childPos = await GetChildPositionAsync(childClient, position.Symbol, position.Side, ct);
                    ok = masterSuccess && isExpected(childPos, factor);
                    if (ok)
                        break;
                    await Task.Delay(1000, ct);
                } while (DateTime.UtcNow < deadline);

                var row = new CsvActionRow
                {
                    TradeId = position.TradeId,
                    Action = action,
                    Symbol = position.Symbol,
                    Side = position.Side.ToString(),
                    MasterOrderSuccess = masterSuccess,
                    MasterDetail = masterDetail,
                    ChildAccountId = childAccountId,
                    ExpectedChildState = masterSuccess ? describeExpected(childPos, factor) : "n/a (master action failed)",
                    ActualChildState = describeActual(childPos),
                    Result = masterSuccess && ok ? "OK" : "FAIL",
                    ErrorMessage = masterError ?? ""
                };
                _csv.Write(row);
                Console.WriteLine($"  [{row.Result}] child {childAccountId}: expected={row.ExpectedChildState} actual={row.ActualChildState}");
            }
        }

        private async Task<BybitPosition?> GetChildPositionAsync(BybitRestClient client, string symbol, SimSide side, CancellationToken ct)
        {
            var result = await client.V5Api.Trading.GetPositionsAsync(Category.Linear, symbol: symbol, ct: ct);
            if (!result.Success)
                return null;

            var positions = result.Data.List.Where(x => x.Quantity != 0).ToList();
            // Hedge-mode Child: match the specific side's slot. OneWay-mode Child: only one slot regardless
            // of side - see SdkChildTradingClient's identical matching logic in the main app.
            var wantIdx = side == SimSide.Long ? PositionIdx.BuyHedgeMode : PositionIdx.SellHedgeMode;
            return positions.FirstOrDefault(x => x.PositionIdx == wantIdx) ?? positions.FirstOrDefault(x => x.PositionIdx == PositionIdx.OneWayMode);
        }

        private async Task EnsureHedgeModeAsync(string symbol, CancellationToken ct)
        {
            if (_options.Mode != SimulatorMode.Hedge || !_hedgeModeEnsured.Add(symbol))
                return;

            var result = await _masterClient.V5Api.Account.SwitchPositionModeAsync(Category.Linear, PositionMode.BothSides, symbol: symbol, ct: ct);
            if (!result.Success)
                Console.WriteLine($"  [warn] Could not switch {symbol} to Hedge mode ({result.Error?.Message}) - may already be Hedge, or Bybit refused because of an existing position/order.");
        }

        private async Task<(decimal QtyStep, decimal MinQty, int PriceScale)?> GetSymbolRulesAsync(string symbol, CancellationToken ct)
        {
            if (_symbolRulesCache.TryGetValue(symbol, out var cached))
                return cached;

            var result = await _masterClient.V5Api.ExchangeData.GetLinearInverseSymbolsAsync(Category.Linear, symbol: symbol, ct: ct);
            if (!result.Success || result.Data.List.Length == 0)
                return null;

            var s = result.Data.List[0];
            if (s.LotSizeFilter == null)
                return null;

            var rules = (s.LotSizeFilter.QuantityStep, s.LotSizeFilter.MinOrderQuantity, s.PriceScale);
            _symbolRulesCache[symbol] = rules;
            return rules;
        }

        private async Task<int> GetPriceScaleAsync(string symbol, CancellationToken ct) => (await GetSymbolRulesAsync(symbol, ct))?.PriceScale ?? 4;

        private async Task<decimal?> GetLastPriceAsync(string symbol, CancellationToken ct)
        {
            var result = await _masterClient.V5Api.ExchangeData.GetLinearInverseTickersAsync(Category.Linear, symbol: symbol, ct: ct);
            if (!result.Success || result.Data.List.Length == 0)
                return null;
            return result.Data.List[0].LastPrice;
        }

        private async Task LoadTopCoinPoolAsync(CancellationToken ct)
        {
            var result = await _masterClient.V5Api.ExchangeData.GetLinearInverseTickersAsync(Category.Linear, ct: ct);
            if (!result.Success)
                throw new InvalidOperationException("Failed to fetch tickers for the top-coin pool: " + result.Error?.Message);

            _topCoinPool = result.Data.List
                .Where(x => x.Symbol.EndsWith("USDT", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.Turnover24h)
                .Take(_options.TopCoinCount)
                .Select(x => x.Symbol[..^"USDT".Length])
                .ToList();
        }

        private static decimal RoundToStep(decimal value, decimal step, decimal min)
        {
            if (step <= 0)
                return Math.Max(value, min);
            var rounded = Math.Floor(value / step) * step;
            return Math.Max(rounded, min);
        }

        private static bool WithinTolerance(decimal actual, decimal expected, decimal pct)
        {
            if (expected == 0)
                return actual == 0;
            return Math.Abs(actual - expected) / Math.Abs(expected) <= pct;
        }
    }
}
