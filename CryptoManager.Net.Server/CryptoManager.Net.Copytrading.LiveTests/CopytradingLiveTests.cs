using Bybit.Net;
using Bybit.Net.Clients;
using Bybit.Net.Enums;
using CryptoClients.Net;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Database.Models;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace CryptoManager.Net.Copytrading.LiveTests;

/// <summary>
/// End-to-end test against two real Bybit testnet accounts (Master="Test01", Child="Test02"), exercising
/// what's actually built today:
///  1. Master opens a ~100 USDT SOLUSDT long -> MasterTrackerService detects it -> CopyEngineService copies
///     it to the Child.
///  2. Master sets TP 10% / SL 5% -> MasterTrackerService detects and journals it (MasterTpSet/MasterSlSet).
///     NOT asserted: propagation of TP/SL to the Child - that's US-6, not built yet.
///  3. Master closes the position -> the copy on the Child is closed too.
///
/// Requires BYBIT_API_KEY_MASTER/BYBIT_API_SECRET_MASTER/BYBIT_API_KEY_CHILD/BYBIT_API_SECRET_CHILD env
/// vars for two real Bybit testnet accounts. Places and closes a real (testnet) futures position - explicit
/// opt-in only. A try/finally best-effort-closes any leftover SOLUSDT position on both accounts even if an
/// assertion fails mid-test, but a prior failed run could still leave a position open - check manually if
/// this test fails.
/// </summary>
[TestFixture]
[Explicit("Runs against real Bybit testnet accounts, places and closes a real futures position, requires API credentials")]
public class CopytradingLiveTests
{
    private static readonly SharedSymbol Symbol = new(TradingMode.PerpetualLinear, CopytradingLiveTestConfig.BaseAsset, CopytradingLiveTestConfig.QuoteAsset);

    private static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(60);
    // Root cause found and fixed in SdkMasterEventSource.BuildFuturesTrackerConfig: the default
    // FuturesUserDataTrackerConfig disables backup REST polling entirely while the websocket stays
    // connected (PollIntervalConnected=Zero) - now explicitly polls every 30s regardless of connection
    // state. Poll cadence confirmed fixed (visible in logs every ~30s), but Bybit's testnet position-list
    // endpoint itself still doesn't reflect a TP/SL amendment for 1-3 poll cycles even once polling is
    // healthy (observed: picked up on the 3rd poll, not the 1st, ~86s after the REST call succeeded) -
    // exchange-side propagation lag, not something fixable client-side. Generous margin here on purpose.
    private static readonly TimeSpan JournalTimeout = TimeSpan.FromSeconds(150);
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    /// <summary>Read-only diagnostic - reports current SOLUSDT position state on both accounts without placing any orders. Useful to check for leftovers after an aborted run.</summary>
    [Test]
    public async Task ReportOpenPositions()
    {
        if (!CopytradingLiveTestConfig.HasCredentials)
            Assert.Inconclusive($"Set {CopytradingLiveTestConfig.MasterApiKeyEnv}/{CopytradingLiveTestConfig.MasterApiSecretEnv}/{CopytradingLiveTestConfig.ChildApiKeyEnv}/{CopytradingLiveTestConfig.ChildApiSecretEnv} to run this test.");

        var masterClient = CreateRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!);
        var childClient = CreateRestClient(CopytradingLiveTestConfig.ChildApiKey!, CopytradingLiveTestConfig.ChildApiSecret!);

        var master = await GetOpenPositionAsync(masterClient);
        var child = await GetOpenPositionAsync(childClient);

        TestContext.Progress.WriteLine($"Master: {(master == null ? "flat" : $"{master.PositionSide} {master.PositionSize} @ {master.AverageOpenPrice}")}");
        TestContext.Progress.WriteLine($"Child:  {(child == null ? "flat" : $"{child.PositionSide} {child.PositionSize} @ {child.AverageOpenPrice}")}");
    }

    /// <summary>Manual escape hatch - force-closes any open SOLUSDT position on both accounts. Use after an aborted run left something open that the automatic cleanup missed.</summary>
    [Test]
    public async Task ForceCloseAnyOpenPositions()
    {
        if (!CopytradingLiveTestConfig.HasCredentials)
            Assert.Inconclusive($"Set {CopytradingLiveTestConfig.MasterApiKeyEnv}/{CopytradingLiveTestConfig.MasterApiSecretEnv}/{CopytradingLiveTestConfig.ChildApiKeyEnv}/{CopytradingLiveTestConfig.ChildApiSecretEnv} to run this test.");

        var masterClient = CreateRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!);
        var childClient = CreateRestClient(CopytradingLiveTestConfig.ChildApiKey!, CopytradingLiveTestConfig.ChildApiSecret!);

        await TryCloseLeftoverPositionAsync(masterClient, "Master");
        await TryCloseLeftoverPositionAsync(childClient, "Child");
    }

    [Test]
    public async Task FullLifecycle_EntryCopiedTpSlTrackedExitCopied()
    {
        if (!CopytradingLiveTestConfig.HasCredentials)
            Assert.Inconclusive($"Set {CopytradingLiveTestConfig.MasterApiKeyEnv}/{CopytradingLiveTestConfig.MasterApiSecretEnv}/{CopytradingLiveTestConfig.ChildApiKeyEnv}/{CopytradingLiveTestConfig.ChildApiSecretEnv} to run this test.");

        // ExchangeRestClient (CryptoClients.Net's multi-exchange facade) does not implement IDisposable -
        // no using/cleanup needed, matches CryptoManager.Net.Bybit.LiveTests' BybitLiveTestConfig pattern.
        var masterClient = CreateRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!);
        var childClient = CreateRestClient(CopytradingLiveTestConfig.ChildApiKey!, CopytradingLiveTestConfig.ChildApiSecret!);

        var masterPreExisting = await GetOpenPositionAsync(masterClient);
        var childPreExisting = await GetOpenPositionAsync(childClient);
        if (masterPreExisting != null || childPreExisting != null)
            Assert.Inconclusive($"{CopytradingLiveTestConfig.Symbol} already has an open position on Master and/or Child before the test started - close it manually first (Master open: {masterPreExisting != null}, Child open: {childPreExisting != null}).");

        await using var fixture = await CopytradingLiveFixture.CreateAsync();
        await fixture.StartAsync();

        var positionOpened = false;
        try
        {
            // --- Step 1: open ~100 USDT SOLUSDT long on Master, verify it's copied to Child ---
            // Bybit's V5 futures API rejects quote-quantity market orders ("Quantity for Buy.Market
            // required in base asset") - unlike Spot, there's no quoteCoin market-unit support for
            // futures, so the ~100 USDT notional has to be converted to a base quantity ourselves.
            var entryQuantity = await GetEntryQuantityAsync(masterClient, 100m);
            var entryResult = await masterClient.PlaceFuturesOrderAsync(CopytradingLiveTestConfig.Exchange,
                new PlaceFuturesOrderRequest(Symbol, SharedOrderSide.Buy, SharedOrderType.Market, entryQuantity));
            Assert.That(entryResult.Success, Is.True, $"Failed to place Master entry order: {entryResult.Error?.Message}");
            positionOpened = true;

            var trade = await PollForCopyTradeAsync(fixture, t => t.Status is CopyTradeStatus.Copied or CopyTradeStatus.Rejected or CopyTradeStatus.Error,
                CopyTimeout, "Timed out waiting for the entry to be copied to the Child (CopyTrade never reached a terminal state).");
            Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Copied), $"Entry was not copied: Status={trade.Status}, RejectReasonCode={trade.RejectReasonCode}");
            Assert.That(trade.MasterEntryPrice, Is.GreaterThan(0m), "MasterEntryPrice should have been recorded from the classified fill");

            var childPosition = await PollUntilAsync(() => GetOpenPositionAsync(childClient), p => p != null,
                CopyTimeout, PollInterval, "Timed out waiting for the copied position to appear on the Child account.");
            Assert.That(childPosition!.PositionSize, Is.GreaterThan(0m), "Child position should be a long (positive size)");

            // --- Step 2: set TP 10% / SL 5% on Master, verify tracked (not propagated - that's US-6) ---
            var afterEntry = DateTime.UtcNow;
            var tpPrice = Math.Round(trade.MasterEntryPrice * 1.10m, 2);
            var slPrice = Math.Round(trade.MasterEntryPrice * 0.95m, 2);

            using var masterBybitClient = CreateBybitRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!);
            var tpSlResult = await masterBybitClient.V5Api.Trading.SetTradingStopAsync(Category.Linear, CopytradingLiveTestConfig.Symbol, PositionIdx.OneWayMode, takeProfit: tpPrice, stopLoss: slPrice);
            Assert.That(tpSlResult.Success, Is.True, $"Failed to set TP/SL on Master: {tpSlResult.Error?.Message}");
            TestContext.Progress.WriteLine($"[Diag] SetTradingStopAsync succeeded: TP={tpPrice}, SL={slPrice}");

            // Diagnostic: directly poll Bybit's own REST position endpoint (bypassing MasterTrackerService's
            // tracker entirely) to see how long Bybit itself takes to reflect the TP/SL change, independent
            // of anything this codebase's tracker does - isolates "exchange-side lag" from "our poll/tracker
            // has a bug".
            var directCheckDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            while (DateTime.UtcNow < directCheckDeadline)
            {
                var direct = await GetOpenPositionAsync(masterClient);
                if (direct?.TakeProfitPrice == tpPrice && direct?.StopLossPrice == slPrice)
                {
                    TestContext.Progress.WriteLine($"[Diag] Direct REST GetPositionsAsync reflects the new TP/SL after {(DateTime.UtcNow - afterEntry).TotalSeconds:F1}s.");
                    break;
                }

                TestContext.Progress.WriteLine($"[Diag] Direct REST check at {(DateTime.UtcNow - afterEntry).TotalSeconds:F1}s: TP={direct?.TakeProfitPrice}, SL={direct?.StopLossPrice} (want TP={tpPrice}, SL={slPrice})");
                await Task.Delay(PollInterval);
            }

            await PollForJournalEntryAsync(fixture, CopyJournalEventType.MasterTpSet, afterEntry, JournalTimeout,
                "Timed out waiting for a MasterTpSet journal entry after setting TP on the Master.");
            await PollForJournalEntryAsync(fixture, CopyJournalEventType.MasterSlSet, afterEntry, JournalTimeout,
                "Timed out waiting for a MasterSlSet journal entry after setting SL on the Master.");

            // --- Step 3: close the position on Master, verify the copy is closed on Child too ---
            var closeResult = await masterClient.PlaceFuturesOrderAsync(CopytradingLiveTestConfig.Exchange,
                new PlaceFuturesOrderRequest(Symbol, SharedOrderSide.Sell, SharedOrderType.Market, SharedQuantity.Base(trade.MasterQty), reduceOnly: true));
            Assert.That(closeResult.Success, Is.True, $"Failed to place Master close order: {closeResult.Error?.Message}");

            var closedTrade = await PollForCopyTradeAsync(fixture, t => t.Status is CopyTradeStatus.Closed,
                CloseTimeout, "Timed out waiting for the exit to be copied (CopyTrade never reached Closed).");
            Assert.That(closedTrade.Status, Is.EqualTo(CopyTradeStatus.Closed));

            await PollUntilAsync(() => GetOpenPositionAsync(childClient), p => p == null,
                CloseTimeout, PollInterval, "Timed out waiting for the Child position to actually close on the exchange.");
            positionOpened = false;
        }
        finally
        {
            if (positionOpened)
            {
                await TryCloseLeftoverPositionAsync(masterClient, "Master");
                await TryCloseLeftoverPositionAsync(childClient, "Child");
            }
        }
    }

    private static async Task<CopyTrade> PollForCopyTradeAsync(CopytradingLiveFixture fixture, Func<CopyTrade, bool> isDone, TimeSpan timeout, string timeoutMessage)
    {
        var deadline = DateTime.UtcNow + timeout;
        CopyTrade? last = null;
        while (DateTime.UtcNow < deadline)
        {
            await using var db = await fixture.DbContextFactory.CreateDbContextAsync();
            last = await db.CopyTrades.AsNoTracking().Where(x => x.CopyLinkId == fixture.LinkId).OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            if (last != null && isDone(last))
                return last;

            await Task.Delay(PollInterval);
        }

        Assert.Fail(last == null ? timeoutMessage + " No CopyTrade row was ever created." : $"{timeoutMessage} Last seen status: {last.Status}, RejectReasonCode: {last.RejectReasonCode}");
        throw new InvalidOperationException("unreachable");
    }

    private static async Task PollForJournalEntryAsync(CopytradingLiveFixture fixture, CopyJournalEventType eventType, DateTime after, TimeSpan timeout, string timeoutMessage)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await using var db = await fixture.DbContextFactory.CreateDbContextAsync();
            var found = await db.CopyJournalEntries.AsNoTracking().AnyAsync(x => x.CopyGroupId == fixture.GroupId && x.EventType == eventType && x.Timestamp >= after);
            if (found)
                return;

            await Task.Delay(PollInterval);
        }

        Assert.Fail(timeoutMessage);
    }

    private static async Task<T> PollUntilAsync<T>(Func<Task<T?>> probe, Func<T?, bool> isDone, TimeSpan timeout, TimeSpan interval, string timeoutMessage)
    {
        var deadline = DateTime.UtcNow + timeout;
        T? last = default;
        while (DateTime.UtcNow < deadline)
        {
            last = await probe();
            if (isDone(last))
                return last!;

            await Task.Delay(interval);
        }

        Assert.Fail(timeoutMessage);
        throw new InvalidOperationException("unreachable");
    }

    private static async Task<SharedQuantity> GetEntryQuantityAsync(ExchangeRestClient client, decimal quoteAmount)
    {
        var tickerResult = await client.GetFuturesTickerAsync(CopytradingLiveTestConfig.Exchange, new GetTickerRequest(Symbol));
        Assert.That(tickerResult.Success, Is.True, $"Failed to fetch {CopytradingLiveTestConfig.Symbol} ticker: {tickerResult.Error?.Message}");
        var price = tickerResult.Data.LastPrice ?? tickerResult.Data.MarkPrice;
        Assert.That(price, Is.Not.Null.And.GreaterThan(0m), "Ticker returned no usable price");

        var symbolsResult = await client.GetFuturesSymbolsAsync(CopytradingLiveTestConfig.Exchange, new GetSymbolsRequest(TradingMode.PerpetualLinear, BuildFuturesExchangeParameters()));
        Assert.That(symbolsResult.Success, Is.True, $"Failed to fetch futures symbol rules: {symbolsResult.Error?.Message}");
        var rules = symbolsResult.Data.FirstOrDefault(x => x.BaseAsset.Equals(CopytradingLiveTestConfig.BaseAsset, StringComparison.OrdinalIgnoreCase) && x.QuoteAsset.Equals(CopytradingLiveTestConfig.QuoteAsset, StringComparison.OrdinalIgnoreCase));
        Assert.That(rules, Is.Not.Null, $"{CopytradingLiveTestConfig.Symbol} not found in futures symbol rules");

        return SharedQuantity.BaseFromQuote(quoteAmount, price!.Value, rules!.QuantityDecimals ?? 8, rules.QuantityStep ?? 0.00000001m);
    }

    // Bybit's V5 API requires either a Symbol or a SettleAsset exchange parameter when listing futures
    // symbols without a symbol filter - same requirement documented on SdkMasterEventSource/SdkChildTradingClient.
    private static ExchangeParameters BuildFuturesExchangeParameters()
        => new ExchangeParameters(new ExchangeParameter(CopytradingLiveTestConfig.Exchange, "SettleAsset", "USDT"));

    private static async Task<SharedPosition?> GetOpenPositionAsync(ExchangeRestClient client)
    {
        var result = await client.GetPositionsAsync(CopytradingLiveTestConfig.Exchange, new GetPositionsRequest(Symbol));
        if (!result.Success)
            return null;

        return result.Data.FirstOrDefault(x => x.PositionSize != 0);
    }

    private static async Task TryCloseLeftoverPositionAsync(ExchangeRestClient client, string label)
    {
        try
        {
            // GetOpenPositionAsync collapses "API call failed" and "no open position" into the same null
            // result, which is fine for the test's own polling loops (they retry anyway) but not safe here
            // - this is the last line of defense before we stop looking. A transient failure on this one
            // call must never be silently read as "nothing to close" and skipped without a trace. Retry a
            // few times, and if position state genuinely can't be determined, say so loudly instead of
            // going quiet.
            ExchangeWebResult<SharedPosition[]>? lastResult = null;
            SharedPosition? position = null;
            var attempts = 0;
            while (attempts < 3)
            {
                attempts++;
                lastResult = await client.GetPositionsAsync(CopytradingLiveTestConfig.Exchange, new GetPositionsRequest(Symbol));
                if (lastResult.Success)
                {
                    position = lastResult.Data.FirstOrDefault(x => x.PositionSize != 0);
                    break;
                }

                await Task.Delay(TimeSpan.FromSeconds(2));
            }

            if (lastResult == null || !lastResult.Success)
            {
                TestContext.Progress.WriteLine($"[Cleanup] COULD NOT DETERMINE {label} position state after {attempts} attempts ({lastResult?.Error?.Message}) - check manually, a position may still be open.");
                return;
            }

            if (position == null)
                return;

            // PositionSize is an unsigned magnitude (confirmed against real Bybit data: a genuinely short
            // position still reported a positive PositionSize) - direction must come from PositionSide, not
            // the sign of PositionSize. Got this wrong initially and had Bybit reject the close with
            // "reduce-only order has same side with current position".
            var side = position.PositionSide == SharedPositionSide.Long ? SharedOrderSide.Sell : SharedOrderSide.Buy;
            var qty = Math.Abs(position.PositionSize);
            var result = await client.PlaceFuturesOrderAsync(CopytradingLiveTestConfig.Exchange,
                new PlaceFuturesOrderRequest(Symbol, side, SharedOrderType.Market, SharedQuantity.Base(qty), reduceOnly: true));

            TestContext.Progress.WriteLine(result.Success
                ? $"[Cleanup] Closed leftover {label} position ({qty} {CopytradingLiveTestConfig.BaseAsset})."
                : $"[Cleanup] FAILED to close leftover {label} position ({qty} {CopytradingLiveTestConfig.BaseAsset}): {result.Error?.Message}. Close it manually.");
        }
        catch (Exception ex)
        {
            TestContext.Progress.WriteLine($"[Cleanup] Exception while trying to close leftover {label} position: {ex.Message}. Close it manually.");
        }
    }

    private static ExchangeRestClient CreateRestClient(string apiKey, string apiSecret)
    {
        var client = new ExchangeRestClient(o => o.ApiEnvironments = new Dictionary<string, string?> { { CopytradingLiveTestConfig.Exchange, CopytradingLiveTestConfig.ExchangeEnvironment } });
        client.SetApiCredentials(CopytradingLiveTestConfig.Exchange, apiKey, apiSecret);
        return client;
    }

    private static BybitRestClient CreateBybitRestClient(string apiKey, string apiSecret)
        => new(o =>
        {
            o.Environment = BybitEnvironment.Testnet;
            o.ApiCredentials = new BybitCredentials(apiKey, apiSecret);
        });
}
