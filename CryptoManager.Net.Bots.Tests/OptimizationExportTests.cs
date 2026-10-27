using System.Text;
using System.Text.Json;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Market;
using CryptoManager.Net.Bots.Optimization;
using CryptoManager.Net.Bots.Parameters;

namespace CryptoManager.Net.Bots.Tests;

public class OptimizationExportTests
{
    private static readonly BacktestSettings Settings = new() { FundingMode = FundingMode.Off };

    private static OptimizationJob Job(int budget = 40) => new()
    {
        Template = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"),
        Candles = BacktestData.Synthetic(3),
        Rules = TestData.BtcRules(),
        Settings = Settings,
        Objective = new OptimizationObjective(limits: new OptimizationLimits { MinCycles = 3 }),
        Budget = budget
    };

    /// <summary>Export rows the way the app builds them from its store - one per evaluation.</summary>
    private static List<OptimizationExportRow> Rows(OptimizationJob job, OptimizationResult result)
    {
        var exportJob = new OptimizationExportJob
        {
            Id = 7,
            Name = "BTCUSDT Long 10x · 3d · Test",
            Status = "Completed",
            CreatedAt = BacktestData.T0,
            Exchange = job.Template.Exchange,
            Symbol = job.Template.Symbol,
            DataSource = "Binance BTCUSDT (Archiv)",
            From = job.Candles.FirstOpenTime!.Value,
            To = job.Candles.LastOpenTime!.Value.AddMinutes(1),
            Direction = job.Template.Direction,
            Leverage = job.Template.Leverage,
            MarginMode = job.Template.MarginMode,
            InitialMargin = job.Template.InitialMargin,
            Goal = job.Objective.Goal,
            Limits = job.Objective.Limits,
            ObjectiveVersion = job.Objective.Version,
            EngineVersion = DcaEngine.EngineVersion,
            Budget = job.Budget,
            Seed = job.Seed,
            Strategy = "test",
            Settings = job.Settings
        };
        var segments = SuccessiveHalvingStrategy.Parts.ToDictionary(p => p, p => MarketSegment.Of(job, p));
        return result.Evaluations.Select(e => new OptimizationExportRow
        {
            Job = exportJob,
            EvaluationId = e.Id,
            Stage = e.Stage,
            Part = e.Part,
            From = segments[e.Part].From,
            To = segments[e.Part].To,
            Status = e.Status,
            Score = e.Score,
            Rank = result.Ranking.ToList().IndexOf(e) is var i and >= 0 ? i + 1 : null,
            OnParetoFront = result.ParetoFront.Contains(e),
            Reason = e.ExclusionReason,
            IssueCodes = e.IssueCodes,
            ConfigHash = e.ConfigHash,
            Config = e.Config,
            Vector = e.Vector.Indices,
            RunKey = e.RunKey,
            Metrics = e.Metrics,
            Segment = segments[e.Part],
            Duration = e.Duration
        }).ToList();
    }

    [Test]
    public void ImportingARowsConfiguration_GivesItsConfigHash_FromCsvAndJsonl()
    {
        var job = Job();
        var result = OptimizationRunner.Run(job);
        var rows = Rows(job, result);
        Assert.That(rows.Select(r => r.Stage).Distinct().Count(), Is.GreaterThan(1), "rows from several stages");

        // ',' (RFC 4180) and ';' (the list separator of e.g. a de-CH Windows, which the app passes).
        foreach (var separator in new[] { OptimizationExport.DefaultCsvSeparator, ';' })
        {
            var csv = ParseCsv(OptimizationExport.ToCsv(rows, separator), separator);
            var header = csv[0];
            Assert.That(header, Is.EqualTo(OptimizationExport.Columns.Select(c => c.Name).Append(OptimizationExport.ConfigJsonColumn)));
            Assert.That(csv, Has.Count.EqualTo(rows.Count + 1));
            var hashColumn = header.IndexOf("eval.configHash");
            var configColumn = header.IndexOf(OptimizationExport.ConfigJsonColumn);
            foreach (var line in csv.Skip(1))
            {
                Assert.That(line, Has.Count.EqualTo(header.Count), $"separator '{separator}'");
                Assert.That(DcaConfigSchema.ComputeHash(DcaConfigSchema.Deserialize(line[configColumn])), Is.EqualTo(line[hashColumn]));
            }
        }

        var jsonl = OptimizationExport.ToJsonl(rows).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.That(jsonl, Has.Length.EqualTo(rows.Count));
        foreach (var line in jsonl)
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var config = DcaConfigSchema.Deserialize(root.GetProperty("config").GetRawText());
            Assert.That(DcaConfigSchema.ComputeHash(config), Is.EqualTo(root.GetProperty("eval.configHash").GetString()));
            if (root.GetProperty("eval.status").GetString() != nameof(CandidateStatus.Invalid))
            {
                var metrics = BacktestResultSerializer.DeserializeMetrics(root.GetProperty("metrics").GetRawText());
                Assert.That(metrics.NetProfitPct, Is.EqualTo(root.GetProperty("m.netProfitPct").GetDecimal()));
            }
        }
    }

    [Test]
    public void Columns_CarryValuesUnitsAndMeanings()
    {
        var job = Job(24);
        var result = OptimizationRunner.Run(job);
        var best = Rows(job, result).Single(r => r.Rank == 1);
        var csv = ParseCsv(OptimizationExport.ToCsv([best]), OptimizationExport.DefaultCsvSeparator);
        var row = csv[0].Zip(csv[1]).ToDictionary(x => x.First, x => x.Second);

        Assert.That(row["eval.rank"], Is.EqualTo("1"));
        Assert.That(row["eval.part"], Is.EqualTo("1"));
        Assert.That(row["job.from"], Is.EqualTo("2026-01-01T00:00:00Z"));
        Assert.That(row["m.netProfitPct"], Is.EqualTo(best.Metrics!.NetProfitPct.ToString(System.Globalization.CultureInfo.InvariantCulture)), "decimal point, no rounding");
        Assert.That(row["p.averaging.count"], Is.EqualTo(best.Config.Averaging.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(row["p.stopLoss.pct"], Is.Empty, "stop loss off - its distance has no effect");
        Assert.That(row["seg.hold.netProfitPct"], Is.Not.Empty);

        using var schema = JsonDocument.Parse(OptimizationExport.SchemaJson(BacktestData.T0, "Job 7"));
        var columns = schema.RootElement.GetProperty("columns").EnumerateArray().ToList();
        Assert.That(columns.Select(c => c.GetProperty("name").GetString()), Is.EqualTo(csv[0]));
        Assert.That(columns.All(c => c.GetProperty("meaning").GetString()!.Length > 5), Is.True);
        Assert.That(columns.Single(c => c.GetProperty("name").GetString() == "m.maxDrawdownPct").GetProperty("unit").GetString(), Is.EqualTo("%"));
        Assert.That(JsonDocument.Parse(OptimizationExport.SchemaJson(BacktestData.T0, "Job 7", ';')).RootElement.GetProperty("csvSeparator").GetString(), Is.EqualTo(";"));
        Assert.Throws<ArgumentException>(() => OptimizationExport.ToCsv([best], '.'), "the decimal point can't separate");
    }

    /// <summary>RFC 4180 - quoted fields may hold separators, quotes and line breaks.</summary>
    private static List<List<string>> ParseCsv(string text, char separator)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    field.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == separator)
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (c == '\n')
            {
                row.Add(field.ToString().TrimEnd('\r'));
                field.Clear();
                rows.Add(row);
                row = [];
            }
            else
            {
                field.Append(c);
            }
        }

        return rows;
    }
}

public class OptimizationSupportTests
{
    [Test]
    public void EffectiveValues_ShowWhatTheConfigurationDoes_NullWithoutEffect()
    {
        var config = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT");
        var values = ParameterSpace.EffectiveValues(config).ToDictionary(v => v.Dimension.Path, v => v.Value);

        Assert.That(values.Keys, Is.EqualTo(ParameterSpace.SearchDimensions.Select(d => d.Path)));
        Assert.That(values["averaging.count"], Is.EqualTo((decimal)config.Averaging.Count));
        Assert.That(values[DcaParameterCatalog.BaseSharePath], Is.EqualTo(Math.Round(config.BaseOrder.Margin / config.InitialMargin * 100, 2)));
        Assert.That(values[DcaParameterCatalog.CoveragePath],
            Is.EqualTo(Math.Round(DcaLadder.CoveragePct(config.Averaging.StepPct, config.Averaging.StepMultiplier, config.Averaging.Count), 2)));
        Assert.That(values["stopLoss.enabled"], Is.EqualTo(false));
        Assert.That(values["stopLoss.pct"], Is.Null);
        Assert.That(values["takeProfit.trailingActivationPct"], Is.Null, "regular take profit");

        var noOrders = config with { Averaging = config.Averaging with { Count = 0 } };
        var without = ParameterSpace.EffectiveValues(noOrders).ToDictionary(v => v.Dimension.Path, v => v.Value);
        Assert.That(without[DcaParameterCatalog.CoveragePath], Is.Null);
        Assert.That(without["averaging.stepMultiplier"], Is.Null);
    }

    [Test]
    public void Changes_ListTheDimensionsThatDiffer()
    {
        var template = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT");
        var candidate = template with
        {
            Averaging = template.Averaging with { Count = template.Averaging.Count + 2 },
            StopLoss = template.StopLoss with { Enabled = true, Pct = 12m }
        };

        Assert.That(ParameterSpace.Changes(template, template), Is.Empty);
        var changes = ParameterSpace.Changes(template, candidate);
        Assert.That(changes.Select(c => c.Dimension.Path), Is.EqualTo(new[] { "averaging.count", DcaParameterCatalog.CoveragePath, "stopLoss.enabled", "stopLoss.pct" }),
            "more orders at the same step reach further");
        Assert.That(changes.Single(c => c.Dimension.Path == "stopLoss.pct").From, Is.Null);
        Assert.That(changes.Single(c => c.Dimension.Path == "stopLoss.pct").To, Is.EqualTo(12m));
    }

    [Test]
    public void MarketSegment_OfConstructedCandles()
    {
        // 3 hours: flat at 100, then a rise to 110 in the last candle; one funding of 0.01 %.
        var candles = new List<(decimal, decimal, decimal, decimal)>();
        for (var i = 0; i < 180; i++)
        {
            candles.Add(i < 179 ? (100m, 101m, 99m, 100m) : (100m, 112m, 99m, 110m));
        }

        var series = BacktestData.Candles([.. candles]);
        var segment = MarketSegment.Of(PeriodPart.Whole, series, [new FundingPoint(BacktestData.T0.AddHours(1), 0.0001m)], null);

        Assert.That(segment.From, Is.EqualTo(BacktestData.T0));
        Assert.That(segment.To, Is.EqualTo(BacktestData.T0.AddHours(3)));
        Assert.That(segment.TrendPct, Is.EqualTo(10m));
        Assert.That(segment.RangePct, Is.EqualTo(13m), "112 − 99 of 100");
        Assert.That(segment.FundingSumPct, Is.EqualTo(0.01m));
        // Hourly closes 100, 100, 110: log returns 0 and ln(1.1); sample std × √8760.
        var r = Math.Log(1.1);
        var expected = Math.Sqrt(2 * Math.Pow(r / 2, 2)) * Math.Sqrt(8760) * 100;
        Assert.That((double)segment.VolatilityPct, Is.EqualTo(expected).Within(0.01));

        Assert.That(MarketSegment.Of(PeriodPart.Whole, series, null, null).FundingSumPct, Is.Null, "no funding data");
    }

    [Test]
    public void MarketSegmentOfAJob_HoldsOnItsPart()
    {
        var job = new OptimizationJob
        {
            Template = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"),
            Candles = BacktestData.Synthetic(3),
            Rules = TestData.BtcRules(),
            Settings = new BacktestSettings { FundingMode = FundingMode.Off }
        };

        var third = MarketSegment.Of(job, new PeriodPart(1, 3));
        Assert.That(third.Candles, Is.EqualTo(1440));
        Assert.That(third.To, Is.EqualTo(BacktestData.T0.AddDays(1)));
        Assert.That(third.Hold!.Candles, Is.EqualTo(1440));
        Assert.That(new PeriodPart(1, 3).RangeOf(job.Candles), Is.EqualTo((BacktestData.T0, BacktestData.T0.AddDays(1))));
    }

    [Test]
    public void FullRunEquivalents_AndTheEstimate()
    {
        Assert.That(OptimizationEfforts.FullRunEquivalents(200), Is.EqualTo(137).Within(1e-9), "81 × ⅓ + 27 × ⅔ + 9 + 83 (PLAN §7)");
        Assert.That(OptimizationEfforts.All.Select(OptimizationEfforts.Budget), Is.EqualTo(new[] { 200, 1000, 3000 }));
        var (min, max) = OptimizationEfforts.EstimateDuration(1000, 365, 31);
        // O3 live: 173 s for 1 year "Gründlich" on 31 threads (16 in flight) - inside the range.
        Assert.That(min.TotalSeconds, Is.LessThan(173).And.GreaterThan(100));
        Assert.That(max.TotalMinutes, Is.InRange(8, 12));
        Assert.That(OptimizationEfforts.EstimateDuration(1000, 365, 64), Is.EqualTo((min, max)), "never more than a batch in flight");
        Assert.That(OptimizationEfforts.EstimateDuration(1000, 365, 8).Max, Is.EqualTo(max * 2));
    }

    [Test]
    public void TheProgressHandsOverEveryEvaluationOnce_InIdOrder()
    {
        var reported = new List<CandidateEvaluation>();
        var job = new OptimizationJob
        {
            Template = DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"),
            Candles = BacktestData.Synthetic(3),
            Rules = TestData.BtcRules(),
            Settings = new BacktestSettings { FundingMode = FundingMode.Off },
            Objective = new OptimizationObjective(limits: new OptimizationLimits { MinCycles = 3 }),
            Budget = 40
        };

        var result = OptimizationRunner.Run(job, new SyncProgress(p => reported.AddRange(p.NewEvaluations)));

        Assert.That(reported.Select(e => e.Id), Is.EqualTo(result.Evaluations.Select(e => e.Id)));
        Assert.That(result.Evaluations.Where(e => e.Metrics != null).All(e => e.Duration > TimeSpan.Zero), Is.True);
    }

    private sealed class SyncProgress(Action<OptimizationProgress> report) : IProgress<OptimizationProgress>
    {
        public void Report(OptimizationProgress value) => report(value);
    }
}
