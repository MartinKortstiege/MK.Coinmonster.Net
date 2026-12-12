using System.Globalization;
using System.Text;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Features;
using CryptoManager.Net.Bots.Gates;
using CryptoManager.Net.Bots.Market;
using Microsoft.Data.Sqlite;

namespace CryptoManager.Net.Bots.Indicators.Tests;

/// <summary>
/// Acceptance Y6 / DCA-21 (ARCHITEKTUR §7.4): BTCUSDT one year, percentage TP against the level TP (week/month VWAP,
/// POC day/week), with and without impulse trailing - on the archive data the app stored in its backtest.db (read only).
/// Writes the table to %TEMP%\abnahme-y6.md.
/// </summary>
[Explicit("Abnahme Y6: liest die backtest.db von CoinMonsterMaui.Net (BTCUSDT 1 Jahr)")]
public class AcceptanceY6Tests
{
    private static readonly DateTime From = new(2025, 11, 10, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = new(2026, 11, 10, 0, 0, 0, DateTimeKind.Utc);
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private static string Db => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CoinMonsterMaui.Net", "backtest.db");

    /// <summary>Binance BTCUSDT as stored by the app (MMR unknown: 1 %).</summary>
    private static readonly SymbolTradingRules Rules = new(TickSize: 0.1m, QtyStep: 0.001m, MinQty: 0.001m, MinNotional: 50m, MaxLeverage: null,
        MaintenanceMarginRate: null, MakerFeeRate: 0.0002m, TakerFeeRate: 0.0005m);

    [Test]
    public void LevelTakeProfit_AgainstPercentage_BtcUsdt_OneYear()
    {
        var preset = DcaPresetFactory.Create("MidTerm", 1000m, 2m, MarginMode.Cross, TradeDirection.Long, "BTCUSDT", "Binance");
        var template = preset with
        {
            StopLoss = new StopLossSettings { Enabled = true, Pct = 3m, Reference = StopLossReference.AveragePrice, AfterHit = AfterStopLossAction.NewCycle }
        };
        var impulse = new ImpulseTrailingSettings();
        var level = new LevelTakeProfitSettings();
        var variants = new (string Name, DcaBotConfig Config)[]
        {
            ("Prozent-TP", template),
            ("Prozent-TP + Impuls", template with { Dynamics = new DynamicsSettings { ImpulseTrailing = impulse } }),
            ("Level-TP, ohne Level kein Start", template with { Dynamics = new DynamicsSettings { LevelTakeProfit = level } }),
            ("Level-TP, ohne Level kein Start + Impuls", template with { Dynamics = new DynamicsSettings { LevelTakeProfit = level, ImpulseTrailing = impulse } }),
            ("Level-TP, ohne Level Prozent-TP", template with { Dynamics = new DynamicsSettings { LevelTakeProfit = level with { Fallback = LevelFallback.Percent } } }),
            ("Level-TP, ohne Level Prozent-TP + Impuls", template with
            {
                Dynamics = new DynamicsSettings { LevelTakeProfit = level with { Fallback = LevelFallback.Percent }, ImpulseTrailing = impulse }
            })
        };

        var features = LevelModel.Features(level.Families);
        var history = LoadCandles("Binance-Archiv", FeatureDefinition.HistoryStart(features, From), To);
        var start = history.IndexOf(From);
        var candles = history.Slice(start, history.Count - start);
        var marks = LoadCandles("Binance-Archiv-Mark", From, To);
        var funding = LoadFunding(From, To);
        var provider = new IndicatorMarketContextProvider(history, features, parallel: true);
        var settings = new BacktestSettings { LiquidationTrigger = LiquidationTrigger.MarkPrice };

        var report = new StringBuilder();
        report.AppendLine($"BTCUSDT {From:dd.MM.yyyy}–{To.AddDays(-1):dd.MM.yyyy}, {candles.Count} Kerzen, Mittelfristig 1000 USDT 2x Cross Long, " +
                          "SL 3 % vom aktuellen Durchschnitt, nach SL neuer Zyklus; Funding historisch, Liquidation Mark-Preis.");
        report.AppendLine();
        report.AppendLine("| Variante | Netto % | Max. DD % | Zyklen | gewonnen | SL | Liquidiert | RR zu klein (Episoden / Zeit) | Ø RR Start | Prozent-TP-Zyklen | Treffer je Familie | Impuls-Ritte |");
        report.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var (name, config) in variants)
        {
            var context = IndicatorGates.RequiredFeatures(config).Count > 0 ? provider.For(IndicatorGates.RequiredFeatures(config)) : null;
            var result = BacktestRunner.Run(config, candles, funding, Rules, settings, context, markPrices: marks);
            var m = result.Metrics;
            var rr = m.GateBlocks?.FirstOrDefault(g => g.Gate == "RR zu klein");
            var stops = result.Cycles.Count(c => c.Reason is CloseReason.StopLoss or CloseReason.TrailingStopLoss);
            var hits = m.LevelTakeProfits is { } list
                ? string.Join(", ", list.Select(h => $"{LevelModel.DisplayName(h.Family)} {h.Hits}/{h.Cycles}"))
                : "–";
            report.AppendLine($"| {name} | {F(m.NetProfitPct)} | {F(m.MaxDrawdownPct)} | {m.Cycles} | {m.CyclesWon} | {stops} | {(m.Liquidated ? "ja" : "nein")} | " +
                              $"{(rr == null ? "–" : $"{rr.Episodes} / {rr.BlockedTime.TotalDays:0.0} T")} | {(m.AverageStartRr is { } a ? F(a) : "–")} | " +
                              $"{m.PercentTakeProfitCycles?.ToString(Invariant) ?? "–"} | {hits} | {m.ImpulseRides?.ToString(Invariant) ?? "–"} |");
        }

        var path = Path.Combine(Path.GetTempPath(), "abnahme-y6.md");
        File.WriteAllText(path, report.ToString());
        TestContext.Progress.WriteLine(report.ToString());
        TestContext.Progress.WriteLine(path);
    }

    /// <summary>Acceptance Y7 / DCA-22: static against level TP + level SL + break-even, two ladders; to %TEMP%\abnahme-y7.md.</summary>
    [Test]
    public void LevelStopAndBreakEven_AgainstStatic_BtcUsdt_OneYear()
    {
        var levelTp = new LevelTakeProfitSettings();
        var levelSl = new LevelStopLossSettings();
        var features = LevelModel.Features(levelTp.Families.Concat(levelSl.Families));
        var history = LoadCandles("Binance-Archiv", FeatureDefinition.HistoryStart(features, From), To);
        var start = history.IndexOf(From);
        var candles = history.Slice(start, history.Count - start);
        var marks = LoadCandles("Binance-Archiv-Mark", From, To);
        var funding = LoadFunding(From, To);
        var provider = new IndicatorMarketContextProvider(history, features, parallel: true);
        var settings = new BacktestSettings { LiquidationTrigger = LiquidationTrigger.MarkPrice };

        var report = new StringBuilder();
        report.AppendLine($"BTCUSDT {From:dd.MM.yyyy}–{To.AddDays(-1):dd.MM.yyyy}, 1000 USDT 2x Cross Long, nach SL neuer Zyklus; Funding historisch, " +
                          "Liquidation Mark-Preis. Statisch: SL 3 % vom aktuellen Durchschnitt.");
        report.AppendLine();
        report.AppendLine("| Leiter | Variante | Netto % | Max. DD % | Zyklen | gewonnen | SL | Liquidiert | Start gesperrt | Ø RR Start | TP-Treffer | SL ausgestoppt | Einstand / Ausstiege darauf / Ergebnis |");
        report.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var presetKey in new[] { "MidTerm", "ShortTerm" })
        {
            var preset = DcaPresetFactory.Create(presetKey, 1000m, 2m, MarginMode.Cross, TradeDirection.Long, "BTCUSDT", "Binance");
            var template = preset with
            {
                StopLoss = new StopLossSettings { Enabled = true, Pct = 3m, Reference = StopLossReference.AveragePrice, AfterHit = AfterStopLossAction.NewCycle }
            };
            var variants = new (string Name, DcaBotConfig Config)[]
            {
                ("Statisch", template),
                ("Statisch ohne SL", preset),
                ("SL am Level + Einstand (Prozent-TP)", template with { Dynamics = new DynamicsSettings { LevelStopLoss = levelSl } }),
                ("TP am Level + SL am Level + Einstand", template with { Dynamics = new DynamicsSettings { LevelTakeProfit = levelTp, LevelStopLoss = levelSl } }),
                ("dieselbe + Impuls-Trailing", template with
                {
                    Dynamics = new DynamicsSettings { LevelTakeProfit = levelTp, LevelStopLoss = levelSl, ImpulseTrailing = new ImpulseTrailingSettings() }
                }),
                ("dieselbe, Einstand ab RR 1,5", template with
                {
                    Dynamics = new DynamicsSettings
                    {
                        LevelTakeProfit = levelTp, LevelStopLoss = levelSl with { BreakEven = levelSl.BreakEven with { TriggerRr = 1.5m } }
                    }
                })
            };

            foreach (var (name, config) in variants)
            {
                var required = IndicatorGates.RequiredFeatures(config);
                var result = BacktestRunner.Run(config, candles, funding, Rules, settings, required.Count > 0 ? provider.For(required) : null, markPrices: marks);
                var m = result.Metrics;
                var blocked = m.GateBlocks?.Where(g => g.Gate is "RR zu klein" or "Kein SL-Level").ToList() ?? [];
                var stops = result.Cycles.Count(c => c.Reason is CloseReason.StopLoss or CloseReason.TrailingStopLoss);
                report.AppendLine($"| {DcaPresetFactory.Get(presetKey).DisplayName} | {name} | {F(m.NetProfitPct)} | {F(m.MaxDrawdownPct)} | {m.Cycles} | {m.CyclesWon} | {stops} | " +
                                  $"{(m.Liquidated ? "ja" : "nein")} | {(blocked.Count == 0 ? "–" : string.Join(", ", blocked.Select(b => $"{b.Gate} {b.BlockedTime.TotalDays:0} T")))} | " +
                                  $"{(m.AverageStartRr is { } a ? F(a) : "–")} | {Hits(m.LevelTakeProfits)} | {Hits(m.StopLossLevels)} | " +
                                  $"{(m.BreakEvens is { } be ? $"{be} / {m.BreakEvenExits} / {F(m.BreakEvenExitPnl ?? 0)} USDT" : "–")} |");
            }
        }

        var path = Path.Combine(Path.GetTempPath(), "abnahme-y7.md");
        File.WriteAllText(path, report.ToString());
        TestContext.Progress.WriteLine(report.ToString());
        TestContext.Progress.WriteLine(path);

        static string Hits(IReadOnlyList<LevelHitStatistic>? list)
            => list is { Count: > 0 } ? string.Join(", ", list.Select(h => $"{LevelModel.DisplayName(h.Family)} {h.Hits}/{h.Cycles}")) : "–";
    }

    /// <summary>Acceptance Y8 / DCA-23: fixed ladder against the ladder to the level, Long and Short, two ladders; to %TEMP%\abnahme-y8.md.</summary>
    [Test]
    public void LadderToLevel_LongAndShort_BtcUsdt_OneYear()
    {
        var levelTp = new LevelTakeProfitSettings();
        var fixedSl = new LevelStopLossSettings();
        var toLevelSl = fixedSl with { Ladder = LevelLadder.ToLevel };
        var features = LevelModel.Features(levelTp.Families.Concat(fixedSl.Families));
        var history = LoadCandles("Binance-Archiv", FeatureDefinition.HistoryStart(features, From), To);
        var start = history.IndexOf(From);
        var candles = history.Slice(start, history.Count - start);
        var marks = LoadCandles("Binance-Archiv-Mark", From, To);
        var funding = LoadFunding(From, To);
        var provider = new IndicatorMarketContextProvider(history, features, parallel: true);
        var settings = new BacktestSettings { LiquidationTrigger = LiquidationTrigger.MarkPrice };

        var report = new StringBuilder();
        report.AppendLine($"BTCUSDT {From:dd.MM.yyyy}–{To.AddDays(-1):dd.MM.yyyy} ({F(candles.Close(0))} → {F(candles.Close(candles.Count - 1))}), 1000 USDT 2x Cross, " +
                          "nach SL neuer Zyklus; Funding historisch, Liquidation Mark-Preis. Statisch: SL 3 % vom aktuellen Durchschnitt. " +
                          "Level-SL mit Einstand ab RR 1, ohne Level kein Start.");
        report.AppendLine();
        report.AppendLine("| Richtung | Leiter | Variante | Netto % | Max. DD % | Zyklen | gewonnen | SL | Liquidiert | Start gesperrt | Ø RR Start | Leiter bis Level (Zyklen / Ø Abdeckung) | Einstand / Ausstiege / Ergebnis |");
        report.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var direction in new[] { TradeDirection.Long, TradeDirection.Short })
        {
            foreach (var presetKey in new[] { "MidTerm", "ShortTerm" })
            {
                var preset = DcaPresetFactory.Create(presetKey, 1000m, 2m, MarginMode.Cross, direction, "BTCUSDT", "Binance");
                var template = preset with
                {
                    StopLoss = new StopLossSettings { Enabled = true, Pct = 3m, Reference = StopLossReference.AveragePrice, AfterHit = AfterStopLossAction.NewCycle }
                };
                var variants = new (string Name, DcaBotConfig Config)[]
                {
                    ("Statisch", template),
                    ("SL am Level, Leiter fest (Prozent-TP)", template with { Dynamics = new DynamicsSettings { LevelStopLoss = fixedSl } }),
                    ("SL am Level, Leiter bis zum Level (Prozent-TP)", template with { Dynamics = new DynamicsSettings { LevelStopLoss = toLevelSl } }),
                    ("TP + SL am Level, Leiter fest", template with { Dynamics = new DynamicsSettings { LevelTakeProfit = levelTp, LevelStopLoss = fixedSl } }),
                    ("TP + SL am Level, Leiter bis zum Level", template with { Dynamics = new DynamicsSettings { LevelTakeProfit = levelTp, LevelStopLoss = toLevelSl } })
                };

                foreach (var (name, config) in variants)
                {
                    var required = IndicatorGates.RequiredFeatures(config);
                    var result = BacktestRunner.Run(config, candles, funding, Rules, settings, required.Count > 0 ? provider.For(required) : null, markPrices: marks);
                    var m = result.Metrics;
                    var blocked = m.GateBlocks?.Where(g => g.Gate is "RR zu klein" or "Kein SL-Level" or "Leiter passt nicht").ToList() ?? [];
                    var stops = result.Cycles.Count(c => c.Reason is CloseReason.StopLoss or CloseReason.TrailingStopLoss);
                    report.AppendLine($"| {direction} | {DcaPresetFactory.Get(presetKey).DisplayName} | {name} | {F(m.NetProfitPct)} | {F(m.MaxDrawdownPct)} | {m.Cycles} | " +
                                      $"{m.CyclesWon} | {stops} | {(m.Liquidated ? "ja" : "nein")} | " +
                                      $"{(blocked.Count == 0 ? "–" : string.Join(", ", blocked.Select(b => $"{b.Gate} {b.BlockedTime.TotalDays:0} T")))} | " +
                                      $"{(m.AverageStartRr is { } a ? F(a) : "–")} | " +
                                      $"{(m.LadderToLevelCycles is { } n ? $"{n} / {(m.AverageLadderCoveragePct is { } c ? F(c) + " %" : "–")}" : "–")} | " +
                                      $"{(m.BreakEvens is { } be ? $"{be} / {m.BreakEvenExits} / {F(m.BreakEvenExitPnl ?? 0)} USDT" : "–")} |");
                }
            }
        }

        var path = Path.Combine(Path.GetTempPath(), "abnahme-y8.md");
        File.WriteAllText(path, report.ToString());
        TestContext.Progress.WriteLine(report.ToString());
        TestContext.Progress.WriteLine(path);
    }

    /// <summary>Acceptance Y9 / DCA-24: start at once against start after a retest at the week VWAP, Long and Short; to %TEMP%\abnahme-y9.md.</summary>
    [Test]
    public void LevelRetest_AgainstImmediateStart_BtcUsdt_OneYear()
    {
        var retest = new LevelRetestSettings();
        var levelTp = new LevelTakeProfitSettings();
        var levelSl = new LevelStopLossSettings { Ladder = LevelLadder.ToLevel };
        var features = LevelModel.Features(levelTp.Families.Concat(levelSl.Families).Concat(retest.Families));
        var history = LoadCandles("Binance-Archiv", FeatureDefinition.HistoryStart(features, From), To);
        var start = history.IndexOf(From);
        var candles = history.Slice(start, history.Count - start);
        var marks = LoadCandles("Binance-Archiv-Mark", From, To);
        var funding = LoadFunding(From, To);
        var provider = new IndicatorMarketContextProvider(history, features, parallel: true);
        var settings = new BacktestSettings { LiquidationTrigger = LiquidationTrigger.MarkPrice };

        var report = new StringBuilder();
        report.AppendLine($"BTCUSDT {From:dd.MM.yyyy}–{To.AddDays(-1):dd.MM.yyyy}, Mittelfristig 1000 USDT 2x Cross, SL 3 % vom aktuellen Durchschnitt, " +
                          "nach SL neuer Zyklus; Funding historisch, Liquidation Mark-Preis. Retest am Wochen-VWAP, 240 Kerzen, Toleranz 0,1 %.");
        report.AppendLine();
        report.AppendLine("| Richtung | Variante | Netto % | Max. DD % | Zyklen | gewonnen | SL | Liquidiert | Start gesperrt | Retest-Zyklen (gewonnen) |");
        report.AppendLine("|---|---|---|---|---|---|---|---|---|---|");
        foreach (var direction in new[] { TradeDirection.Long, TradeDirection.Short })
        {
            var preset = DcaPresetFactory.Create("MidTerm", 1000m, 2m, MarginMode.Cross, direction, "BTCUSDT", "Binance");
            var template = preset with
            {
                StopLoss = new StopLossSettings { Enabled = true, Pct = 3m, Reference = StopLossReference.AveragePrice, AfterHit = AfterStopLossAction.NewCycle }
            };
            var variants = new (string Name, DcaBotConfig Config)[]
            {
                ("Einstieg sofort (statisch)", template),
                ("Retest am Wochen-VWAP", template with { Dynamics = new DynamicsSettings { LevelRetest = retest } }),
                ("Retest, nur impulsiver Durchbruch (1 % in 15 min)", template with { Dynamics = new DynamicsSettings { LevelRetest = retest with { ImpulsePct = 1m } } }),
                ("TP + SL am Level, Leiter bis zum Level", template with { Dynamics = new DynamicsSettings { LevelTakeProfit = levelTp, LevelStopLoss = levelSl } }),
                ("dieselbe + Retest", template with { Dynamics = new DynamicsSettings { LevelTakeProfit = levelTp, LevelStopLoss = levelSl, LevelRetest = retest } })
            };

            foreach (var (name, config) in variants)
            {
                var required = IndicatorGates.RequiredFeatures(config);
                var result = BacktestRunner.Run(config, candles, funding, Rules, settings, required.Count > 0 ? provider.For(required) : null, markPrices: marks);
                var m = result.Metrics;
                var blocked = m.GateBlocks?.Where(g => g.Gate is "Kein Retest" or "RR zu klein" or "Kein SL-Level" or "Leiter passt nicht").ToList() ?? [];
                var stops = result.Cycles.Count(c => c.Reason is CloseReason.StopLoss or CloseReason.TrailingStopLoss);
                var retests = m.LevelRetests is { } list ? string.Join(", ", list.Select(r => $"{r.Cycles} ({r.Hits})")) : "–";
                report.AppendLine($"| {direction} | {name} | {F(m.NetProfitPct)} | {F(m.MaxDrawdownPct)} | {m.Cycles} | {m.CyclesWon} | {stops} | {(m.Liquidated ? "ja" : "nein")} | " +
                                  $"{(blocked.Count == 0 ? "–" : string.Join(", ", blocked.Select(b => $"{b.Gate} {b.BlockedTime.TotalDays:0} T")))} | {retests} |");
            }
        }

        var path = Path.Combine(Path.GetTempPath(), "abnahme-y9.md");
        File.WriteAllText(path, report.ToString());
        TestContext.Progress.WriteLine(report.ToString());
        TestContext.Progress.WriteLine(path);
    }

    private static string F(decimal value) => value.ToString("0.00", Invariant);

    private static CandleSeries LoadCandles(string exchange, DateTime from, DateTime to)
    {
        using var connection = Open();
        var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT OpenTime, Open, High, Low, Close, Volume FROM PerpCandles WHERE Exchange = $e AND Symbol = 'BTCUSDT' AND IntervalSec = 60 " +
                          "AND OpenTime >= $from AND OpenTime < $to ORDER BY OpenTime";
        cmd.Parameters.AddWithValue("$e", exchange);
        cmd.Parameters.AddWithValue("$from", new DateTimeOffset(from).ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("$to", new DateTimeOffset(to).ToUnixTimeSeconds());
        var candles = new List<Candle>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            candles.Add(new Candle(DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(0)).UtcDateTime, D(reader, 1), D(reader, 2), D(reader, 3), D(reader, 4), D(reader, 5)));
        }

        return CandleSeries.Create(candles, TimeSpan.FromMinutes(1));
    }

    private static List<FundingPoint> LoadFunding(DateTime from, DateTime to)
    {
        using var connection = Open();
        var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Time, Rate FROM FundingRates WHERE Exchange = 'Binance-Archiv' AND Symbol = 'BTCUSDT' AND Time >= $from AND Time < $to ORDER BY Time";
        cmd.Parameters.AddWithValue("$from", new DateTimeOffset(from).ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("$to", new DateTimeOffset(to).ToUnixTimeSeconds());
        var points = new List<FundingPoint>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            points.Add(new FundingPoint(DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(0)).UtcDateTime, D(reader, 1)));
        }

        return points;
    }

    private static SqliteConnection Open()
    {
        var connection = new SqliteConnection($"Data Source={Db};Mode=ReadOnly");
        connection.Open();
        return connection;
    }

    private static decimal D(SqliteDataReader reader, int column) => decimal.Parse(reader.GetString(column), NumberStyles.Float, Invariant);
}
