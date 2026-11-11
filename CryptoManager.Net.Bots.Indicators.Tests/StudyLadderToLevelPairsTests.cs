using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Bots.Gates;
using CryptoManager.Net.Bots.Market;
using CryptoManager.Net.Bots.Optimization;
using CryptoManager.Net.Trading;

namespace CryptoManager.Net.Bots.Indicators.Tests;

/// <summary>
/// Y8 study: "Leiter bis zum Level" with TP + SL at levels, minimum coverage 2.5 % and break-even at RR 1.5 as the template,
/// optimized with walk-forward (4 sections, the last one the test) on several pairs, Long and Short - 1 year of Binance
/// archive data (downloaded once, cached under %TEMP%\cm-archive). Writes %TEMP%\studie-y8-paare.md.
/// </summary>
[Explicit("Studie Y8: lädt Binance-Archivdaten und optimiert je Paar und Richtung (lange Laufzeit)")]
public class StudyLadderToLevelPairsTests
{
    private static readonly DateTime From = new(2025, 11, 10, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = new(2026, 11, 10, 0, 0, 0, DateTimeKind.Utc);
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly string Cache = Path.Combine(Path.GetTempPath(), "cm-archive");
    private static readonly BinanceArchiveSource Archive = new();

    private static readonly string[] Pairs = ["ETHUSDT", "SOLUSDT", "XRPUSDT", "NEARUSDT", "HYPEUSDT", "LINKUSDT", "XAUTUSDT"];

    [Test]
    public Task LadderToLevel_Optimized_WalkForward_SevenPairs() => RunStudyAsync(Pairs, From, "studie-y8-paare.md");

    /// <summary>XAUTUSDT's archive starts 26.03.2026: from the first day the level features have their history.</summary>
    [Test]
    public async Task LadderToLevel_Optimized_WalkForward_Xaut()
    {
        const string symbol = "XAUTUSDT";
        var listed = (await LoadCandlesAsync(symbol, new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc),
            ArchivePrice.Last)).OpenTime(0);
        var universe = ParameterSpace.FeatureUniverse(Template(symbol, TradeDirection.Long));
        var from = listed.Date.AddDays(1);
        while (FeatureDefinition.HistoryStart(universe, from) < listed)
        {
            from = from.AddDays(1);
        }

        await RunStudyAsync([symbol], from, "studie-y8-xaut.md");
    }

    private static async Task RunStudyAsync(IReadOnlyList<string> pairs, DateTime from, string fileName)
    {
        var rules = await LoadRulesAsync();
        var path = Path.Combine(Path.GetTempPath(), fileName);
        var report = new StringBuilder();
        report.AppendLine($"Zeitraum {from:dd.MM.yyyy}–{To.AddDays(-1):dd.MM.yyyy}, Mittelfristig 1000 USDT 2x Cross, SL 3 % (Ersatz), nach SL neuer Zyklus; " +
                          "Funding historisch, Liquidation Mark-Preis. Vorlage: TP + SL am Level, Leiter bis zum Level, Mindestabdeckung 2,5 %, Einstand ab RR 1,5. " +
                          "Optimierer: Budget 120, mind. 4 Zyklen je Jahr (anteilig), Walk-Forward 4 Abschnitte (Prüfabschnitt = letztes Viertel), " +
                          "5 Finalisten von 15, 2 versetzte Starts, Nachbarn. Jahr = ganzer Zeitraum (Backtest), Prüf = letztes Viertel.");
        report.AppendLine();
        report.AppendLine("| Paar | Richtung | Kurs Jahr / Prüf | Vorlage Jahr: Netto / DD / Zyklen | Statisch Jahr | Vorlage Prüf | Bester Finalist Prüf | dessen Statisch Prüf | Bester: Bausteine | Bester Suche (¾ Jahr) | Finalisten: Leiter bis Level / Ausschlüsse | Laufzeit |");
        report.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|");

        foreach (var symbol in pairs)
        {
            if (!rules.TryGetValue(symbol, out var symbolRules))
            {
                report.AppendLine($"| {symbol} | – | kein Binance-USDⓈ-M-Perpetual | | | | | | | | |");
                Flush();
                continue;
            }

            var template0 = Template(symbol, TradeDirection.Long);
            var universe = ParameterSpace.FeatureUniverse(template0);
            var historyStart = FeatureDefinition.HistoryStart(universe, from);
            var history = await LoadCandlesAsync(symbol, historyStart, To, ArchivePrice.Last);
            if (history.Count == 0 || history.OpenTime(0) > from.AddDays(1))
            {
                report.AppendLine($"| {symbol} | – | Archiv erst ab {(history.Count == 0 ? "–" : history.OpenTime(0).ToString("dd.MM.yyyy", Invariant))} | | | | | | | | |");
                Flush();
                continue;
            }

            var start = history.IndexOf(from);
            var candles = history.Slice(start, history.Count - start);
            var marks = await LoadCandlesAsync(symbol, from, To, ArchivePrice.Mark);
            var funding = await LoadFundingAsync(symbol, from, To);
            var provider = new IndicatorMarketContextProvider(history, universe, parallel: true);
            var settings = new BacktestSettings { LiquidationTrigger = LiquidationTrigger.MarkPrice };
            var year = Change(candles, 0, candles.Count - 1);
            var testFrom = candles.Count * 3 / 4;
            var testChange = Change(candles, testFrom, candles.Count - 1);

            foreach (var direction in new[] { TradeDirection.Long, TradeDirection.Short })
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var template = Template(symbol, direction);
                var markSeries = marks.Count > 0 ? marks : null;
                var templateYear = BacktestRunner.Run(template, candles, funding, symbolRules, settings, provider.For(IndicatorGates.RequiredFeatures(template)),
                    markPrices: markSeries).Metrics;
                var staticYear = BacktestRunner.Run(DcaDynamics.ToStatic(template), candles, funding, symbolRules, settings, markPrices: markSeries).Metrics;
                var job = new OptimizationJob
                {
                    Template = template,
                    Candles = candles,
                    Funding = funding,
                    MarkPrices = markSeries,
                    Rules = symbolRules,
                    Settings = settings,
                    Objective = new OptimizationObjective(limits: new OptimizationLimits { MinCycles = 4 }),
                    Budget = 120,
                    Seed = 1,
                    Robustness = new RobustnessSettings { Finalists = 5, MaxCandidates = 15, StaggeredStarts = 2 },
                    MarketContext = provider,
                    CompareTemplate = true
                };
                var result = OptimizationRunner.Run(job);
                watch.Stop();

                var best = result.Finalists.FirstOrDefault(f => f.IsRanked);
                var ranked = result.Finalists.Where(f => f.IsRanked).ToList();
                var excluded = result.Finalists.Where(f => !f.IsRanked).GroupBy(f => Reason(f.ExclusionReason!)).Select(g => $"{g.Count()}× {g.Key}");
                var searchBest = result.Ranking.FirstOrDefault();
                report.AppendLine($"| {symbol} | {direction} | {Pct(year)} / {Pct(testChange)} | {Metrics(templateYear)} | {Metrics(staticYear)} | {Run(result.TemplateTest)} | " +
                                  $"{(best == null ? "kein Finalist" : Run(best.Test))} | {(best?.Twin?.Test is { } twin ? Net(twin) : "–")} | " +
                                  $"{(best == null ? "–" : Blocks(best.Main.Config))} | " +
                                  $"{(searchBest == null ? "–" : $"{Run(searchBest)}; {Blocks(searchBest.Config)}")} | " +
                                  $"{ranked.Count(f => DcaDynamics.LevelStopLoss(f.Main.Config) is { Ladder: LevelLadder.ToLevel })} von {ranked.Count}" +
                                  $"{(excluded.Any() ? " / " + string.Join(", ", excluded) : "")} | {watch.Elapsed.TotalMinutes:0.0} min |");
                Flush();
                TestContext.Progress.WriteLine($"{symbol} {direction}: {watch.Elapsed.TotalMinutes:0.0} min");
            }
        }

        TestContext.Progress.WriteLine(report.ToString());
        TestContext.Progress.WriteLine(path);

        void Flush() => File.WriteAllText(path, report.ToString());
    }

    private static DcaBotConfig Template(string symbol, TradeDirection direction)
    {
        var preset = DcaPresetFactory.Create("MidTerm", 1000m, 2m, MarginMode.Cross, direction, symbol, "Binance");
        var levelSl = new LevelStopLossSettings
        {
            Ladder = LevelLadder.ToLevel, LadderMinPct = 2.5m, BreakEven = new BreakEvenSettings { TriggerRr = 1.5m }
        };
        return preset with
        {
            StopLoss = new StopLossSettings { Enabled = true, Pct = 3m, Reference = StopLossReference.AveragePrice, AfterHit = AfterStopLossAction.NewCycle },
            Dynamics = new DynamicsSettings { LevelTakeProfit = new LevelTakeProfitSettings(), LevelStopLoss = levelSl }
        };
    }

    /// <summary>"TP-Level, SL-Level (bis Level 2.5 %, Einstand RR 1.5), TP 1.2 %" - what the configuration's dynamics do.</summary>
    private static string Blocks(DcaBotConfig config)
    {
        var parts = new List<string>();
        if (DcaDynamics.LevelTakeProfit(config) is { } tp)
        {
            parts.Add($"TP-Level RR ≥ {F(tp.RrMin)}");
        }
        else
        {
            parts.Add($"TP {F(config.TakeProfit.Pct)} %");
        }

        if (DcaDynamics.LevelStopLoss(config) is { } sl)
        {
            var ladder = sl.Ladder == LevelLadder.ToLevel ? $"bis Level ≥ {F(sl.LadderMinPct)} %" : "fest";
            var breakEven = sl.BreakEven.Enabled ? $", Einstand RR {F(sl.BreakEven.TriggerRr)}" : "";
            parts.Add($"SL-Level ({ladder}{breakEven})");
        }
        else
        {
            parts.Add($"SL {F(config.StopLoss.Pct)} %");
        }

        if (DcaDynamics.ImpulseTrailing(config) != null)
        {
            parts.Add("Impuls");
        }

        if (DcaDynamics.Reentry(config) != null)
        {
            parts.Add("Wiedereinstieg");
        }

        return string.Join(", ", parts);
    }

    private static string Run(CandidateEvaluation? evaluation)
        => evaluation?.Metrics is { } m
            ? $"{Pct(m.NetProfitPct)} / {F(m.MaxDrawdownPct)} % / {m.Cycles}{(evaluation.Status == CandidateStatus.Evaluated ? "" : $" ({evaluation.ExclusionReason})")}"
            : evaluation?.ExclusionReason ?? "–";

    private static string Metrics(BacktestMetrics m) => $"{Pct(m.NetProfitPct)} / {F(m.MaxDrawdownPct)} % / {m.Cycles}{(m.Liquidated ? " liq." : "")}";

    /// <summary>"Abschnitt 2: liquidiert" → "liquidiert" - grouped over the finalists.</summary>
    private static string Reason(string reason) => reason.Contains(':') ? reason[(reason.IndexOf(':') + 1)..].Trim() : reason;

    private static string Net(CandidateEvaluation evaluation) => evaluation.Metrics is { } m ? Pct(m.NetProfitPct) : "–";

    private static decimal Change(CandleSeries candles, int from, int to) => (candles.Close(to) / candles.Close(from) - 1) * 100;

    private static string Pct(decimal value) => $"{(value >= 0 ? "+" : "")}{F(value)} %";

    private static string F(decimal value) => value.ToString("0.##", Invariant);

    // ===================================================================================== data

    /// <summary>Tick, quantity step, minimums from Binance's public exchange info; fees as in the app (maker 0.02 %, taker 0.05 %).</summary>
    private static async Task<Dictionary<string, SymbolTradingRules>> LoadRulesAsync()
    {
        using var http = new HttpClient();
        using var json = JsonDocument.Parse(await http.GetStringAsync("https://fapi.binance.com/fapi/v1/exchangeInfo"));
        var rules = new Dictionary<string, SymbolTradingRules>(StringComparer.Ordinal);
        foreach (var symbol in json.RootElement.GetProperty("symbols").EnumerateArray())
        {
            var name = symbol.GetProperty("symbol").GetString()!;
            if (!Pairs.Contains(name) || symbol.GetProperty("contractType").GetString() != "PERPETUAL")
            {
                continue;
            }

            var filters = symbol.GetProperty("filters").EnumerateArray().ToDictionary(f => f.GetProperty("filterType").GetString()!);
            rules[name] = new SymbolTradingRules(
                TickSize: D(filters["PRICE_FILTER"], "tickSize"),
                QtyStep: D(filters["LOT_SIZE"], "stepSize"),
                MinQty: D(filters["LOT_SIZE"], "minQty"),
                MinNotional: filters.TryGetValue("MIN_NOTIONAL", out var notional) ? D(notional, "notional") : 5m,
                MaxLeverage: null,
                MaintenanceMarginRate: null,
                MakerFeeRate: 0.0002m,
                TakerFeeRate: 0.0005m);
        }

        return rules;

        static decimal D(JsonElement element, string name) => decimal.Parse(element.GetProperty(name).GetString()!, NumberStyles.Float, Invariant);
    }

    /// <summary>1m candles from the monthly files, the current month from the daily ones; cached gzip CSV per file.</summary>
    private static async Task<CandleSeries> LoadCandlesAsync(string symbol, DateTime from, DateTime to, ArchivePrice price)
    {
        var files = new List<ArchiveFile>();
        for (var month = ArchiveFile.Month(from).Start; month < to; month = month.AddMonths(1))
        {
            files.Add(ArchiveFile.Month(month));
        }

        var candles = new List<Candle>();
        var loaded = await Task.WhenAll(files.Select(f => LoadFileAsync(symbol, f, price, to)));
        foreach (var part in loaded)
        {
            candles.AddRange(part.Where(c => c.OpenTime >= from && c.OpenTime < to));
        }

        return CandleSeries.Create(candles.OrderBy(c => c.OpenTime).DistinctBy(c => c.OpenTime).ToList(), TimeSpan.FromMinutes(1));
    }

    private static readonly SemaphoreSlim Downloads = new(6);

    private static async Task<IReadOnlyList<Candle>> LoadFileAsync(string symbol, ArchiveFile month, ArchivePrice price, DateTime to)
    {
        var file = Path.Combine(Cache, $"{symbol}-{price}-{month.Start:yyyyMM}.csv.gz");
        if (File.Exists(file))
        {
            return Read(file);
        }

        IReadOnlyList<Candle>? candles;
        await Downloads.WaitAsync();
        try
        {
            candles = await Archive.GetCandlesAsync("Binance", symbol, month, price);
        }
        finally
        {
            Downloads.Release();
        }

        var complete = candles != null;
        if (candles == null)
        {
            // Month not published yet: its days.
            var days = new List<Candle>();
            for (var day = month.Start; day < month.End && day < to; day = day.AddDays(1))
            {
                await Downloads.WaitAsync();
                try
                {
                    days.AddRange(await Archive.GetCandlesAsync("Binance", symbol, ArchiveFile.Day(day), price) ?? []);
                }
                finally
                {
                    Downloads.Release();
                }
            }

            candles = days;
        }

        if (complete)
        {
            Directory.CreateDirectory(Cache);
            Write(file, candles);
        }

        return candles;
    }

    private static async Task<List<FundingPoint>> LoadFundingAsync(string symbol, DateTime from, DateTime to)
    {
        var points = new List<FundingPoint>();
        for (var month = ArchiveFile.Month(from).Start; month < to; month = month.AddMonths(1))
        {
            points.AddRange((await Archive.GetFundingAsync("Binance", symbol, month) ?? []).Where(p => p.Time >= from && p.Time < to));
        }

        return points;
    }

    private static void Write(string file, IReadOnlyList<Candle> candles)
    {
        using var stream = new GZipStream(File.Create(file), CompressionLevel.Fastest);
        using var writer = new StreamWriter(stream);
        foreach (var c in candles)
        {
            writer.WriteLine(string.Join(',', new DateTimeOffset(c.OpenTime).ToUnixTimeSeconds().ToString(Invariant), c.Open.ToString(Invariant), c.High.ToString(Invariant),
                c.Low.ToString(Invariant), c.Close.ToString(Invariant), c.Volume.ToString(Invariant)));
        }
    }

    private static List<Candle> Read(string file)
    {
        using var stream = new GZipStream(File.OpenRead(file), CompressionMode.Decompress);
        using var reader = new StreamReader(stream);
        var candles = new List<Candle>();
        while (reader.ReadLine() is { } line)
        {
            var p = line.Split(',');
            candles.Add(new Candle(DateTimeOffset.FromUnixTimeSeconds(long.Parse(p[0], Invariant)).UtcDateTime, decimal.Parse(p[1], Invariant), decimal.Parse(p[2], Invariant),
                decimal.Parse(p[3], Invariant), decimal.Parse(p[4], Invariant), decimal.Parse(p[5], Invariant)));
        }

        return candles;
    }
}
