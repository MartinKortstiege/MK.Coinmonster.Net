// MT5 PoC Harness - MtApi5 bridge (Prompt M1, Phase 0).
//
// NOT VERIFIED END-TO-END: written against MtApi5Client's documented public API
// (github.com/vdemydiuk/mtapi, MtApi5/MtApi5Client.cs) and MQL5's own stable, long-standing
// ENUM_ACCOUNT_INFO_*/ENUM_SYMBOL_INFO_*/ENUM_POSITION_PROPERTY_*/ENUM_DEAL_PROPERTY_* names - but this
// environment has no MT5 terminal or MtApi5.dll to actually compile and run against. Treat the exact enum
// member names and MqlTradeResult/MqlTick field names below as "should be right, first thing to check if
// this doesn't build" once you have the real DLL referenced (see ../../README.md's Prerequisites).

using System.Diagnostics;
using Mt5PocMtApi;
using MtApi5;

if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
{
    Options.PrintUsage();
    return 0;
}

Options options;
try
{
    options = Options.Parse(args);
}
catch (Exception ex)
{
    Console.WriteLine("Error: " + ex.Message);
    Options.PrintUsage();
    return 1;
}

Console.WriteLine("=== MT5 PoC Harness - MtApi5 bridge ===");
Console.WriteLine($"Host:Port:      {options.Host}:{options.Port}");
Console.WriteLine($"Symbol:         {options.Symbol}");
Console.WriteLine($"Deals lookback: {options.DealsHistoryDays} days");
Console.WriteLine($"CSV output:     {Path.GetFullPath(options.CsvPath)}");
Console.WriteLine();

using var csv = new CsvLogger(options.CsvPath);
var client = new MtApi5Client();

// Every action gets its own Stopwatch + CSV row regardless of success/failure, per Prompt M1's spec - a
// failed step is itself a measurement (e.g. "Modify TP/SL took 4200ms then errored" is exactly the kind of
// data point Gate 1's ADR needs), so this deliberately does not abort the whole run on the first failure.
T? Timed<T>(string aktion, Func<T> action)
{
    var sw = Stopwatch.StartNew();
    try
    {
        var result = action();
        sw.Stop();
        csv.Write(aktion, sw.ElapsedMilliseconds, "OK", Summarize(result));
        Console.WriteLine($"[OK]   {aktion} ({sw.ElapsedMilliseconds} ms)");
        return result;
    }
    catch (Exception ex)
    {
        sw.Stop();
        csv.Write(aktion, sw.ElapsedMilliseconds, "ERROR", ex.Message);
        Console.WriteLine($"[FAIL] {aktion} ({sw.ElapsedMilliseconds} ms): {ex.Message}");
        return default;
    }
}

static string Summarize(object? result) => result switch
{
    null => "",
    string s => s,
    System.Collections.IEnumerable e and not string => string.Join(" | ", e.Cast<object>().Select(x => x?.ToString() ?? "")),
    _ => result.ToString() ?? ""
};

// --- Connect --------------------------------------------------------------------------------------------

Timed("Connect", () =>
{
    client.Connect(options.Host, options.Port).GetAwaiter().GetResult();
    if (client.Mt5ConnectionState != Mt5ConnectionState.Connected)
        throw new InvalidOperationException($"Connection state after Connect() is {client.Mt5ConnectionState}, expected Connected.");
    return $"state={client.Mt5ConnectionState}";
});

if (client.Mt5ConnectionState != Mt5ConnectionState.Connected)
{
    Console.WriteLine("Could not connect - aborting (see CSV for the error).");
    return 1;
}

// --- Login-Verifikation + Demo-account guard -------------------------------------------------------------
// MUST run before any action beyond AccountInfo, per Prompt M1's explicit "WICHTIG" - MT5 reports the
// account's real trade mode itself (ACCOUNT_TRADE_MODE), so this can't be fooled by a wrong account label.

var login = Timed("Login-Verifikation", () => client.AccountInfoInteger(ENUM_ACCOUNT_INFO_INTEGER.ACCOUNT_LOGIN));

var tradeMode = Timed("AccountInfo.TradeMode", () => (ENUM_ACCOUNT_TRADE_MODE)client.AccountInfoInteger(ENUM_ACCOUNT_INFO_INTEGER.ACCOUNT_TRADE_MODE));

if (tradeMode != ENUM_ACCOUNT_TRADE_MODE.ACCOUNT_TRADE_MODE_DEMO && !options.ConfirmLive)
{
    Console.WriteLine();
    Console.WriteLine($"REFUSING TO RUN: account {login} reports trade mode {tradeMode}, not Demo.");
    Console.WriteLine("This harness places real orders (Market + TP/SL, Modify, Close) as part of its measurement run.");
    Console.WriteLine("If this is really intended, re-run with --confirm-live. For this PoC, it should never be intended.");
    csv.Write("DemoGuard", 0, "REFUSED", $"login={login} tradeMode={tradeMode}");
    client.Disconnect();
    return 1;
}

// --- AccountInfo ------------------------------------------------------------------------------------------

Timed("AccountInfo", () =>
{
    var balance = client.AccountInfoDouble(ENUM_ACCOUNT_INFO_DOUBLE.ACCOUNT_BALANCE);
    var equity = client.AccountInfoDouble(ENUM_ACCOUNT_INFO_DOUBLE.ACCOUNT_EQUITY);
    var margin = client.AccountInfoDouble(ENUM_ACCOUNT_INFO_DOUBLE.ACCOUNT_MARGIN);
    var marginFree = client.AccountInfoDouble(ENUM_ACCOUNT_INFO_DOUBLE.ACCOUNT_MARGIN_FREE);
    var currency = client.AccountInfoString(ENUM_ACCOUNT_INFO_STRING.ACCOUNT_CURRENCY);
    var leverage = client.AccountInfoInteger(ENUM_ACCOUNT_INFO_INTEGER.ACCOUNT_LEVERAGE);
    return $"login={login} balance={balance} equity={equity} margin={margin} marginFree={marginFree} currency={currency} leverage={leverage} tradeMode={tradeMode}";
});

// --- SymbolInfo dump --------------------------------------------------------------------------------------

var contractSize = Timed("SymbolInfo.ContractSize", () => client.SymbolInfoDouble(options.Symbol, ENUM_SYMBOL_INFO_DOUBLE.SYMBOL_TRADE_CONTRACT_SIZE));
var volumeStep = Timed("SymbolInfo.VolumeStep", () => client.SymbolInfoDouble(options.Symbol, ENUM_SYMBOL_INFO_DOUBLE.SYMBOL_VOLUME_STEP));
var volumeMin = Timed("SymbolInfo.VolumeMin", () => client.SymbolInfoDouble(options.Symbol, ENUM_SYMBOL_INFO_DOUBLE.SYMBOL_VOLUME_MIN));
var volumeMax = Timed("SymbolInfo.VolumeMax", () => client.SymbolInfoDouble(options.Symbol, ENUM_SYMBOL_INFO_DOUBLE.SYMBOL_VOLUME_MAX));
Timed("SymbolInfo.StopsLevel", () => client.SymbolInfoInteger(options.Symbol, ENUM_SYMBOL_INFO_INTEGER.SYMBOL_TRADE_STOPS_LEVEL));
Timed("SymbolInfo.FreezeLevel", () => client.SymbolInfoInteger(options.Symbol, ENUM_SYMBOL_INFO_INTEGER.SYMBOL_TRADE_FREEZE_LEVEL));
Timed("SymbolInfo.FillingMode", () => client.SymbolInfoInteger(options.Symbol, ENUM_SYMBOL_INFO_INTEGER.SYMBOL_FILLING_MODE));
Timed("SymbolInfo.MarginMode", () => client.SymbolInfoInteger(options.Symbol, ENUM_SYMBOL_INFO_INTEGER.SYMBOL_TRADE_CALC_MODE));
var digits = Timed("SymbolInfo.Digits", () => client.SymbolInfoInteger(options.Symbol, ENUM_SYMBOL_INFO_INTEGER.SYMBOL_DIGITS));

// --- Positions --------------------------------------------------------------------------------------------

Timed("Positionen", () =>
{
    var total = client.PositionsTotal();
    var rows = new List<string>();
    for (var i = 0; i < total; i++)
    {
        var ticket = client.PositionGetTicket(i);
        if (!client.PositionSelectByTicket(ticket))
            continue;
        var symbol = client.PositionGetString(ENUM_POSITION_PROPERTY_STRING.POSITION_SYMBOL);
        var volume = client.PositionGetDouble(ENUM_POSITION_PROPERTY_DOUBLE.POSITION_VOLUME);
        var profit = client.PositionGetDouble(ENUM_POSITION_PROPERTY_DOUBLE.POSITION_PROFIT);
        rows.Add($"#{ticket} {symbol} vol={volume} profit={profit}");
    }
    return rows;
});

// --- Deals-History (letzte N Tage) -------------------------------------------------------------------------

Timed($"Deals-History({options.DealsHistoryDays}d)", () =>
{
    var from = DateTime.UtcNow.AddDays(-options.DealsHistoryDays);
    var to = DateTime.UtcNow;
    if (!client.HistorySelect(from, to))
        throw new InvalidOperationException("HistorySelect returned false.");

    var total = client.HistoryDealsTotal();
    var rows = new List<string>();
    for (var i = 0; i < total; i++)
    {
        var ticket = client.HistoryDealGetTicket(i);
        var symbol = client.HistoryDealGetString(ticket, ENUM_DEAL_PROPERTY_STRING.DEAL_SYMBOL);
        var profit = client.HistoryDealGetDouble(ticket, ENUM_DEAL_PROPERTY_DOUBLE.DEAL_PROFIT);
        var volume = client.HistoryDealGetDouble(ticket, ENUM_DEAL_PROPERTY_DOUBLE.DEAL_VOLUME);
        rows.Add($"#{ticket} {symbol} vol={volume} profit={profit}");
    }
    return rows;
});

// --- Market-Order mit TP/SL auf MinLot ------------------------------------------------------------------

var tick = Timed("SymbolInfoTick", () =>
{
    if (!client.SymbolInfoTick(options.Symbol, out var t) || t == null)
        throw new InvalidOperationException("SymbolInfoTick returned false/null - is the symbol name exactly as shown in the terminal, and is it in Market Watch?");
    return t;
});

if (tick == null)
{
    Console.WriteLine("No tick data - skipping order placement/modify/close steps.");
}
else
{
    // Rough, PoC-only SL/TP placement (1% away from Ask) - this harness measures bridge behavior, not
    // trading quality. StopsLevel/FreezeLevel (dumped above) determine the REAL minimum distance a
    // production adapter must respect; this PoC doesn't validate against them, it just needs A valid order
    // to exist to measure Modify/Close against.
    var ask = tick.Ask;
    var sl = Math.Round(ask * 0.99, (int)digits);
    var tp = Math.Round(ask * 1.01, (int)digits);

    var buyResult = Timed("Market-Order (Buy, TP/SL, MinLot)", () =>
    {
        if (!client.Buy(out var result, volumeMin, options.Symbol, 0, sl, tp, "Mt5Poc"))
            throw new InvalidOperationException($"Buy() returned false. Retcode={result?.Retcode}, Comment={result?.Comment}");
        return result;
    });

    if (buyResult != null)
    {
        // Netting-account assumption: exactly one position per symbol after this Buy. Hedging accounts
        // (multiple simultaneous positions per symbol) would need PositionGetTicket to disambiguate by the
        // just-placed order's ticket instead - noted as a known PoC simplification, not a production
        // assumption (Mt5SymbolMapper's CheckCapabilities, per the implementation plan, rejects Hedging
        // scenarios in V1 anyway).
        var positionTicket = Timed("Resolve position ticket", () =>
        {
            if (!client.PositionSelect(options.Symbol))
                throw new InvalidOperationException("PositionSelect returned false right after a successful Buy - unexpected.");
            return client.PositionGetTicket(0);
        });

        if (positionTicket != null && positionTicket != 0)
        {
            var newSl = Math.Round(ask * 0.985, (int)digits);
            var newTp = Math.Round(ask * 1.015, (int)digits);
            Timed("Modify TP/SL", () =>
            {
                if (!client.PositionModify(positionTicket.Value, newSl, newTp))
                    throw new InvalidOperationException("PositionModify returned false.");
                return $"ticket={positionTicket} sl={newSl} tp={newTp}";
            });

            Timed("Close", () =>
            {
                if (!client.PositionClose(positionTicket.Value, ulong.MaxValue, out var closeResult))
                    throw new InvalidOperationException($"PositionClose returned false. Retcode={closeResult?.Retcode}");
                return $"ticket={positionTicket} retcode={closeResult?.Retcode}";
            });
        }
    }
}

client.Disconnect();
Console.WriteLine();
Console.WriteLine($"Done. Results written to {Path.GetFullPath(options.CsvPath)}");
return 0;
