namespace CryptoManager.Net.Signals.SignalSimulator
{
    /// <summary>Per-slot lifecycle state - each slot owns one symbol at a time and cycles Empty -> Open ->
    /// (optionally PartiallyClosed) -> Closed (back to Empty), same "one coin per concurrency slot" shape as
    /// CopytradingMasterSimulator's own _positions/ConcurrentCoins design.</summary>
    public enum SlotPhase { Empty, Open, PartiallyClosed }

    public class SimulatorSlot
    {
        public required string Id { get; init; }
        public SlotPhase Phase { get; set; } = SlotPhase.Empty;
        public string? Symbol { get; set; }
        public string? Side { get; set; }
    }

    /// <summary>
    /// Drives configurable Open -> ModifyTpSl -> PartialClose -> Close signal chains against a Manual
    /// SignalSource's ingest endpoint, plus periodic "chaos" signals (broken RefSourceRef, duplicate Opens,
    /// stale Closes on an already-closed position) - ST-6/ST-7 acceptance criteria. Verifies each normal
    /// lifecycle step against the app's own GET /signal/groups/{id}/positions, polling until the expected
    /// state appears or the verify-timeout elapses (same "expected vs actual" convention as
    /// CopytradingMasterSimulator.VerifyAndLogAsync, just against this app's own API instead of a raw
    /// exchange client - this tool tests the Signal-Trading pipeline itself, not exchange execution).
    ///
    /// Symbol pool is a small fixed list of common USDT-perpetual symbols, not a live top-volume fetch (an
    /// explicit scope simplification vs. CopytradingMasterSimulator - this tool has no exchange client of its
    /// own to query, and real venue liquidity isn't what it's testing).
    /// </summary>
    public class SignalSimulatorRunner
    {
        private static readonly string[] SymbolPool =
        [
            "BTCUSDT", "ETHUSDT", "SOLUSDT", "XRPUSDT", "DOGEUSDT", "ADAUSDT", "AVAXUSDT", "LINKUSDT", "LTCUSDT", "BNBUSDT"
        ];

        private readonly SimulatorOptions _options;
        private readonly SignalApiClient _api;
        private readonly int _groupId;
        private readonly int _signalSourceId;
        private readonly int _childApiKeyId;
        private readonly CsvActionLogger _csv;
        private readonly Random _random = new();
        private readonly List<SimulatorSlot> _slots;
        private int _tickCounter;

        public SignalSimulatorRunner(SimulatorOptions options, SignalApiClient api, int groupId, int signalSourceId, int childApiKeyId, CsvActionLogger csv)
        {
            _options = options;
            _api = api;
            _groupId = groupId;
            _signalSourceId = signalSourceId;
            _childApiKeyId = childApiKeyId;
            _csv = csv;
            _slots = Enumerable.Range(1, options.ConcurrentCoins).Select(i => new SimulatorSlot { Id = $"SLOT-{i}" }).ToList();
        }

        public async Task RunAsync(CancellationToken ct)
        {
            Console.WriteLine($"Running against {_slots.Count} concurrent slot(s) - Ctrl+C to stop.\n");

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

            var openCount = _slots.Count(x => x.Phase != SlotPhase.Empty);
            Console.WriteLine($"\nStopped. {openCount} slot(s) left with an open position (not auto-closed) - see the CSV for the full action log.");
        }

        private async Task TickAsync(CancellationToken ct)
        {
            _tickCounter++;

            if (_random.Next(100) < _options.ChaosRatePct)
            {
                await SendChaosSignalAsync(ct);
                return;
            }

            var candidates = _slots.Where(x => x.Phase != SlotPhase.Empty).ToList();
            var emptySlots = _slots.Where(x => x.Phase == SlotPhase.Empty).ToList();

            // Bias toward opening when slots are free, same "open when nothing/50% chance" posture as
            // CopytradingMasterSimulator.TickAsync.
            if (candidates.Count == 0 || (emptySlots.Count > 0 && _random.Next(2) == 0))
            {
                if (emptySlots.Count == 0)
                {
                    Console.WriteLine("  All slots occupied, nothing to open this tick.");
                    return;
                }
                await OpenAsync(emptySlots[_random.Next(emptySlots.Count)], ct);
                return;
            }

            var slot = candidates[_random.Next(candidates.Count)];
            var roll = _random.Next(3);
            if (roll == 0)
                await ModifyTpSlAsync(slot, ct);
            else if (roll == 1 && slot.Phase == SlotPhase.Open)
                await PartialCloseAsync(slot, ct);
            else
                await CloseAsync(slot, ct);
        }

        private async Task OpenAsync(SimulatorSlot slot, CancellationToken ct)
        {
            var symbol = SymbolPool[_random.Next(SymbolPool.Length)];
            var side = _random.Next(2) == 0 ? "Long" : "Short";
            var entryPrice = 100m + (decimal)_random.NextDouble() * 900m; // arbitrary reference price - the Child's real fill price is what actually matters

            var request = new PostManualSignalRequest
            {
                Action = "Open",
                Symbol = symbol,
                Side = side,
                EntryPrice = entryPrice,
                QtySpecMode = "Unspecified"
            };
            var (success, error) = await _api.PostManualSignalAsync(_signalSourceId, request, ct);
            if (success)
            {
                slot.Phase = SlotPhase.Open;
                slot.Symbol = symbol;
                slot.Side = side;
            }

            await VerifyAndLogAsync(slot, "Open", symbol, success, error,
                positions => positions.Any(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.Qty > 0),
                "Child position open", ct);
        }

        private async Task ModifyTpSlAsync(SimulatorSlot slot, CancellationToken ct)
        {
            if (slot.Symbol == null)
                return;

            var offsetPct = 0.02m + (decimal)_random.NextDouble() * 0.03m;
            var request = new PostManualSignalRequest
            {
                Action = "ModifyTpSl",
                Symbol = slot.Symbol,
                Side = slot.Side,
                TpPrice = Math.Round(100m * (1 + offsetPct), 2),
                SlPrice = Math.Round(100m * (1 - offsetPct), 2)
            };
            var (success, error) = await _api.PostManualSignalAsync(_signalSourceId, request, ct);

            await VerifyAndLogAsync(slot, "ModifyTpSl", slot.Symbol, success, error,
                positions => positions.Any(x => x.Symbol.Equals(slot.Symbol, StringComparison.OrdinalIgnoreCase) && (x.TpPrice != null || x.SlPrice != null)),
                "Child TP/SL set", ct);
        }

        private async Task PartialCloseAsync(SimulatorSlot slot, CancellationToken ct)
        {
            if (slot.Symbol == null)
                return;

            var request = new PostManualSignalRequest
            {
                Action = "PartialClose",
                Symbol = slot.Symbol,
                Side = slot.Side,
                QtySpecMode = "Percent",
                QtySpecValue = 30m + (decimal)_random.NextDouble() * 30m // 30-60%
            };
            var (success, error) = await _api.PostManualSignalAsync(_signalSourceId, request, ct);
            if (success)
                slot.Phase = SlotPhase.PartiallyClosed;

            await VerifyAndLogAsync(slot, "PartialClose", slot.Symbol, success, error,
                positions => positions.Any(x => x.Symbol.Equals(slot.Symbol, StringComparison.OrdinalIgnoreCase)),
                "Child position reduced (still open)", ct);
        }

        private async Task CloseAsync(SimulatorSlot slot, CancellationToken ct)
        {
            if (slot.Symbol == null)
                return;

            var symbol = slot.Symbol;
            var request = new PostManualSignalRequest { Action = "Close", Symbol = symbol, Side = slot.Side };
            var (success, error) = await _api.PostManualSignalAsync(_signalSourceId, request, ct);
            if (success)
            {
                slot.Phase = SlotPhase.Empty;
                slot.Symbol = null;
                slot.Side = null;
            }

            await VerifyAndLogAsync(slot, "Close", symbol, success, error,
                positions => positions.All(x => !x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)),
                "Child position flat", ct, slotIdOverride: slot.Id);
        }

        /// <summary>Sends one of three malformed/edge-case signals instead of a normal lifecycle step -
        /// never touches slot state, since none of these are expected to succeed in the "normal" sense.
        /// Logged with its own Action label so these rows are easy to filter separately in the CSV.</summary>
        private async Task SendChaosSignalAsync(CancellationToken ct)
        {
            var kind = _random.Next(3);
            PostManualSignalRequest request;
            string action;

            switch (kind)
            {
                case 0: // Broken reference - Close pointing at a RefSourceRef that never existed
                    action = "Chaos-BrokenRef";
                    request = new PostManualSignalRequest { Action = "Close", RefSourceRef = $"manual:{Guid.NewGuid()}", Symbol = SymbolPool[_random.Next(SymbolPool.Length)] };
                    break;
                case 1: // Duplicate Open - a second Open for a symbol that (from this tool's perspective) may already be open in another slot
                    action = "Chaos-DuplicateOpen";
                    var dupSymbol = SymbolPool[_random.Next(SymbolPool.Length)];
                    request = new PostManualSignalRequest { Action = "Open", Symbol = dupSymbol, Side = _random.Next(2) == 0 ? "Long" : "Short", EntryPrice = 100m };
                    break;
                default: // Stale - Close for a symbol this tool has never opened at all (guaranteed no matching open position)
                    action = "Chaos-StaleClose";
                    request = new PostManualSignalRequest { Action = "Close", Symbol = "SHIBUSDT" };
                    break;
            }

            var (success, error) = await _api.PostManualSignalAsync(_signalSourceId, request, ct);
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} {action} - post {(success ? "accepted" : "FAILED: " + error)} (expected to be rejected/no-matched server-side, not a post-level failure)");

            _csv.Write(new CsvActionRow
            {
                SlotId = "CHAOS",
                Action = action,
                Symbol = request.Symbol ?? "",
                PostSuccess = success,
                PostDetail = error ?? "",
                ExpectedChildState = "n/a - no real position expected",
                ActualChildState = "n/a",
                Result = success ? "OK" : "FAIL"
            });
        }

        private async Task VerifyAndLogAsync(SimulatorSlot slot, string action, string? symbol, bool postSuccess, string? postError,
            Func<IReadOnlyList<ApiSignalPositionSlim>, bool> isExpected, string expectedDescription, CancellationToken ct, string? slotIdOverride = null)
        {
            var slotId = slotIdOverride ?? slot.Id;
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} {action} {symbol} [{slotId}] - post {(postSuccess ? "ok" : "FAILED: " + postError)}");

            var ok = false;
            IReadOnlyList<ApiSignalPositionSlim> positions = [];
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(_options.VerifyTimeoutSeconds);
            do
            {
                positions = await _api.GetPositionsAsync(_groupId, _childApiKeyId, ct);
                ok = postSuccess && isExpected(positions);
                if (ok)
                    break;
                await Task.Delay(1000, ct);
            } while (DateTime.UtcNow < deadline);

            var actual = positions.Any(x => symbol != null && x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase))
                ? string.Join("; ", positions.Where(x => symbol != null && x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)).Select(x => $"qty={x.Qty} tp={x.TpPrice} sl={x.SlPrice}"))
                : "no matching position";

            var row = new CsvActionRow
            {
                SlotId = slotId,
                Action = action,
                Symbol = symbol ?? "",
                PostSuccess = postSuccess,
                PostDetail = postError ?? "",
                ExpectedChildState = postSuccess ? expectedDescription : "n/a (post failed)",
                ActualChildState = actual,
                Result = postSuccess && ok ? "OK" : "FAIL"
            };
            _csv.Write(row);
            Console.WriteLine($"  [{row.Result}] expected={row.ExpectedChildState} actual={row.ActualChildState}");
        }
    }
}
