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

    /// <summary>Manual escape hatch - force-closes any open SOLUSDT position and cancels any open SOLUSDT orders on both accounts. Use after an aborted run left something open that the automatic cleanup missed.</summary>
    [Test]
    public async Task ForceCloseAnyOpenPositions()
    {
        if (!CopytradingLiveTestConfig.HasCredentials)
            Assert.Inconclusive($"Set {CopytradingLiveTestConfig.MasterApiKeyEnv}/{CopytradingLiveTestConfig.MasterApiSecretEnv}/{CopytradingLiveTestConfig.ChildApiKeyEnv}/{CopytradingLiveTestConfig.ChildApiSecretEnv} to run this test.");

        var masterClient = CreateRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!);
        var childClient = CreateRestClient(CopytradingLiveTestConfig.ChildApiKey!, CopytradingLiveTestConfig.ChildApiSecret!);

        await TryCloseLeftoverPositionAsync(masterClient, "Master");
        await TryCloseLeftoverPositionAsync(childClient, "Child");
        await TryCancelLeftoverOrdersAsync(masterClient, "Master");
        await TryCancelLeftoverOrdersAsync(childClient, "Child");
    }

    /// <summary>
    /// Diagnostic - reproduces exactly what CopyController.ClosePositionAsync does for the Master side
    /// (reduce-only Market Sell for the account's real current position size, using a
    /// CopyOrderIds.BuildManual-style ClientOrderId), for an arbitrary symbol/account, printing the full
    /// error on failure. Used to get the exact Bybit error text for a manual Close-button failure that only
    /// showed a transient toast in the UI, without going through the web app/auth at all.
    /// </summary>
    [Test]
    [TestCase("BTC", "USDT", true)]
    [TestCase("ETH", "USDT", true)]
    public async Task ReproduceManualCloseForSymbol(string baseAsset, string quoteAsset, bool onMaster)
    {
        if (!CopytradingLiveTestConfig.HasCredentials)
            Assert.Inconclusive($"Set {CopytradingLiveTestConfig.MasterApiKeyEnv}/{CopytradingLiveTestConfig.MasterApiSecretEnv}/{CopytradingLiveTestConfig.ChildApiKeyEnv}/{CopytradingLiveTestConfig.ChildApiSecretEnv} to run this test.");

        var client = onMaster
            ? CreateRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!)
            : CreateRestClient(CopytradingLiveTestConfig.ChildApiKey!, CopytradingLiveTestConfig.ChildApiSecret!);

        var symbol = new SharedSymbol(TradingMode.PerpetualLinear, baseAsset, quoteAsset);
        var position = await GetOpenPositionAsync(client, symbol);
        if (position == null)
        {
            TestContext.Progress.WriteLine($"{(onMaster ? "Master" : "Child")} {baseAsset}{quoteAsset}: already flat, nothing to close.");
            return;
        }

        var clientOrderId = $"CPY-manualtest-{DateTime.UtcNow.Ticks:x}";
        TestContext.Progress.WriteLine($"Attempting reduce-only close: {position.PositionSide} {position.PositionSize} {baseAsset}{quoteAsset}, ClientOrderId={clientOrderId}");

        var result = await client.PlaceFuturesOrderAsync(CopytradingLiveTestConfig.Exchange,
            new PlaceFuturesOrderRequest(symbol, SharedOrderSide.Sell, SharedOrderType.Market, SharedQuantity.Base(position.PositionSize), reduceOnly: true, clientOrderId: clientOrderId));

        TestContext.Progress.WriteLine(result.Success
            ? $"SUCCESS: order id {result.Data}"
            : $"FAILED: ErrorType={result.Error?.GetType().Name} Message=\"{result.Error?.Message}\" Raw={result.Error}");
    }

    /// <summary>Diagnostic - places a single minimal Master entry (SOLUSDT) and nothing else, so the *real running server* (not this test's own isolated fixture) can be observed picking it up via its own logs/DB.</summary>
    [Test]
    public async Task PlaceMinimalMasterEntry()
    {
        if (!CopytradingLiveTestConfig.HasCredentials)
            Assert.Inconclusive($"Set {CopytradingLiveTestConfig.MasterApiKeyEnv}/{CopytradingLiveTestConfig.MasterApiSecretEnv} to run this test.");

        var masterClient = CreateRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!);
        var entryQuantity = await GetEntryQuantityAsync(masterClient, 100m);
        var result = await masterClient.PlaceFuturesOrderAsync(CopytradingLiveTestConfig.Exchange,
            new PlaceFuturesOrderRequest(Symbol, SharedOrderSide.Buy, SharedOrderType.Market, entryQuantity));

        TestContext.Progress.WriteLine(result.Success ? $"Placed: {result.Data}" : $"FAILED: {result.Error?.Message}");
        Assert.That(result.Success, Is.True, $"Failed to place Master entry: {result.Error?.Message}");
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

    /// <summary>
    /// Prompt 2.5, scenario 1: unlike FullLifecycle's Step 3 (a manually-placed reduce-only Market order),
    /// this closes the Master's position via a REAL Bybit-triggered Take Profit (Full-mode trading-stop, the
    /// same mechanism CopyTradeExecutor.HandleTpSlEventAsync mirrors in Prompt 2.3) - the actual production
    /// case MasterOrderClassifier.ClassifyFuturesOrder's ReduceOnly-fallback and
    /// PositionReconciliationService's Exit-divergence pass exist for.
    ///
    /// The TP is set ~0.15% from entry so ordinary short-term testnet price movement should cross it within
    /// a few minutes - this is inherently less deterministic than the rest of this suite (it depends on the
    /// market actually moving, not just our own code reacting), hence the generous 15-minute timeout. Re-run
    /// if it times out during a quiet testnet market rather than assuming a regression.
    /// </summary>
    [Test]
    public async Task TpTrigger_ClosesMasterPosition_ChildPositionClosedToo()
    {
        if (!CopytradingLiveTestConfig.HasCredentials)
            Assert.Inconclusive($"Set {CopytradingLiveTestConfig.MasterApiKeyEnv}/{CopytradingLiveTestConfig.MasterApiSecretEnv}/{CopytradingLiveTestConfig.ChildApiKeyEnv}/{CopytradingLiveTestConfig.ChildApiSecretEnv} to run this test.");

        var masterClient = CreateRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!);
        var childClient = CreateRestClient(CopytradingLiveTestConfig.ChildApiKey!, CopytradingLiveTestConfig.ChildApiSecret!);

        var masterPreExisting = await GetOpenPositionAsync(masterClient);
        var childPreExisting = await GetOpenPositionAsync(childClient);
        if (masterPreExisting != null || childPreExisting != null)
            Assert.Inconclusive($"{CopytradingLiveTestConfig.Symbol} already has an open position on Master and/or Child before the test started - close it manually first.");

        await using var fixture = await CopytradingLiveFixture.CreateAsync();
        await fixture.StartAsync();

        var positionOpened = false;
        try
        {
            var trade = await OpenMasterPositionAndWaitForCopyAsync(fixture, masterClient, childClient);
            positionOpened = true;

            var tpPrice = Math.Round(trade.MasterEntryPrice * 1.0015m, 2); // Long entry - TP just above entry
            using var masterBybitClient = CreateBybitRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!);
            var tpResult = await masterBybitClient.V5Api.Trading.SetTradingStopAsync(Category.Linear, CopytradingLiveTestConfig.Symbol, PositionIdx.OneWayMode, takeProfit: tpPrice);
            Assert.That(tpResult.Success, Is.True, $"Failed to set TP on Master: {tpResult.Error?.Message}");
            TestContext.Progress.WriteLine($"[TpTrigger] Set TP={tpPrice} (entry={trade.MasterEntryPrice}) - waiting for Bybit to trigger it via ordinary testnet price movement.");

            var closedTrade = await PollForCopyTradeAsync(fixture, t => t.Status == CopyTradeStatus.Closed,
                TimeSpan.FromMinutes(15), "Timed out waiting for the Master's TP to trigger and the exit to be copied. The testnet market may simply not have moved 0.15% in this window - consider re-running.");
            Assert.That(closedTrade.Status, Is.EqualTo(CopyTradeStatus.Closed));

            await PollUntilAsync(() => GetOpenPositionAsync(childClient), p => p == null,
                CloseTimeout, PollInterval, "Timed out waiting for the Child position to actually close after the Master's TP triggered.");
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

    /// <summary>Prompt 2.5, scenario 2: symmetric to TpTrigger_ClosesMasterPosition_ChildPositionClosedToo, via a Stop Loss instead.</summary>
    [Test]
    public async Task SlTrigger_ClosesMasterPosition_ChildPositionClosedToo()
    {
        if (!CopytradingLiveTestConfig.HasCredentials)
            Assert.Inconclusive($"Set {CopytradingLiveTestConfig.MasterApiKeyEnv}/{CopytradingLiveTestConfig.MasterApiSecretEnv}/{CopytradingLiveTestConfig.ChildApiKeyEnv}/{CopytradingLiveTestConfig.ChildApiSecretEnv} to run this test.");

        var masterClient = CreateRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!);
        var childClient = CreateRestClient(CopytradingLiveTestConfig.ChildApiKey!, CopytradingLiveTestConfig.ChildApiSecret!);

        var masterPreExisting = await GetOpenPositionAsync(masterClient);
        var childPreExisting = await GetOpenPositionAsync(childClient);
        if (masterPreExisting != null || childPreExisting != null)
            Assert.Inconclusive($"{CopytradingLiveTestConfig.Symbol} already has an open position on Master and/or Child before the test started - close it manually first.");

        await using var fixture = await CopytradingLiveFixture.CreateAsync();
        await fixture.StartAsync();

        var positionOpened = false;
        try
        {
            var trade = await OpenMasterPositionAndWaitForCopyAsync(fixture, masterClient, childClient);
            positionOpened = true;

            var slPrice = Math.Round(trade.MasterEntryPrice * 0.9985m, 2); // Long entry - SL just below entry
            using var masterBybitClient = CreateBybitRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!);
            var slResult = await masterBybitClient.V5Api.Trading.SetTradingStopAsync(Category.Linear, CopytradingLiveTestConfig.Symbol, PositionIdx.OneWayMode, stopLoss: slPrice);
            Assert.That(slResult.Success, Is.True, $"Failed to set SL on Master: {slResult.Error?.Message}");
            TestContext.Progress.WriteLine($"[SlTrigger] Set SL={slPrice} (entry={trade.MasterEntryPrice}) - waiting for Bybit to trigger it via ordinary testnet price movement.");

            var closedTrade = await PollForCopyTradeAsync(fixture, t => t.Status == CopyTradeStatus.Closed,
                TimeSpan.FromMinutes(15), "Timed out waiting for the Master's SL to trigger and the exit to be copied. The testnet market may simply not have moved 0.15% in this window - consider re-running.");
            Assert.That(closedTrade.Status, Is.EqualTo(CopyTradeStatus.Closed));

            await PollUntilAsync(() => GetOpenPositionAsync(childClient), p => p == null,
                CloseTimeout, PollInterval, "Timed out waiting for the Child position to actually close after the Master's SL triggered.");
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

    /// <summary>
    /// Prompt 2.5, scenario 3: simulates a clean server restart via a *second* CopytradingLiveFixture
    /// instance attached to the same underlying (InMemory) database as the first - the first fixture is
    /// fully disposed (all background loops stopped) before the Master's close happens, so no event for it
    /// is ever observed by "the old process". This is the "process restarted, state reloaded from the DB,
    /// services start fresh" simulation already used by CopyEngineServiceTests' own restart test - an actual
    /// kill+relaunch of the CryptoManager.Net.exe host process would need real appsettings/DB/port
    /// provisioning and is out of scope for this suite (see doc/Feature Copytrading/Recon.txt, Prompt 2.5).
    /// Exercises PositionReconciliationService's Exit-divergence pass (Prompt 2.1) specifically: the Child's
    /// CopyTrade row is still Status=Copied and its exchange position still open when the "new process"
    /// starts, while the Master is already flat.
    /// </summary>
    [Test]
    public async Task Restart_MasterClosedWhileServerWasDown_ChildPositionClosedOnStartup()
    {
        if (!CopytradingLiveTestConfig.HasCredentials)
            Assert.Inconclusive($"Set {CopytradingLiveTestConfig.MasterApiKeyEnv}/{CopytradingLiveTestConfig.MasterApiSecretEnv}/{CopytradingLiveTestConfig.ChildApiKeyEnv}/{CopytradingLiveTestConfig.ChildApiSecretEnv} to run this test.");

        var masterClient = CreateRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!);
        var childClient = CreateRestClient(CopytradingLiveTestConfig.ChildApiKey!, CopytradingLiveTestConfig.ChildApiSecret!);

        var masterPreExisting = await GetOpenPositionAsync(masterClient);
        var childPreExisting = await GetOpenPositionAsync(childClient);
        if (masterPreExisting != null || childPreExisting != null)
            Assert.Inconclusive($"{CopytradingLiveTestConfig.Symbol} already has an open position on Master and/or Child before the test started - close it manually first.");

        var dbName = $"copytrading-live-restart-{Guid.NewGuid()}";
        var positionOpened = false;
        try
        {
            int groupId, linkId, masterAccountId, childAccountId;
            await using (var fixture1 = await CopytradingLiveFixture.CreateAsync(dbName))
            {
                groupId = fixture1.GroupId;
                linkId = fixture1.LinkId;
                masterAccountId = fixture1.MasterAccountId;
                childAccountId = fixture1.ChildAccountId;

                await fixture1.StartAsync();
                await OpenMasterPositionAndWaitForCopyAsync(fixture1, masterClient, childClient);
                positionOpened = true;
                // fixture1 disposed here (end of using block) - all background loops stop, simulating the
                // server process shutting down while the Master still holds the position.
            }

            // "The server is down": close the Master's position directly via REST, exactly as if the Master
            // had closed (e.g. via TP/SL) at a moment no server instance was there to observe it.
            var masterPosition = await GetOpenPositionAsync(masterClient);
            Assert.That(masterPosition, Is.Not.Null, "Master position should still be open right after the simulated shutdown.");
            var closeResult = await masterClient.PlaceFuturesOrderAsync(CopytradingLiveTestConfig.Exchange,
                new PlaceFuturesOrderRequest(Symbol, SharedOrderSide.Sell, SharedOrderType.Market, SharedQuantity.Base(masterPosition!.PositionSize), reduceOnly: true));
            Assert.That(closeResult.Success, Is.True, $"Failed to close the Master position while 'the server was down': {closeResult.Error?.Message}");

            await PollUntilAsync(() => GetOpenPositionAsync(masterClient), p => p == null,
                CloseTimeout, PollInterval, "Timed out waiting for the Master's manual close to settle.");

            await using var fixture2 = await CopytradingLiveFixture.CreateAsync(dbName, groupId, linkId, masterAccountId, childAccountId);
            await fixture2.StartAsync(); // runs one deterministic PositionReconciliationService sweep immediately

            await PollUntilAsync(() => GetOpenPositionAsync(childClient), p => p == null,
                CloseTimeout, PollInterval, "Timed out waiting for PositionReconciliationService to close the Child position on startup after the simulated restart.");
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

    /// <summary>
    /// Prompt 2.5, scenario 4: Master sets a TP, then moves it - asserts both the initial propagation and
    /// the move reach the Child (CopyTradeExecutor.HandleTpSlEventAsync, Prompt 2.3). Deliberately doesn't
    /// assert an exact translated price (real entry-price slippage between Master/Child makes the precise
    /// percentage-of-entry math a live-timing-dependent computation) - it asserts the Child's TP lands above
    /// its own entry (proving the percentage translation, not a raw copied price) and that it actually
    /// changes value after the Master moves theirs.
    /// </summary>
    [Test]
    public async Task TpSlAdjustment_PropagatesToChild()
    {
        if (!CopytradingLiveTestConfig.HasCredentials)
            Assert.Inconclusive($"Set {CopytradingLiveTestConfig.MasterApiKeyEnv}/{CopytradingLiveTestConfig.MasterApiSecretEnv}/{CopytradingLiveTestConfig.ChildApiKeyEnv}/{CopytradingLiveTestConfig.ChildApiSecretEnv} to run this test.");

        var masterClient = CreateRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!);
        var childClient = CreateRestClient(CopytradingLiveTestConfig.ChildApiKey!, CopytradingLiveTestConfig.ChildApiSecret!);

        var masterPreExisting = await GetOpenPositionAsync(masterClient);
        var childPreExisting = await GetOpenPositionAsync(childClient);
        if (masterPreExisting != null || childPreExisting != null)
            Assert.Inconclusive($"{CopytradingLiveTestConfig.Symbol} already has an open position on Master and/or Child before the test started - close it manually first.");

        await using var fixture = await CopytradingLiveFixture.CreateAsync();
        await fixture.StartAsync();

        var positionOpened = false;
        try
        {
            var trade = await OpenMasterPositionAndWaitForCopyAsync(fixture, masterClient, childClient);
            positionOpened = true;

            using var masterBybitClient = CreateBybitRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!);

            var initialTpPrice = Math.Round(trade.MasterEntryPrice * 1.10m, 2);
            var setResult = await masterBybitClient.V5Api.Trading.SetTradingStopAsync(Category.Linear, CopytradingLiveTestConfig.Symbol, PositionIdx.OneWayMode, takeProfit: initialTpPrice);
            Assert.That(setResult.Success, Is.True, $"Failed to set initial TP on Master: {setResult.Error?.Message}");
            TestContext.Progress.WriteLine($"[TpSlAdjustment] Master TP set to {initialTpPrice} (entry {trade.MasterEntryPrice}).");

            var childAfterInitialSet = await PollUntilAsync(() => GetOpenPositionAsync(childClient), p => p?.TakeProfitPrice is > 0m,
                JournalTimeout, PollInterval, "Timed out waiting for the initial TP to propagate to the Child (CopyTradeExecutor.HandleTpSlEventAsync, Prompt 2.3).");
            Assert.That(childAfterInitialSet!.TakeProfitPrice, Is.GreaterThan(childAfterInitialSet.AverageOpenPrice), "Child TP should land above its own entry price for a Long position - proves the percentage-of-entry translation, not a raw copied price.");
            var firstChildTp = childAfterInitialSet.TakeProfitPrice!.Value;
            TestContext.Progress.WriteLine($"[TpSlAdjustment] Child TP propagated as {firstChildTp} (Child entry {childAfterInitialSet.AverageOpenPrice}).");

            var movedTpPrice = Math.Round(trade.MasterEntryPrice * 1.15m, 2);
            var moveResult = await masterBybitClient.V5Api.Trading.SetTradingStopAsync(Category.Linear, CopytradingLiveTestConfig.Symbol, PositionIdx.OneWayMode, takeProfit: movedTpPrice);
            Assert.That(moveResult.Success, Is.True, $"Failed to move TP on Master: {moveResult.Error?.Message}");
            TestContext.Progress.WriteLine($"[TpSlAdjustment] Master TP moved to {movedTpPrice}.");

            await PollUntilAsync(() => GetOpenPositionAsync(childClient), p => p?.TakeProfitPrice != null && p.TakeProfitPrice.Value != firstChildTp,
                JournalTimeout, PollInterval, "Timed out waiting for the moved TP to propagate to the Child.");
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

    /// <summary>
    /// Prompt 2.5, scenario 5: exercises the full entry-order-mirroring pipeline (Prompt 2.4) against real
    /// Bybit - a still-open Master Limit order gets mirrored, amended (native Bybit EditOrderAsync; SharedApis
    /// has no edit-order concept at all, confirmed during Prompt 2.4's research, so cancel+replace on our
    /// side is the only path, but the Master's own amend here can legitimately use Bybit's native endpoint),
    /// and finally cancelled.
    /// </summary>
    [Test]
    public async Task EntryOrderAdjustmentAndCancellation_PropagateToChild()
    {
        if (!CopytradingLiveTestConfig.HasCredentials)
            Assert.Inconclusive($"Set {CopytradingLiveTestConfig.MasterApiKeyEnv}/{CopytradingLiveTestConfig.MasterApiSecretEnv}/{CopytradingLiveTestConfig.ChildApiKeyEnv}/{CopytradingLiveTestConfig.ChildApiSecretEnv} to run this test.");

        var masterClient = CreateRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!);
        var childClient = CreateRestClient(CopytradingLiveTestConfig.ChildApiKey!, CopytradingLiveTestConfig.ChildApiSecret!);

        var masterPreExisting = await GetOpenPositionAsync(masterClient);
        var childPreExisting = await GetOpenPositionAsync(childClient);
        if (masterPreExisting != null || childPreExisting != null)
            Assert.Inconclusive($"{CopytradingLiveTestConfig.Symbol} already has an open position on Master and/or Child before the test started - close it manually first.");

        await using var fixture = await CopytradingLiveFixture.CreateAsync();
        await fixture.StartAsync();

        var orderPlaced = false;
        try
        {
            var tickerResult = await masterClient.GetFuturesTickerAsync(CopytradingLiveTestConfig.Exchange, new GetTickerRequest(Symbol));
            Assert.That(tickerResult.Success, Is.True, $"Failed to fetch ticker: {tickerResult.Error?.Message}");
            var currentPrice = tickerResult.Data.LastPrice ?? tickerResult.Data.MarkPrice!.Value;
            var entryQuantity = await GetEntryQuantityAsync(masterClient, 100m);

            // 20% below market - realistically won't fill during the test window.
            var limitPrice = Math.Round(currentPrice * 0.80m, 2);
            var placeResult = await masterClient.PlaceFuturesOrderAsync(CopytradingLiveTestConfig.Exchange,
                new PlaceFuturesOrderRequest(Symbol, SharedOrderSide.Buy, SharedOrderType.Limit, entryQuantity, limitPrice));
            Assert.That(placeResult.Success, Is.True, $"Failed to place Master Limit entry order: {placeResult.Error?.Message}");
            orderPlaced = true;
            var masterOrderId = placeResult.Data!.Id;
            TestContext.Progress.WriteLine($"[EntryOrder] Master Limit order {masterOrderId} placed at {limitPrice} (market ~{currentPrice}).");

            // --- Prompt 2.4: the still-open Master Limit order should be mirrored onto the Child ---
            var trade = await PollForCopyTradeAsync(fixture, t => t.Status == CopyTradeStatus.Pending && t.ChildEntryOrderId != null,
                CopyTimeout, "Timed out waiting for the open Master Limit order to be mirrored onto the Child.");
            var originalChildOrderId = trade.ChildEntryOrderId!;

            var childOrder = await GetChildOrderAsync(childClient, originalChildOrderId);
            Assert.That(childOrder, Is.Not.Null, "Mirrored Child Limit order should be visible via GetFuturesOrderAsync");
            Assert.That(childOrder!.OrderPrice, Is.EqualTo(limitPrice));
            TestContext.Progress.WriteLine($"[EntryOrder] Child mirrored Limit order {childOrder.OrderId} at {childOrder.OrderPrice}.");

            // --- Amend: move the Master's order price (native Bybit amend) ---
            using var masterBybitClient = CreateBybitRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!);
            var newLimitPrice = Math.Round(currentPrice * 0.82m, 2);
            var amendResult = await masterBybitClient.V5Api.Trading.EditOrderAsync(Category.Linear, CopytradingLiveTestConfig.Symbol, orderId: masterOrderId, price: newLimitPrice);
            Assert.That(amendResult.Success, Is.True, $"Failed to amend Master's order: {amendResult.Error?.Message}");
            TestContext.Progress.WriteLine($"[EntryOrder] Master order amended to {newLimitPrice}.");

            // CopyTradeExecutor.HandleEntryOrderMovedAsync (Prompt 2.4) cancel+replaces the Child's mirrored
            // order under a *new* ClientOrderId revision - ChildEntryOrderId changing away from the original
            // id is the reliable signal that the replace actually happened (rather than re-scanning the
            // exchange's open orders by price).
            var movedTrade = await PollForCopyTradeAsync(fixture, t => t.ChildEntryOrderId != null && t.ChildEntryOrderId != originalChildOrderId,
                CopyTimeout, "Timed out waiting for the Child's mirrored order to be cancel+replaced after the Master amended it.");

            var newChildOrder = await GetChildOrderAsync(childClient, movedTrade.ChildEntryOrderId!);
            Assert.That(newChildOrder, Is.Not.Null);
            Assert.That(newChildOrder!.OrderPrice, Is.EqualTo(newLimitPrice));
            TestContext.Progress.WriteLine($"[EntryOrder] Child order replaced as {newChildOrder.OrderId} at {newChildOrder.OrderPrice}.");

            // --- Cancel: the Master cancels their order entirely ---
            var cancelResult = await masterClient.CancelFuturesOrderAsync(CopytradingLiveTestConfig.Exchange, new CancelOrderRequest(Symbol, masterOrderId));
            Assert.That(cancelResult.Success, Is.True, $"Failed to cancel Master's order: {cancelResult.Error?.Message}");
            orderPlaced = false; // nothing left on the Master from here on
            TestContext.Progress.WriteLine("[EntryOrder] Master order cancelled.");

            await PollForCopyTradeAsync(fixture, t => t.Status == CopyTradeStatus.Cancelled,
                CopyTimeout, "Timed out waiting for the Child's mirrored order to be cancelled too.");

            var childOpenOrdersResult = await childClient.GetFuturesOpenOrdersAsync(CopytradingLiveTestConfig.Exchange, new GetOpenOrdersRequest(Symbol));
            Assert.That(childOpenOrdersResult.Success, Is.True, $"Failed to fetch Child open orders: {childOpenOrdersResult.Error?.Message}");
            Assert.That(childOpenOrdersResult.Data, Is.Empty, "Child should have no open orders left after the Master cancelled theirs");
        }
        finally
        {
            if (orderPlaced)
                await TryCancelLeftoverOrdersAsync(masterClient, "Master");
            await TryCancelLeftoverOrdersAsync(childClient, "Child");
        }
    }

    /// <summary>
    /// Prompt 2.5, scenario 6: pausing the CopyGroup stops MasterTrackerService's tracking session for it on
    /// the next config-watch pass (same mechanism MasterTrackerServiceTests.
    /// ReconcileSessionsAsync_GroupPausedBetweenPasses_StopsSessionAndIgnoresFurtherEmissions already
    /// exercises) - a controlled stand-in for "the websocket connection dropped and an update was lost",
    /// far more reliable in a black-box live test than actually interfering with network traffic. While
    /// paused, the Master's close is guaranteed to never be classified/published at all. Resuming the group
    /// re-activates PositionReconciliationService for it too (it also only reconciles Active groups), whose
    /// next sweep (interval sped up to 5s for this fixture) is the only thing left that can notice the Child
    /// is now out of sync.
    /// </summary>
    [Test]
    public async Task MissedEventWhilePaused_ChildPositionStillClosedByReconciliation()
    {
        if (!CopytradingLiveTestConfig.HasCredentials)
            Assert.Inconclusive($"Set {CopytradingLiveTestConfig.MasterApiKeyEnv}/{CopytradingLiveTestConfig.MasterApiSecretEnv}/{CopytradingLiveTestConfig.ChildApiKeyEnv}/{CopytradingLiveTestConfig.ChildApiSecretEnv} to run this test.");

        var masterClient = CreateRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!);
        var childClient = CreateRestClient(CopytradingLiveTestConfig.ChildApiKey!, CopytradingLiveTestConfig.ChildApiSecret!);

        var masterPreExisting = await GetOpenPositionAsync(masterClient);
        var childPreExisting = await GetOpenPositionAsync(childClient);
        if (masterPreExisting != null || childPreExisting != null)
            Assert.Inconclusive($"{CopytradingLiveTestConfig.Symbol} already has an open position on Master and/or Child before the test started - close it manually first.");

        await using var fixture = await CopytradingLiveFixture.CreateAsync();
        await fixture.StartAsync();

        var positionOpened = false;
        try
        {
            var trade = await OpenMasterPositionAndWaitForCopyAsync(fixture, masterClient, childClient);
            positionOpened = true;

            await fixture.SetGroupPausedAsync(true);
            TestContext.Progress.WriteLine("[MissedEvent] Group paused - Master tracking session stopped.");

            var closeResult = await masterClient.PlaceFuturesOrderAsync(CopytradingLiveTestConfig.Exchange,
                new PlaceFuturesOrderRequest(Symbol, SharedOrderSide.Sell, SharedOrderType.Market, SharedQuantity.Base(trade.MasterQty), reduceOnly: true));
            Assert.That(closeResult.Success, Is.True, $"Failed to close the Master position while the group was paused: {closeResult.Error?.Message}");

            await PollUntilAsync(() => GetOpenPositionAsync(masterClient), p => p == null,
                CloseTimeout, PollInterval, "Timed out waiting for the Master's close to settle.");
            TestContext.Progress.WriteLine("[MissedEvent] Master closed while paused - no event was ever published for this.");

            await fixture.SetGroupPausedAsync(false);
            TestContext.Progress.WriteLine("[MissedEvent] Group resumed - relying purely on PositionReconciliationService's next sweep from here.");

            await PollUntilAsync(() => GetOpenPositionAsync(childClient), p => p == null,
                TimeSpan.FromSeconds(30), PollInterval, "Timed out waiting for PositionReconciliationService to close the Child position after the Master's close was missed while the group was paused.");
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

    /// <summary>Shared "open ~100 USDT Master long, wait for the Child to copy it" opening used by several of the scenarios above.</summary>
    private static async Task<CopyTrade> OpenMasterPositionAndWaitForCopyAsync(CopytradingLiveFixture fixture, ExchangeRestClient masterClient, ExchangeRestClient childClient, decimal quoteAmount = 100m)
    {
        var entryQuantity = await GetEntryQuantityAsync(masterClient, quoteAmount);
        var entryResult = await masterClient.PlaceFuturesOrderAsync(CopytradingLiveTestConfig.Exchange,
            new PlaceFuturesOrderRequest(Symbol, SharedOrderSide.Buy, SharedOrderType.Market, entryQuantity));
        Assert.That(entryResult.Success, Is.True, $"Failed to place Master entry order: {entryResult.Error?.Message}");

        var trade = await PollForCopyTradeAsync(fixture, t => t.Status is CopyTradeStatus.Copied or CopyTradeStatus.Rejected or CopyTradeStatus.Error,
            CopyTimeout, "Timed out waiting for the entry to be copied to the Child (CopyTrade never reached a terminal state).");
        Assert.That(trade.Status, Is.EqualTo(CopyTradeStatus.Copied), $"Entry was not copied: Status={trade.Status}, RejectReasonCode={trade.RejectReasonCode}");

        await PollUntilAsync(() => GetOpenPositionAsync(childClient), p => p != null,
            CopyTimeout, PollInterval, "Timed out waiting for the copied position to appear on the Child account.");

        return trade;
    }

    private static async Task<SharedFuturesOrder?> GetChildOrderAsync(ExchangeRestClient client, string orderId)
    {
        var result = await client.GetFuturesOrderAsync(CopytradingLiveTestConfig.Exchange, new GetOrderRequest(Symbol, orderId));
        return result.Success ? result.Data : null;
    }

    /// <summary>Cleanup helper mirroring TryCloseLeftoverPositionAsync's shape, for the entry-order scenario (Prompt 2.4/2.5) which can leave a Limit order open on either account instead of a position.</summary>
    private static async Task TryCancelLeftoverOrdersAsync(ExchangeRestClient client, string label)
    {
        try
        {
            var openOrders = await client.GetFuturesOpenOrdersAsync(CopytradingLiveTestConfig.Exchange, new GetOpenOrdersRequest(Symbol));
            if (!openOrders.Success)
            {
                TestContext.Progress.WriteLine($"[Cleanup] Could not fetch {label} open orders ({openOrders.Error?.Message}) - check manually.");
                return;
            }

            foreach (var order in openOrders.Data)
            {
                var cancelResult = await client.CancelFuturesOrderAsync(CopytradingLiveTestConfig.Exchange, new CancelOrderRequest(Symbol, order.OrderId));
                TestContext.Progress.WriteLine(cancelResult.Success
                    ? $"[Cleanup] Cancelled leftover {label} order {order.OrderId}."
                    : $"[Cleanup] FAILED to cancel leftover {label} order {order.OrderId}: {cancelResult.Error?.Message}. Cancel it manually.");
            }
        }
        catch (Exception ex)
        {
            TestContext.Progress.WriteLine($"[Cleanup] Exception while cancelling leftover {label} orders: {ex.Message}. Check manually.");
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
        => await GetOpenPositionAsync(client, Symbol);

    private static async Task<SharedPosition?> GetOpenPositionAsync(ExchangeRestClient client, SharedSymbol symbol)
    {
        var result = await client.GetPositionsAsync(CopytradingLiveTestConfig.Exchange, new GetPositionsRequest(symbol));
        if (!result.Success)
            return null;

        return result.Data.FirstOrDefault(x => x.PositionSize != 0);
    }

    /// <summary>Ad-hoc diagnostic - reports current position state for an arbitrary symbol on both accounts. Pass e.g. "BTCUSDT" to check a real production CopyGroup, not just this project's SOLUSDT fixture.</summary>
    [Test]
    [TestCase("BTC", "USDT")]
    [TestCase("ETH", "USDT")]
    [TestCase("SOL", "USDT")]
    [TestCase("DOGE", "USDT")]
    public async Task ReportOpenPositionsForSymbol(string baseAsset, string quoteAsset)
    {
        if (!CopytradingLiveTestConfig.HasCredentials)
            Assert.Inconclusive($"Set {CopytradingLiveTestConfig.MasterApiKeyEnv}/{CopytradingLiveTestConfig.MasterApiSecretEnv}/{CopytradingLiveTestConfig.ChildApiKeyEnv}/{CopytradingLiveTestConfig.ChildApiSecretEnv} to run this test.");

        var symbol = new SharedSymbol(TradingMode.PerpetualLinear, baseAsset, quoteAsset);
        var masterClient = CreateRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!);
        var childClient = CreateRestClient(CopytradingLiveTestConfig.ChildApiKey!, CopytradingLiveTestConfig.ChildApiSecret!);

        var master = await GetOpenPositionAsync(masterClient, symbol);
        var child = await GetOpenPositionAsync(childClient, symbol);

        TestContext.Progress.WriteLine($"Master {baseAsset}{quoteAsset}: {(master == null ? "flat" : $"{master.PositionSide} {master.PositionSize} @ {master.AverageOpenPrice} TP={master.TakeProfitPrice} SL={master.StopLossPrice} SharedSymbol={master.SharedSymbol}")}");
        TestContext.Progress.WriteLine($"Child  {baseAsset}{quoteAsset}: {(child == null ? "flat" : $"{child.PositionSide} {child.PositionSize} @ {child.AverageOpenPrice} TP={child.TakeProfitPrice} SL={child.StopLossPrice} SharedSymbol={child.SharedSymbol}")}");
    }

    /// <summary>Ad-hoc diagnostic - dumps recent order history for a symbol on the Master account, to cross-check against what MasterOrderClassifier detected.</summary>
    [Test]
    [TestCase("BTCUSDT")]
    public async Task ReportMasterOrderHistory(string symbol)
    {
        if (!CopytradingLiveTestConfig.HasCredentials)
            Assert.Inconclusive($"Set {CopytradingLiveTestConfig.MasterApiKeyEnv}/{CopytradingLiveTestConfig.MasterApiSecretEnv} to run this test.");

        using var masterBybitClient = CreateBybitRestClient(CopytradingLiveTestConfig.MasterApiKey!, CopytradingLiveTestConfig.MasterApiSecret!);
        var result = await masterBybitClient.V5Api.Trading.GetOrderHistoryAsync(Category.Linear, symbol: symbol, limit: 20);
        Assert.That(result.Success, Is.True, $"Failed to fetch order history: {result.Error?.Message}");

        foreach (var order in result.Data.List.OrderBy(x => x.CreateTime))
        {
            TestContext.Progress.WriteLine($"{order.CreateTime:HH:mm:ss.fff} {order.Side} qty={order.Quantity} filled={order.QuantityFilled} reduceOnly={order.ReduceOnly} status={order.Status} avgPrice={order.AveragePrice} orderId={order.OrderId}");
        }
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
            // Standalone client, constructed directly rather than through Program.cs's AddCryptoClients DI
            // registration - doesn't inherit the app's bybitOptions.Rest.AutoTimestamp = true fix, so needs
            // it set here too or this test hits the same clock-skew "10002 invalid timestamp" error the
            // main app did on a machine whose clock has drifted from Bybit's server time.
            o.Rest.AutoTimestamp = true;
        });
}
