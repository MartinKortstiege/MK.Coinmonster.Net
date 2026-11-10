using System.Globalization;
using System.Text.Json;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Optimization;
using Microsoft.Data.Sqlite;

namespace CoinMonsterMaui.Net.Data
{
    public enum OptimizationJobStatus
    {
        Running,
        Completed,
        Cancelled,

        /// <summary>The app ended while it ran.</summary>
        Interrupted,
        Failed
    }

    /// <summary>A stored optimization job (PLAN_Bot-Optimierer.md §8 "OptimizationJobs") - everything needed to
    /// reproduce it: template, data source and range, assumptions, rules, objective, budget, strategy and seed.</summary>
    /// <param name="From">Start of the data range the job ran on (the archive's candles), inclusive.</param>
    /// <param name="To">End, exclusive - passing From/To to a backtest reads the same candles again.</param>
    public sealed record StoredOptimizationJob(
        long Id,
        string Name,
        DcaBotConfig Template,
        string DataExchange,
        string DataSymbol,
        DateTime From,
        DateTime To,
        int Candles,
        BacktestSettings Settings,
        SymbolTradingRules Rules,
        OptimizationGoal Goal,
        OptimizationLimits Limits,
        string ObjectiveVersion,
        OptimizationEffort Effort,
        int Budget,
        string Strategy,
        ulong Seed,
        int Threads,
        string EngineVersion,
        string DataFingerprint,
        OptimizationJobStatus Status,
        int Runs,
        int Evaluations,
        decimal? BestScore,
        string? Error,
        IReadOnlyList<string> Notices,
        long DurationMs,
        DateTime CreatedAt,
        DateTime? FinishedAt)
    {
        /// <summary>O4: the robustness checks; null for jobs without them (all jobs before schema 3).</summary>
        public RobustnessSettings? Robustness { get; init; }

        /// <summary>The part the search optimized on - the whole period, or with walk-forward its training sections.</summary>
        public PeriodPart MainPart { get; init; } = PeriodPart.Whole;

        public WalkForwardPlan Plan => WalkForwardPlan.For(Robustness);
    }

    /// <summary>A candidate of a job with its evaluation on the optimization part (the ranking).</summary>
    /// <param name="Score">Its score on the optimization part (column WholeScore - the whole period before O4).</param>
    /// <param name="Metrics">Of the optimization part; null if it never got there.</param>
    /// <param name="BacktestRunId">The full backtest stored for it ("Als Backtest speichern", "Vergleichen").</param>
    public sealed record StoredOptimizationCandidate(
        long Id,
        long JobId,
        int? Rank,
        decimal? Score,
        bool IsPareto,
        DcaBotConfig Config,
        string ConfigHash,
        BacktestMetrics? Metrics,
        CandidateStatus Status,
        string? Reason,
        IReadOnlyList<string> IssueCodes,
        long? BacktestRunId)
    {
        /// <summary>Candidates of the ranking with exactly these figures, this one included - they differ only in settings
        /// that never acted in the period (e.g. a pump/dump protection that never triggered).</summary>
        public int Equivalents { get; init; } = 1;

        /// <summary>O4: its checks if it was a finalist.</summary>
        public FinalistSummary? Finalist { get; init; }

        /// <summary>O4: its run on the walk-forward test section.</summary>
        public BacktestMetrics? TestMetrics { get; init; }

        /// <summary>The job's template itself - the panel's setting at the start, evaluated exactly (stage Template).</summary>
        public bool IsTemplate { get; init; }

        /// <summary>Why its evaluation on the optimization part was excluded or invalid (then <see cref="Score"/> is null).</summary>
        public string? ExclusionReason { get; init; }

        /// <summary>Its score on the walk-forward test section - a finalist's (also in <see cref="Finalist"/>) or the template's.</summary>
        public decimal? TestScore { get; init; }

        /// <summary>Why its run on the test section is beyond the limits; null when it passed or there was none.</summary>
        public string? TestExclusionReason { get; init; }

        /// <summary>DCA-19: it is the static twin of a dynamic finalist or of the dynamic template (stage StaticTwin).</summary>
        public bool IsTwin { get; init; }

        /// <summary>DCA-19: its static twin's figures - for a dynamic ranked finalist and a dynamic template.</summary>
        public StaticTwinSummary? Twin { get; init; }

        /// <summary>At least one dynamics block acts (DCA-16).</summary>
        public bool IsDynamic => DcaDynamics.IsDynamic(Config);

        /// <summary>DCA-19 "Dynamik-Vorteil": what the comparison measures for the candidate itself - its test section with
        /// walk-forward (the "Prüfwert"), else its optimization part, like its twin's <see cref="StaticTwinSummary.Value"/>.</summary>
        public (decimal? Value, BacktestMetrics? Metrics) Compared(bool walkForward)
            => walkForward ? (Finalist?.TestScore ?? TestScore, TestMetrics) : (Score, Metrics);
    }

    /// <summary>One point of the profit/drawdown scatter (O4): a candidate's figures on the optimization part.</summary>
    public sealed record OptimizationScatterPoint(long CandidateId, double NetProfitPct, double MaxDrawdownPct, bool IsPareto, int? Rank, bool IsFinalist)
    {
        public bool IsTemplate { get; init; }
    }

    /// <summary>The candidates of a job with one number of averaging orders ("Beste je MO-Anzahl").</summary>
    /// <param name="Candidates">Configurations tried with that number, in any stage.</param>
    /// <param name="Scored">Of them scored on the optimization part.</param>
    /// <param name="Excluded">Of them excluded by their last evaluation (limits, liquidation, too few cycles).</param>
    /// <param name="Best">The best of them: a ranked finalist if there is one, else the best search score on the optimization
    /// part; null if none was scored.</param>
    public sealed record OptimizationCountSummary(int AveragingCount, int Candidates, int Scored, int Excluded, StoredOptimizationCandidate? Best);

    /// <summary>The candidates of a job of one variant ("Statisch gegen Dynamisch", DCA-19).</summary>
    /// <param name="Variant"><see cref="DcaDynamics.StaticVariant"/> or <see cref="DcaDynamics.DynamicVariant"/>.</param>
    /// <param name="Best">A ranked finalist of that variant if there is one, else the best score of the search on the
    /// optimization part (not the template's own run); null if none was scored.</param>
    public sealed record OptimizationVariantSummary(string Variant, int Candidates, int Scored, StoredOptimizationCandidate? Best);

    public sealed partial class BotStore
    {
        /// <summary>
        /// Schema 2 (O3, PLAN §8): every evaluation of a job is kept, also excluded, invalid and early aborted ones -
        /// they show which regions of the search space are bad. A candidate is one configuration of a job; its
        /// evaluations are the parts of the period it ran on. The market features of a part (incl. "hold") are the
        /// same for all candidates of a job and live in OptimizationSegments.
        /// </summary>
        private const string OptimizationSchemaSql =
            "CREATE TABLE IF NOT EXISTS OptimizationJobs (Id INTEGER PRIMARY KEY AUTOINCREMENT, Name TEXT NOT NULL, Exchange TEXT NOT NULL, " +
            "  Symbol TEXT NOT NULL, Direction TEXT NOT NULL, TemplateJson TEXT NOT NULL, TemplateHash TEXT NOT NULL, SchemaVersion INTEGER NOT NULL, " +
            "  DataExchange TEXT NOT NULL, DataSymbol TEXT NOT NULL, FromTime INTEGER NOT NULL, ToTime INTEGER NOT NULL, Candles INTEGER NOT NULL, " +
            "  SettingsJson TEXT NOT NULL, RulesJson TEXT NOT NULL, SearchSpaceJson TEXT NOT NULL, Goal TEXT NOT NULL, LimitsJson TEXT NOT NULL, " +
            "  ObjectiveVersion TEXT NOT NULL, Effort TEXT NOT NULL, Budget INTEGER NOT NULL, Strategy TEXT NOT NULL, Seed TEXT NOT NULL, " +
            "  BatchSize INTEGER NOT NULL, Threads INTEGER NOT NULL, EngineVersion TEXT NOT NULL, ScorerVersion TEXT NOT NULL, DataFingerprint TEXT NOT NULL, " +
            "  Status TEXT NOT NULL, Runs INTEGER NOT NULL DEFAULT 0, Evaluations INTEGER NOT NULL DEFAULT 0, BestScore TEXT NULL, Error TEXT NULL, " +
            "  NoticesJson TEXT NOT NULL, DurationMs INTEGER NOT NULL DEFAULT 0, CreatedAt INTEGER NOT NULL, FinishedAt INTEGER NULL);" +
            "CREATE TABLE IF NOT EXISTS OptimizationCandidates (Id INTEGER PRIMARY KEY AUTOINCREMENT, JobId INTEGER NOT NULL, ConfigHash TEXT NOT NULL, " +
            "  ConfigJson TEXT NOT NULL, VectorJson TEXT NOT NULL, ParametersJson TEXT NOT NULL, Status TEXT NOT NULL, Reason TEXT NULL, " +
            "  IssueCodes TEXT NOT NULL, LastPart TEXT NOT NULL, WholeScore TEXT NULL, WholeEvaluationId INTEGER NULL, Rank INTEGER NULL, " +
            "  IsPareto INTEGER NOT NULL DEFAULT 0, BacktestRunId INTEGER NULL, UNIQUE (JobId, ConfigHash));" +
            "CREATE TABLE IF NOT EXISTS OptimizationEvaluations (Id INTEGER PRIMARY KEY AUTOINCREMENT, JobId INTEGER NOT NULL, CandidateId INTEGER NOT NULL, " +
            "  EvaluationId INTEGER NOT NULL, Stage TEXT NOT NULL, Part TEXT NOT NULL, FromTime INTEGER NOT NULL, ToTime INTEGER NOT NULL, " +
            "  RunKey TEXT NOT NULL, Status TEXT NOT NULL, Score TEXT NULL, Reason TEXT NULL, EndReason TEXT NULL, MetricsJson TEXT NULL, " +
            "  DurationMs INTEGER NOT NULL, UNIQUE (JobId, EvaluationId));" +
            "CREATE INDEX IF NOT EXISTS IX_OptimizationEvaluations_Candidate ON OptimizationEvaluations (CandidateId);" +
            "CREATE TABLE IF NOT EXISTS OptimizationSegments (Id INTEGER PRIMARY KEY AUTOINCREMENT, JobId INTEGER NOT NULL, Part TEXT NOT NULL, " +
            "  FromTime INTEGER NOT NULL, ToTime INTEGER NOT NULL, Candles INTEGER NOT NULL, TrendPct TEXT NOT NULL, VolatilityPct TEXT NOT NULL, " +
            "  RangePct TEXT NOT NULL, FundingSumPct TEXT NULL, HoldMetricsJson TEXT NULL, UNIQUE (JobId, Part));";

        /// <summary>
        /// Schema 3 (O4): the job's robustness settings and optimization part ("WholeScore"/"WholeEvaluationId" of a
        /// candidate now mean that part - the whole period without walk-forward, as before), and per finalist the
        /// results of its checks. Its walk-forward, test, staggered-start and neighbour evaluations are ordinary rows of
        /// OptimizationEvaluations (stage and part tell them apart).
        /// </summary>
        private const string OptimizationRobustnessSchemaSql =
            "ALTER TABLE OptimizationJobs ADD COLUMN RobustnessJson TEXT NULL;" +
            "ALTER TABLE OptimizationJobs ADD COLUMN MainPart TEXT NOT NULL DEFAULT '1';" +
            "ALTER TABLE OptimizationCandidates ADD COLUMN IsFinalist INTEGER NOT NULL DEFAULT 0;" +
            "ALTER TABLE OptimizationCandidates ADD COLUMN OptimizationScore TEXT NULL;" +
            "ALTER TABLE OptimizationCandidates ADD COLUMN TestScore TEXT NULL;" +
            "ALTER TABLE OptimizationCandidates ADD COLUMN TestEvaluationId INTEGER NULL;" +
            "ALTER TABLE OptimizationCandidates ADD COLUMN WorstStartScore TEXT NULL;" +
            "ALTER TABLE OptimizationCandidates ADD COLUMN NeighborScore TEXT NULL;" +
            "ALTER TABLE OptimizationCandidates ADD COLUMN Neighbors INTEGER NULL;" +
            "ALTER TABLE OptimizationCandidates ADD COLUMN RobustReason TEXT NULL;";

        /// <summary>
        /// Schema 4: the candidate that is the job's template (<see cref="OptimizationStage.Template"/>, marked as its
        /// evaluations are stored). Its WholeEvaluationId points at its evaluation on the optimization part also when that
        /// was excluded, TestScore/TestEvaluationId at its test section run - without it being a finalist.
        /// </summary>
        private const string OptimizationTemplateSchemaSql =
            "ALTER TABLE OptimizationCandidates ADD COLUMN IsTemplate INTEGER NOT NULL DEFAULT 0;";

        /// <summary>
        /// Schema 6 (DCA-19): a candidate's variant and acting dynamics blocks (filter, card "Statisch gegen Dynamisch",
        /// export), whether it is a static twin, and on a dynamic finalist or template its twin's figures
        /// (<see cref="StaticTwinSummary"/>). The twin's own evaluations are ordinary rows (stage StaticTwin) - or, from the
        /// cache, an equal candidate's (TwinConfigHash finds it).
        /// </summary>
        private const string OptimizationVariantSchemaSql =
            "ALTER TABLE OptimizationCandidates ADD COLUMN Variant TEXT NOT NULL DEFAULT 'static';" +
            "ALTER TABLE OptimizationCandidates ADD COLUMN Dynamics TEXT NOT NULL DEFAULT '';" +
            "ALTER TABLE OptimizationCandidates ADD COLUMN IsTwin INTEGER NOT NULL DEFAULT 0;" +
            "ALTER TABLE OptimizationCandidates ADD COLUMN TwinValue TEXT NULL;" +
            "ALTER TABLE OptimizationCandidates ADD COLUMN TwinWorstStartScore TEXT NULL;" +
            "ALTER TABLE OptimizationCandidates ADD COLUMN TwinNetProfitPct TEXT NULL;" +
            "ALTER TABLE OptimizationCandidates ADD COLUMN TwinMaxDrawdownPct TEXT NULL;" +
            "ALTER TABLE OptimizationCandidates ADD COLUMN TwinReason TEXT NULL;" +
            "ALTER TABLE OptimizationCandidates ADD COLUMN TwinConfigHash TEXT NULL;";

        private static JsonSerializerOptions Json => DcaConfigSchema.SerializerOptions;

        /// <summary>Creates the job row (status Running) with everything needed to reproduce it.</summary>
        public Task<long> InsertOptimizationJobAsync(string name, OptimizationJob job, OptimizationEffort effort, string strategy, string dataExchange,
            string dataSymbol, DateTime from, DateTime to, string dataFingerprint, IReadOnlyList<string> notices) => Task.Run(async () =>
        {
            var template = job.Template;
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText =
                "INSERT INTO OptimizationJobs (Name, Exchange, Symbol, Direction, TemplateJson, TemplateHash, SchemaVersion, DataExchange, DataSymbol, " +
                "  FromTime, ToTime, Candles, SettingsJson, RulesJson, SearchSpaceJson, Goal, LimitsJson, ObjectiveVersion, Effort, Budget, Strategy, Seed, " +
                "  BatchSize, Threads, EngineVersion, ScorerVersion, DataFingerprint, Status, NoticesJson, CreatedAt, RobustnessJson, MainPart) " +
                "VALUES ($name, $exchange, $symbol, $direction, $template, $hash, $schema, $dataExchange, $dataSymbol, $from, $to, $candles, $settings, " +
                "  $rules, $space, $goal, $limits, $objective, $effort, $budget, $strategy, $seed, $batch, $threads, $engine, $scorer, $fingerprint, " +
                "  $status, $notices, $now, $robustness, $mainPart); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$name", name);
            cmd.Parameters.AddWithValue("$exchange", template.Exchange);
            cmd.Parameters.AddWithValue("$symbol", template.Symbol);
            cmd.Parameters.AddWithValue("$direction", template.Direction.ToString());
            cmd.Parameters.AddWithValue("$template", DcaConfigSchema.ToCanonicalJson(template));
            cmd.Parameters.AddWithValue("$hash", DcaConfigSchema.ComputeHash(template));
            cmd.Parameters.AddWithValue("$schema", template.SchemaVersion);
            cmd.Parameters.AddWithValue("$dataExchange", dataExchange);
            cmd.Parameters.AddWithValue("$dataSymbol", dataSymbol);
            cmd.Parameters.AddWithValue("$from", ToUnix(from));
            cmd.Parameters.AddWithValue("$to", ToUnix(to));
            cmd.Parameters.AddWithValue("$candles", job.Candles.Count);
            cmd.Parameters.AddWithValue("$settings", BacktestResultSerializer.SerializeSettings(job.Settings));
            cmd.Parameters.AddWithValue("$rules", JsonSerializer.Serialize(job.Rules, Json));
            cmd.Parameters.AddWithValue("$space", JsonSerializer.Serialize(ParameterSpace.DimensionsOf(template).Select(d => new { d.Path, d.Values }), Json));
            cmd.Parameters.AddWithValue("$goal", job.Objective.Goal.ToString());
            cmd.Parameters.AddWithValue("$limits", JsonSerializer.Serialize(job.Objective.Limits, Json));
            cmd.Parameters.AddWithValue("$objective", job.ScoringVersion);
            cmd.Parameters.AddWithValue("$robustness", job.Robustness == null ? DBNull.Value : JsonSerializer.Serialize(job.Robustness, Json));
            cmd.Parameters.AddWithValue("$mainPart", job.Plan.Main.ToString());
            cmd.Parameters.AddWithValue("$effort", effort.ToString());
            cmd.Parameters.AddWithValue("$budget", job.Budget);
            cmd.Parameters.AddWithValue("$strategy", strategy);
            cmd.Parameters.AddWithValue("$seed", job.Seed.ToString(CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$batch", job.BatchSize);
            cmd.Parameters.AddWithValue("$threads", job.MaxDegreeOfParallelism);
            cmd.Parameters.AddWithValue("$engine", DcaEngine.EngineVersion);
            cmd.Parameters.AddWithValue("$scorer", DefaultBacktestScorer.Instance.Version);
            cmd.Parameters.AddWithValue("$fingerprint", dataFingerprint);
            cmd.Parameters.AddWithValue("$status", nameof(OptimizationJobStatus.Running));
            cmd.Parameters.AddWithValue("$notices", JsonSerializer.Serialize(notices, Json));
            cmd.Parameters.AddWithValue("$now", ToUnix(DateTime.UtcNow));
            return (long)(await cmd.ExecuteScalarAsync())!;
        });

        public Task InsertOptimizationSegmentsAsync(long jobId, IReadOnlyList<MarketSegment> segments) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            using var transaction = connection.BeginTransaction();
            var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText =
                "INSERT OR REPLACE INTO OptimizationSegments (JobId, Part, FromTime, ToTime, Candles, TrendPct, VolatilityPct, RangePct, FundingSumPct, HoldMetricsJson) " +
                "VALUES ($job, $part, $from, $to, $candles, $trend, $volatility, $range, $funding, $hold)";
            foreach (var segment in segments)
            {
                cmd.Parameters.Clear();
                cmd.Parameters.AddWithValue("$job", jobId);
                cmd.Parameters.AddWithValue("$part", segment.Part.ToString());
                cmd.Parameters.AddWithValue("$from", ToUnix(segment.From));
                cmd.Parameters.AddWithValue("$to", ToUnix(segment.To));
                cmd.Parameters.AddWithValue("$candles", segment.Candles);
                cmd.Parameters.AddWithValue("$trend", Text(segment.TrendPct));
                cmd.Parameters.AddWithValue("$volatility", Text(segment.VolatilityPct));
                cmd.Parameters.AddWithValue("$range", Text(segment.RangePct));
                cmd.Parameters.AddWithValue("$funding", NullableText(segment.FundingSumPct));
                cmd.Parameters.AddWithValue("$hold", segment.Hold == null ? DBNull.Value : BacktestResultSerializer.SerializeMetrics(segment.Hold));
                await cmd.ExecuteNonQueryAsync();
            }

            transaction.Commit();
        });

        /// <summary>
        /// One batch of the optimizer in ONE transaction (O3: storing must not slow the job down): its candidates
        /// (created on their first evaluation, their latest status and their score on the optimization part kept
        /// current) and every evaluation with all metrics and its [From, To).
        /// </summary>
        /// <param name="mainPart">The job's optimization part (<see cref="WalkForwardPlan.Main"/>).</param>
        public Task InsertOptimizationBatchAsync(long jobId, IReadOnlyList<CandidateEvaluation> evaluations, PeriodPart mainPart)
            => Task.Run(async () =>
            {
                if (evaluations.Count == 0)
                {
                    return;
                }

                using var connection = await OpenConnectionAsync();
                using var transaction = connection.BeginTransaction();
                var candidate = connection.CreateCommand();
                candidate.Transaction = transaction;
                candidate.CommandText =
                    "INSERT INTO OptimizationCandidates (JobId, ConfigHash, ConfigJson, VectorJson, ParametersJson, Status, Reason, IssueCodes, LastPart, " +
                    "  WholeScore, WholeEvaluationId, IsTemplate, TestScore, TestEvaluationId, Variant, Dynamics, IsTwin) " +
                    "VALUES ($job, $hash, $config, $vector, $parameters, $status, $reason, $issues, $part, $wholeScore, $wholeId, $template, $testScore, $testId, " +
                    "  $variant, $dynamics, $twin) " +
                    "ON CONFLICT (JobId, ConfigHash) DO UPDATE SET Status = excluded.Status, Reason = excluded.Reason, LastPart = excluded.LastPart, " +
                    "  WholeScore = COALESCE(excluded.WholeScore, WholeScore), WholeEvaluationId = COALESCE(excluded.WholeEvaluationId, WholeEvaluationId), " +
                    "  IsTemplate = MAX(IsTemplate, excluded.IsTemplate), TestScore = COALESCE(excluded.TestScore, TestScore), " +
                    "  TestEvaluationId = COALESCE(excluded.TestEvaluationId, TestEvaluationId), IsTwin = MAX(IsTwin, excluded.IsTwin) " +
                    "RETURNING Id";
                var evaluation = connection.CreateCommand();
                evaluation.Transaction = transaction;
                evaluation.CommandText =
                    "INSERT OR IGNORE INTO OptimizationEvaluations (JobId, CandidateId, EvaluationId, Stage, Part, FromTime, ToTime, RunKey, Status, Score, " +
                    "  Reason, EndReason, MetricsJson, DurationMs) VALUES ($job, $candidate, $id, $stage, $part, $from, $to, $key, $status, $score, $reason, " +
                    "  $end, $metrics, $duration)";

                foreach (var e in evaluations)
                {
                    var whole = e.Part == mainPart && e.Status == CandidateStatus.Evaluated;
                    // The template's own runs: its evaluation on the optimization part counts whatever its status (the
                    // comparison shows why it was excluded), the other one is its test section run.
                    var template = e.Stage == OptimizationStage.Template;
                    var templateTest = template && e.Part != mainPart;
                    // A twin's run on the optimization part counts whatever its status, like the template's ("Vergleichen").
                    var twinMain = e.Stage == OptimizationStage.StaticTwin && e.Part == mainPart;
                    candidate.Parameters.Clear();
                    candidate.Parameters.AddWithValue("$job", jobId);
                    candidate.Parameters.AddWithValue("$hash", e.ConfigHash);
                    candidate.Parameters.AddWithValue("$config", DcaConfigSchema.ToCanonicalJson(e.Config));
                    candidate.Parameters.AddWithValue("$vector", JsonSerializer.Serialize(e.Vector.Indices, Json));
                    candidate.Parameters.AddWithValue("$parameters", JsonSerializer.Serialize(
                        ParameterSpace.EffectiveValues(e.Config).ToDictionary(v => v.Dimension.Path, v => v.Value), Json));
                    candidate.Parameters.AddWithValue("$status", e.Status.ToString());
                    candidate.Parameters.AddWithValue("$reason", (object?)e.ExclusionReason ?? DBNull.Value);
                    candidate.Parameters.AddWithValue("$issues", string.Join(' ', e.IssueCodes));
                    candidate.Parameters.AddWithValue("$part", e.Part.ToString());
                    candidate.Parameters.AddWithValue("$wholeScore", whole ? NullableText(e.Score) : DBNull.Value);
                    candidate.Parameters.AddWithValue("$wholeId", whole || (template && !templateTest) || twinMain ? e.Id : DBNull.Value);
                    candidate.Parameters.AddWithValue("$template", template ? 1 : 0);
                    candidate.Parameters.AddWithValue("$testScore", templateTest ? NullableText(e.Score) : DBNull.Value);
                    candidate.Parameters.AddWithValue("$testId", templateTest ? e.Id : DBNull.Value);
                    candidate.Parameters.AddWithValue("$variant", DcaDynamics.Variant(e.Config));
                    candidate.Parameters.AddWithValue("$dynamics", DcaDynamics.ActiveKeys(e.Config));
                    candidate.Parameters.AddWithValue("$twin", e.Stage == OptimizationStage.StaticTwin ? 1 : 0);
                    var candidateId = (long)(await candidate.ExecuteScalarAsync())!;

                    var (from, to) = (e.From, e.To);
                    evaluation.Parameters.Clear();
                    evaluation.Parameters.AddWithValue("$job", jobId);
                    evaluation.Parameters.AddWithValue("$candidate", candidateId);
                    evaluation.Parameters.AddWithValue("$id", e.Id);
                    evaluation.Parameters.AddWithValue("$stage", e.Stage.ToString());
                    evaluation.Parameters.AddWithValue("$part", e.Part.ToString());
                    evaluation.Parameters.AddWithValue("$from", ToUnix(from));
                    evaluation.Parameters.AddWithValue("$to", ToUnix(to));
                    evaluation.Parameters.AddWithValue("$key", e.RunKey);
                    evaluation.Parameters.AddWithValue("$status", e.Status.ToString());
                    evaluation.Parameters.AddWithValue("$score", NullableText(e.Score));
                    evaluation.Parameters.AddWithValue("$reason", (object?)e.ExclusionReason ?? DBNull.Value);
                    evaluation.Parameters.AddWithValue("$end", e.Metrics == null ? DBNull.Value : e.Metrics.EndReason.ToString());
                    evaluation.Parameters.AddWithValue("$metrics", e.Metrics == null ? DBNull.Value : BacktestResultSerializer.SerializeMetrics(e.Metrics));
                    evaluation.Parameters.AddWithValue("$duration", (long)e.Duration.TotalMilliseconds);
                    await evaluation.ExecuteNonQueryAsync();
                }

                transaction.Commit();
            });

        /// <summary>Progress of a running job (after each stored batch) - the list shows it, and a job interrupted by
        /// the end of the app keeps its last state.</summary>
        public Task UpdateOptimizationProgressAsync(long jobId, int runs, int evaluations, decimal? bestScore, long durationMs) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE OptimizationJobs SET Runs = $runs, Evaluations = $evaluations, BestScore = $best, DurationMs = $duration WHERE Id = $id";
            cmd.Parameters.AddWithValue("$runs", runs);
            cmd.Parameters.AddWithValue("$evaluations", evaluations);
            cmd.Parameters.AddWithValue("$best", NullableText(bestScore));
            cmd.Parameters.AddWithValue("$duration", durationMs);
            cmd.Parameters.AddWithValue("$id", jobId);
            await cmd.ExecuteNonQueryAsync();
        });

        /// <summary>The job's end: ranks, Pareto membership (all candidates of the optimization part), the finalists'
        /// checks (O4), final figures and status.</summary>
        public Task FinishOptimizationJobAsync(long jobId, OptimizationJobStatus status, OptimizationResult? result, string? error, long durationMs)
            => Task.Run(async () =>
            {
                using var connection = await OpenConnectionAsync();
                using var transaction = connection.BeginTransaction();
                if (result != null)
                {
                    var pareto = connection.CreateCommand();
                    pareto.Transaction = transaction;
                    pareto.CommandText = "UPDATE OptimizationCandidates SET IsPareto = 1 WHERE JobId = $job AND ConfigHash = $hash";
                    foreach (var member in result.ParetoFront)
                    {
                        pareto.Parameters.Clear();
                        pareto.Parameters.AddWithValue("$job", jobId);
                        pareto.Parameters.AddWithValue("$hash", member.ConfigHash);
                        await pareto.ExecuteNonQueryAsync();
                    }

                    var rank = connection.CreateCommand();
                    rank.Transaction = transaction;
                    rank.CommandText = "UPDATE OptimizationCandidates SET Rank = $rank WHERE JobId = $job AND ConfigHash = $hash";
                    for (var i = 0; i < result.Ranking.Count; i++)
                    {
                        rank.Parameters.Clear();
                        rank.Parameters.AddWithValue("$rank", i + 1);
                        rank.Parameters.AddWithValue("$job", jobId);
                        rank.Parameters.AddWithValue("$hash", result.Ranking[i].ConfigHash);
                        await rank.ExecuteNonQueryAsync();
                    }

                    var finalist = connection.CreateCommand();
                    finalist.Transaction = transaction;
                    finalist.CommandText =
                        "UPDATE OptimizationCandidates SET IsFinalist = 1, OptimizationScore = $optimization, TestScore = $test, TestEvaluationId = $testId, " +
                        "  WorstStartScore = $worst, NeighborScore = $neighbor, Neighbors = $neighbors, RobustReason = $reason WHERE JobId = $job AND ConfigHash = $hash";
                    foreach (var f in result.Finalists)
                    {
                        finalist.Parameters.Clear();
                        finalist.Parameters.AddWithValue("$optimization", NullableText(f.OptimizationScore));
                        finalist.Parameters.AddWithValue("$test", NullableText(f.TestScore));
                        finalist.Parameters.AddWithValue("$testId", f.Test is { } test ? test.Id : DBNull.Value);
                        finalist.Parameters.AddWithValue("$worst", NullableText(f.WorstStartScore));
                        finalist.Parameters.AddWithValue("$neighbor", NullableText(f.NeighborScore));
                        finalist.Parameters.AddWithValue("$neighbors", f.Neighbors.Count);
                        finalist.Parameters.AddWithValue("$reason", (object?)f.ExclusionReason ?? DBNull.Value);
                        finalist.Parameters.AddWithValue("$job", jobId);
                        finalist.Parameters.AddWithValue("$hash", f.Main.ConfigHash);
                        await finalist.ExecuteNonQueryAsync();
                    }

                    // DCA-19: the static twins' figures on the dynamic finalists and the dynamic template.
                    var twin = connection.CreateCommand();
                    twin.Transaction = transaction;
                    twin.CommandText =
                        "UPDATE OptimizationCandidates SET TwinValue = $value, TwinWorstStartScore = $worst, TwinNetProfitPct = $net, " +
                        "  TwinMaxDrawdownPct = $drawdown, TwinReason = $reason, TwinConfigHash = $twinHash WHERE JobId = $job AND ConfigHash = $hash";
                    var twins = result.Finalists.Where(f => f.Twin != null).Select(f => (f.Main.ConfigHash, f.Twin!.Summary)).ToList();
                    if (result is { Template: { } ownTemplate, TemplateTwin: { } templateTwin })
                    {
                        twins.Add((ownTemplate.ConfigHash, templateTwin.Summary));
                    }

                    foreach (var (hash, summary) in twins)
                    {
                        twin.Parameters.Clear();
                        twin.Parameters.AddWithValue("$value", NullableText(summary.Value));
                        twin.Parameters.AddWithValue("$worst", NullableText(summary.WorstStartScore));
                        twin.Parameters.AddWithValue("$net", NullableText(summary.NetProfitPct));
                        twin.Parameters.AddWithValue("$drawdown", NullableText(summary.MaxDrawdownPct));
                        twin.Parameters.AddWithValue("$reason", (object?)summary.ExclusionReason ?? DBNull.Value);
                        twin.Parameters.AddWithValue("$twinHash", summary.ConfigHash);
                        twin.Parameters.AddWithValue("$job", jobId);
                        twin.Parameters.AddWithValue("$hash", hash);
                        await twin.ExecuteNonQueryAsync();
                    }
                }

                var job = connection.CreateCommand();
                job.Transaction = transaction;
                job.CommandText =
                    "UPDATE OptimizationJobs SET Status = $status, Error = $error, DurationMs = $duration, FinishedAt = $now, " +
                    "  Runs = COALESCE($runs, Runs), Evaluations = COALESCE($evaluations, Evaluations), BestScore = COALESCE($best, BestScore) WHERE Id = $id";
                job.Parameters.AddWithValue("$status", status.ToString());
                job.Parameters.AddWithValue("$error", (object?)error ?? DBNull.Value);
                job.Parameters.AddWithValue("$duration", durationMs);
                job.Parameters.AddWithValue("$now", ToUnix(DateTime.UtcNow));
                job.Parameters.AddWithValue("$runs", result == null ? DBNull.Value : result.Runs);
                job.Parameters.AddWithValue("$evaluations", result == null ? DBNull.Value : result.Evaluations.Count);
                job.Parameters.AddWithValue("$best", NullableText(result?.Best?.Score));
                job.Parameters.AddWithValue("$id", jobId);
                await job.ExecuteNonQueryAsync();
                transaction.Commit();
            });

        public Task<IReadOnlyList<StoredOptimizationJob>> GetOptimizationJobsAsync() => Task.Run<IReadOnlyList<StoredOptimizationJob>>(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT {JobColumns} FROM OptimizationJobs ORDER BY CreatedAt DESC, Id DESC";
            var list = new List<StoredOptimizationJob>();
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(ReadJob(reader));
            }

            return list;
        });

        public Task<StoredOptimizationJob?> GetOptimizationJobAsync(long id) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT {JobColumns} FROM OptimizationJobs WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            using var reader = await cmd.ExecuteReaderAsync();
            return await reader.ReadAsync() ? ReadJob(reader) : null;
        });

        /// <summary>
        /// The best candidates of a job on its optimization part - by rank once the job is done, by score while it runs
        /// (same order: ties go to the earlier evaluation). Candidates with exactly the same figures as a better one are
        /// counted there (<see cref="StoredOptimizationCandidate.Equivalents"/>) instead of filling the list - seen live:
        /// 20 times the same result, differing only in a pump/dump protection that never triggered. Once a job has
        /// finalists (O4), the list is the finalists - ranked ones, then the excluded with their reason.
        /// </summary>
        /// <param name="limit">Distinct results returned.</param>
        /// <param name="averagingCount">Only candidates with this number of averaging orders - then the best of them on the
        /// optimization part, ranked finalists first, not only the finalists (they are mostly of one number).</param>
        /// <param name="variant">DCA-19: only static or only dynamic candidates (<see cref="DcaDynamics.Variant"/>) - like
        /// <paramref name="averagingCount"/>, combinable with it.</param>
        public Task<IReadOnlyList<StoredOptimizationCandidate>> GetOptimizationRankingAsync(long jobId, int limit, int? averagingCount = null, string? variant = null)
            => Task.Run<IReadOnlyList<StoredOptimizationCandidate>>(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            var filtered = averagingCount != null || variant != null;
            cmd.CommandText = $"{CandidateSelect} WHERE c.JobId = $job AND c.WholeScore IS NOT NULL " +
                              (averagingCount != null ? $"AND {AveragingCountSql} = $count " : string.Empty) +
                              (variant != null ? "AND c.Variant = $variant " : string.Empty) +
                              (filtered
                                  ? "ORDER BY c.Rank IS NULL, c.Rank, "
                                  : "ORDER BY c.Rank IS NULL, c.Rank, c.IsFinalist DESC, ") +
                              "CAST(c.WholeScore AS REAL) DESC, c.WholeEvaluationId";
            cmd.Parameters.AddWithValue("$job", jobId);
            if (averagingCount is { } count)
            {
                cmd.Parameters.AddWithValue("$count", count);
            }

            if (variant != null)
            {
                cmd.Parameters.AddWithValue("$variant", variant);
            }

            var list = new List<StoredOptimizationCandidate>();
            var byResult = new Dictionary<string, int>(StringComparer.Ordinal);
            bool? finalists = filtered ? false : null;
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var candidate = ReadCandidate(reader, out var metricsJson);
                finalists ??= candidate.Finalist != null; // finalists come first
                if (byResult.TryGetValue(metricsJson, out var index))
                {
                    list[index] = list[index] with { Equivalents = list[index].Equivalents + 1 };
                    continue;
                }

                if (list.Count >= limit || (finalists == true && candidate.Finalist == null))
                {
                    continue; // only counting the equivalents of those listed
                }

                byResult[metricsJson] = list.Count;
                list.Add(candidate);
            }

            return list;
        });

        public Task<StoredOptimizationCandidate?> GetOptimizationCandidateAsync(long candidateId) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = $"{CandidateSelect} WHERE c.Id = $id";
            cmd.Parameters.AddWithValue("$id", candidateId);
            using var reader = await cmd.ExecuteReaderAsync();
            return await reader.ReadAsync() ? ReadCandidate(reader, out _) : null;
        });

        /// <summary>The job's template with its own evaluations ("Ihre Einstellung"); null for jobs stored before schema 4
        /// and while it is still running its first batch.</summary>
        public Task<StoredOptimizationCandidate?> GetOptimizationTemplateAsync(long jobId) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = $"{CandidateSelect} WHERE c.JobId = $job AND c.IsTemplate = 1 LIMIT 1";
            cmd.Parameters.AddWithValue("$job", jobId);
            using var reader = await cmd.ExecuteReaderAsync();
            return await reader.ReadAsync() ? ReadCandidate(reader, out _) : null;
        });

        /// <summary>A candidate of a job by its configuration - the static twin of a dynamic one (DCA-19, "Vergleichen").</summary>
        public Task<StoredOptimizationCandidate?> GetOptimizationCandidateByHashAsync(long jobId, string configHash) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = $"{CandidateSelect} WHERE c.JobId = $job AND c.ConfigHash = $hash LIMIT 1";
            cmd.Parameters.AddWithValue("$job", jobId);
            cmd.Parameters.AddWithValue("$hash", configHash);
            using var reader = await cmd.ExecuteReaderAsync();
            return await reader.ReadAsync() ? ReadCandidate(reader, out _) : null;
        });

        /// <summary>"Statisch gegen Dynamisch" (DCA-19): per variant how many were tried and scored, and the best - a ranked
        /// finalist first, else the best score of the search on the optimization part (the template's own run doesn't count,
        /// unless it is ranked). Only the variants that occur, static first.</summary>
        public Task<IReadOnlyList<OptimizationVariantSummary>> GetOptimizationVariantSummaryAsync(long jobId) => Task.Run<IReadOnlyList<OptimizationVariantSummary>>(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var counts = connection.CreateCommand();
            counts.CommandText = "SELECT c.Variant, COUNT(*), SUM(c.WholeScore IS NOT NULL) FROM OptimizationCandidates c WHERE c.JobId = $job GROUP BY c.Variant";
            counts.Parameters.AddWithValue("$job", jobId);
            var rows = new List<(string Variant, int Candidates, int Scored)>();
            using (var reader = await counts.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    rows.Add((reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2)));
                }
            }

            var best = connection.CreateCommand();
            best.CommandText =
                $"{CandidateSelect} WHERE c.Id IN (SELECT Id FROM (SELECT c.Id, ROW_NUMBER() OVER (PARTITION BY c.Variant " +
                "  ORDER BY c.Rank IS NULL, c.Rank, CAST(c.WholeScore AS REAL) DESC, c.WholeEvaluationId) AS position " +
                "  FROM OptimizationCandidates c WHERE c.JobId = $job AND c.WholeScore IS NOT NULL AND (c.IsTemplate = 0 OR c.Rank IS NOT NULL)) " +
                "  WHERE position = 1)";
            best.Parameters.AddWithValue("$job", jobId);
            var bestByVariant = new Dictionary<string, StoredOptimizationCandidate>(StringComparer.Ordinal);
            using (var reader = await best.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var candidate = ReadCandidate(reader, out _);
                    bestByVariant[DcaDynamics.Variant(candidate.Config)] = candidate;
                }
            }

            return rows.OrderBy(r => r.Variant == DcaDynamics.StaticVariant ? 0 : 1)
                .Select(r => new OptimizationVariantSummary(r.Variant, r.Candidates, r.Scored, bestByVariant.GetValueOrDefault(r.Variant)))
                .ToList();
        });

        /// <summary>Per number of averaging orders: how many were tried, scored and excluded, and the best on the
        /// optimization part - to see what the depth of the ladder does, also where the ranking holds only one number.</summary>
        public Task<IReadOnlyList<OptimizationCountSummary>> GetOptimizationCountSummaryAsync(long jobId) => Task.Run<IReadOnlyList<OptimizationCountSummary>>(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var counts = connection.CreateCommand();
            counts.CommandText =
                $"SELECT {AveragingCountSql} AS n, COUNT(*), SUM(c.WholeScore IS NOT NULL), SUM(c.Status = 'Excluded') " +
                "FROM OptimizationCandidates c WHERE c.JobId = $job GROUP BY n ORDER BY n";
            counts.Parameters.AddWithValue("$job", jobId);
            var rows = new List<(int Count, int Candidates, int Scored, int Excluded)>();
            using (var reader = await counts.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    if (!reader.IsDBNull(0))
                    {
                        rows.Add((reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3)));
                    }
                }
            }

            // The best of each number: ranked finalists first (as the filtered ranking), then by the search's score.
            var best = connection.CreateCommand();
            best.CommandText =
                $"{CandidateSelect} WHERE c.Id IN (SELECT Id FROM (SELECT c.Id, ROW_NUMBER() OVER (PARTITION BY {AveragingCountSql} " +
                "  ORDER BY c.Rank IS NULL, c.Rank, CAST(c.WholeScore AS REAL) DESC, c.WholeEvaluationId) AS position " +
                "  FROM OptimizationCandidates c WHERE c.JobId = $job AND c.WholeScore IS NOT NULL) WHERE position = 1)";
            best.Parameters.AddWithValue("$job", jobId);
            var bestByCount = new Dictionary<int, StoredOptimizationCandidate>();
            using (var reader = await best.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var candidate = ReadCandidate(reader, out _);
                    bestByCount[candidate.Config.Averaging.Count] = candidate;
                }
            }

            return rows.Select(r => new OptimizationCountSummary(r.Count, r.Candidates, r.Scored, r.Excluded, bestByCount.GetValueOrDefault(r.Count))).ToList();
        });

        /// <summary>A candidate's number of averaging orders, from its stored configuration.</summary>
        private const string AveragingCountSql = "json_extract(c.ConfigJson, '$.averaging.count')";

        /// <summary>Profit and drawdown of every candidate scored on the job's optimization part - the scatter (O4).</summary>
        public Task<IReadOnlyList<OptimizationScatterPoint>> GetOptimizationScatterAsync(long jobId) => Task.Run<IReadOnlyList<OptimizationScatterPoint>>(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText =
                "SELECT c.Id, json_extract(e.MetricsJson, '$.netProfitPct'), json_extract(e.MetricsJson, '$.maxDrawdownPct'), c.IsPareto, c.Rank, c.IsFinalist, " +
                "  c.IsTemplate " +
                "FROM OptimizationCandidates c JOIN OptimizationEvaluations e ON e.JobId = c.JobId AND e.EvaluationId = c.WholeEvaluationId " +
                "WHERE c.JobId = $job AND c.WholeScore IS NOT NULL ORDER BY c.WholeEvaluationId";
            cmd.Parameters.AddWithValue("$job", jobId);
            var points = new List<OptimizationScatterPoint>();
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                if (reader.IsDBNull(1) || reader.IsDBNull(2))
                {
                    continue;
                }

                points.Add(new OptimizationScatterPoint(reader.GetInt64(0), reader.GetDouble(1), reader.GetDouble(2), reader.GetInt64(3) != 0,
                    reader.IsDBNull(4) ? null : reader.GetInt32(4), reader.GetInt64(5) != 0) { IsTemplate = reader.GetInt64(6) != 0 });
            }

            return points;
        });

        private const string CandidateSelect =
            "SELECT c.Id, c.JobId, c.Rank, c.WholeScore, c.IsPareto, c.ConfigJson, c.ConfigHash, e.MetricsJson, c.Status, c.Reason, c.IssueCodes, " +
            "  c.BacktestRunId, c.IsFinalist, c.OptimizationScore, c.TestScore, c.WorstStartScore, c.NeighborScore, c.Neighbors, c.RobustReason, t.MetricsJson, " +
            "  c.IsTemplate, e.Reason, t.Reason, c.IsTwin, c.TwinValue, c.TwinWorstStartScore, c.TwinNetProfitPct, c.TwinMaxDrawdownPct, c.TwinReason, " +
            "  c.TwinConfigHash " +
            "FROM OptimizationCandidates c " +
            "LEFT JOIN OptimizationEvaluations e ON e.JobId = c.JobId AND e.EvaluationId = c.WholeEvaluationId " +
            "LEFT JOIN OptimizationEvaluations t ON t.JobId = c.JobId AND t.EvaluationId = c.TestEvaluationId";

        private static StoredOptimizationCandidate ReadCandidate(SqliteDataReader reader, out string metricsJson)
        {
            metricsJson = reader.IsDBNull(7) ? string.Empty : reader.GetString(7);
            return new StoredOptimizationCandidate(
                Id: reader.GetInt64(0),
                JobId: reader.GetInt64(1),
                Rank: reader.IsDBNull(2) ? null : reader.GetInt32(2),
                Score: ReadNullableDecimal(reader, 3),
                IsPareto: reader.GetInt64(4) != 0,
                Config: DcaConfigSchema.Deserialize(reader.GetString(5)),
                ConfigHash: reader.GetString(6),
                Metrics: metricsJson.Length == 0 ? null : BacktestResultSerializer.DeserializeMetrics(metricsJson),
                Status: Enum.Parse<CandidateStatus>(reader.GetString(8)),
                Reason: reader.IsDBNull(9) ? null : reader.GetString(9),
                IssueCodes: SplitCodes(reader.GetString(10)),
                BacktestRunId: reader.IsDBNull(11) ? null : reader.GetInt64(11))
            {
                Finalist = reader.GetInt64(12) != 0 ? ReadFinalist(reader, 13) : null,
                TestMetrics = reader.IsDBNull(19) ? null : BacktestResultSerializer.DeserializeMetrics(reader.GetString(19)),
                TestScore = ReadNullableDecimal(reader, 14),
                IsTemplate = reader.GetInt64(20) != 0,
                ExclusionReason = reader.IsDBNull(21) ? null : reader.GetString(21),
                TestExclusionReason = reader.IsDBNull(22) ? null : reader.GetString(22),
                IsTwin = reader.GetInt64(23) != 0,
                Twin = ReadTwin(reader, 24)
            };
        }

        /// <summary>TwinValue, TwinWorstStartScore, TwinNetProfitPct, TwinMaxDrawdownPct, TwinReason, TwinConfigHash from
        /// <paramref name="first"/> on; null without a twin.</summary>
        private static StaticTwinSummary? ReadTwin(SqliteDataReader reader, int first)
            => reader.IsDBNull(first + 5)
                ? null
                : new StaticTwinSummary(ReadNullableDecimal(reader, first), ReadNullableDecimal(reader, first + 1), ReadNullableDecimal(reader, first + 2),
                    ReadNullableDecimal(reader, first + 3), reader.IsDBNull(first + 4) ? null : reader.GetString(first + 4), reader.GetString(first + 5));

        /// <summary>OptimizationScore, TestScore, WorstStartScore, NeighborScore, Neighbors, RobustReason from <paramref name="first"/> on.</summary>
        private static FinalistSummary ReadFinalist(SqliteDataReader reader, int first)
            => new(ReadNullableDecimal(reader, first), ReadNullableDecimal(reader, first + 1), ReadNullableDecimal(reader, first + 2),
                ReadNullableDecimal(reader, first + 3), reader.IsDBNull(first + 4) ? 0 : reader.GetInt32(first + 4),
                reader.IsDBNull(first + 5) ? null : reader.GetString(first + 5));

        public Task SetOptimizationCandidateRunAsync(long candidateId, long backtestRunId) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE OptimizationCandidates SET BacktestRunId = $run WHERE Id = $id";
            cmd.Parameters.AddWithValue("$run", backtestRunId);
            cmd.Parameters.AddWithValue("$id", candidateId);
            await cmd.ExecuteNonQueryAsync();
        });

        /// <summary>Deletes the job with its candidates, evaluations and segments; backtests saved from it stay.</summary>
        public Task DeleteOptimizationJobAsync(long id) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            using var transaction = connection.BeginTransaction();
            var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText =
                "DELETE FROM OptimizationEvaluations WHERE JobId = $id; DELETE FROM OptimizationCandidates WHERE JobId = $id; " +
                "DELETE FROM OptimizationSegments WHERE JobId = $id; DELETE FROM OptimizationJobs WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync();
            transaction.Commit();
        });

        /// <summary>Number of stored evaluations of a job that ran a backtest (O3 acceptance: equals the job's runs).</summary>
        public Task<int> CountOptimizationRunsAsync(long jobId) => Task.Run(async () =>
        {
            using var connection = await OpenConnectionAsync();
            var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM OptimizationEvaluations WHERE JobId = $job AND MetricsJson IS NOT NULL";
            cmd.Parameters.AddWithValue("$job", jobId);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync());
        });

        /// <summary>Every stored evaluation of one job (or of all jobs) as export rows, in job and evaluation order.</summary>
        public Task<IReadOnlyList<OptimizationExportRow>> GetOptimizationExportRowsAsync(long? jobId) => Task.Run<IReadOnlyList<OptimizationExportRow>>(async () =>
        {
            var selected = jobId is { } id
                ? (await GetOptimizationJobAsync(id) is { } one ? [one] : [])
                : await GetOptimizationJobsAsync();
            var jobs = selected.ToDictionary(j => j.Id);
            using var connection = await OpenConnectionAsync();

            var segments = new Dictionary<(long Job, string Part), MarketSegment>();
            var segmentCmd = connection.CreateCommand();
            segmentCmd.CommandText = "SELECT JobId, Part, FromTime, ToTime, Candles, TrendPct, VolatilityPct, RangePct, FundingSumPct, HoldMetricsJson " +
                                     "FROM OptimizationSegments" + (jobId != null ? " WHERE JobId = $job" : string.Empty);
            if (jobId != null)
            {
                segmentCmd.Parameters.AddWithValue("$job", jobId.Value);
            }

            using (var reader = await segmentCmd.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var part = reader.GetString(1);
                    segments[(reader.GetInt64(0), part)] = new MarketSegment(ParsePart(part), FromUnix(reader.GetInt64(2)), FromUnix(reader.GetInt64(3)),
                        reader.GetInt32(4), ReadDecimal(reader, 5), ReadDecimal(reader, 6), ReadDecimal(reader, 7), ReadNullableDecimal(reader, 8),
                        reader.IsDBNull(9) ? null : BacktestResultSerializer.DeserializeMetrics(reader.GetString(9)));
                }
            }

            var cmd = connection.CreateCommand();
            cmd.CommandText =
                "SELECT e.JobId, e.EvaluationId, e.Stage, e.Part, e.FromTime, e.ToTime, e.Status, e.Score, e.Reason, e.RunKey, e.MetricsJson, e.DurationMs, " +
                "  c.ConfigHash, c.ConfigJson, c.VectorJson, c.IssueCodes, c.Rank, c.IsPareto, c.WholeEvaluationId, c.IsFinalist, c.OptimizationScore, " +
                "  c.TestScore, c.WorstStartScore, c.NeighborScore, c.Neighbors, c.RobustReason, c.TwinValue, c.TwinWorstStartScore, c.TwinNetProfitPct, " +
                "  c.TwinMaxDrawdownPct, c.TwinReason, c.TwinConfigHash " +
                "FROM OptimizationEvaluations e JOIN OptimizationCandidates c ON c.Id = e.CandidateId" +
                (jobId != null ? " WHERE e.JobId = $job" : string.Empty) + " ORDER BY e.JobId, e.EvaluationId";
            if (jobId != null)
            {
                cmd.Parameters.AddWithValue("$job", jobId.Value);
            }

            var rows = new List<OptimizationExportRow>();
            var exportJobs = new Dictionary<long, OptimizationExportJob>();
            using (var reader = await cmd.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    if (!jobs.TryGetValue(reader.GetInt64(0), out var job))
                    {
                        continue;
                    }

                    if (!exportJobs.TryGetValue(job.Id, out var exportJob))
                    {
                        exportJob = ToExportJob(job);
                        exportJobs[job.Id] = exportJob;
                    }

                    var part = reader.GetString(3);
                    var evaluationId = reader.GetInt32(1);
                    // Rank and Pareto belong to the candidate's whole-period evaluation, not to its shortened ones.
                    var isRanked = !reader.IsDBNull(18) && reader.GetInt32(18) == evaluationId;
                    rows.Add(new OptimizationExportRow
                    {
                        Job = exportJob,
                        EvaluationId = evaluationId,
                        Stage = Enum.Parse<OptimizationStage>(reader.GetString(2)),
                        Part = ParsePart(part),
                        From = FromUnix(reader.GetInt64(4)),
                        To = FromUnix(reader.GetInt64(5)),
                        Status = Enum.Parse<CandidateStatus>(reader.GetString(6)),
                        Score = ReadNullableDecimal(reader, 7),
                        Reason = reader.IsDBNull(8) ? null : reader.GetString(8),
                        RunKey = reader.GetString(9),
                        Metrics = reader.IsDBNull(10) ? null : BacktestResultSerializer.DeserializeMetrics(reader.GetString(10)),
                        Duration = TimeSpan.FromMilliseconds(reader.GetInt64(11)),
                        ConfigHash = reader.GetString(12),
                        Config = DcaConfigSchema.Deserialize(reader.GetString(13)),
                        Vector = JsonSerializer.Deserialize<int[]>(reader.GetString(14), Json) ?? [],
                        IssueCodes = SplitCodes(reader.GetString(15)),
                        Rank = isRanked && !reader.IsDBNull(16) ? reader.GetInt32(16) : null,
                        OnParetoFront = isRanked && reader.GetInt64(17) != 0,
                        Segment = segments.GetValueOrDefault((job.Id, part)),
                        Finalist = reader.GetInt64(19) != 0 ? ReadFinalist(reader, 20) : null,
                        Twin = ReadTwin(reader, 26)
                    });
                }
            }

            return rows;
        });

        // ============================================================================ mapping

        private const string JobColumns =
            "Id, Name, TemplateJson, DataExchange, DataSymbol, FromTime, ToTime, Candles, SettingsJson, RulesJson, Goal, LimitsJson, ObjectiveVersion, " +
            "Effort, Budget, Strategy, Seed, Threads, EngineVersion, DataFingerprint, Status, Runs, Evaluations, BestScore, Error, NoticesJson, DurationMs, " +
            "CreatedAt, FinishedAt, RobustnessJson, MainPart";

        private static StoredOptimizationJob ReadJob(SqliteDataReader reader)
            => new(
                Id: reader.GetInt64(0),
                Name: reader.GetString(1),
                Template: DcaConfigSchema.Deserialize(reader.GetString(2)),
                DataExchange: reader.GetString(3),
                DataSymbol: reader.GetString(4),
                From: FromUnix(reader.GetInt64(5)),
                To: FromUnix(reader.GetInt64(6)),
                Candles: reader.GetInt32(7),
                Settings: BacktestResultSerializer.DeserializeSettings(reader.GetString(8)),
                Rules: JsonSerializer.Deserialize<SymbolTradingRules>(reader.GetString(9), Json)!,
                Goal: Enum.Parse<OptimizationGoal>(reader.GetString(10)),
                Limits: JsonSerializer.Deserialize<OptimizationLimits>(reader.GetString(11), Json) ?? new OptimizationLimits(),
                ObjectiveVersion: reader.GetString(12),
                Effort: Enum.Parse<OptimizationEffort>(reader.GetString(13)),
                Budget: reader.GetInt32(14),
                Strategy: reader.GetString(15),
                Seed: ulong.Parse(reader.GetString(16), CultureInfo.InvariantCulture),
                Threads: reader.GetInt32(17),
                EngineVersion: reader.GetString(18),
                DataFingerprint: reader.GetString(19),
                Status: Enum.Parse<OptimizationJobStatus>(reader.GetString(20)),
                Runs: reader.GetInt32(21),
                Evaluations: reader.GetInt32(22),
                BestScore: ReadNullableDecimal(reader, 23),
                Error: reader.IsDBNull(24) ? null : reader.GetString(24),
                Notices: JsonSerializer.Deserialize<string[]>(reader.GetString(25), Json) ?? [],
                DurationMs: reader.GetInt64(26),
                CreatedAt: FromUnix(reader.GetInt64(27)),
                FinishedAt: reader.IsDBNull(28) ? null : FromUnix(reader.GetInt64(28)))
            {
                Robustness = reader.IsDBNull(29) ? null : JsonSerializer.Deserialize<RobustnessSettings>(reader.GetString(29), Json),
                MainPart = ParsePart(reader.GetString(30))
            };

        private static OptimizationExportJob ToExportJob(StoredOptimizationJob job) => new()
        {
            Id = job.Id,
            Name = job.Name,
            Status = job.Status.ToString(),
            CreatedAt = job.CreatedAt,
            Exchange = job.Template.Exchange,
            Symbol = job.Template.Symbol,
            DataSource = $"{ArchiveExchangeOf(job.DataExchange) ?? job.DataExchange} {job.DataSymbol}{(ArchiveExchangeOf(job.DataExchange) != null ? " (Archiv)" : string.Empty)}",
            From = job.From,
            To = job.To,
            Direction = job.Template.Direction,
            Leverage = job.Template.Leverage,
            MarginMode = job.Template.MarginMode,
            InitialMargin = job.Template.InitialMargin,
            Goal = job.Goal,
            Limits = job.Limits,
            ObjectiveVersion = job.ObjectiveVersion,
            EngineVersion = job.EngineVersion,
            Budget = job.Budget,
            Seed = job.Seed,
            Strategy = job.Strategy,
            Settings = job.Settings
        };

        private static string? ArchiveExchangeOf(string dataExchange) => BacktestDataStore.ArchiveExchangeOf(dataExchange);

        private static PeriodPart ParsePart(string text) => PeriodPart.Parse(text);

        private static IReadOnlyList<string> SplitCodes(string codes) => codes.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        private static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);

        private static object NullableText(decimal? value) => value is { } v ? Text(v) : DBNull.Value;

        private static decimal ReadDecimal(SqliteDataReader reader, int ordinal) => decimal.Parse(reader.GetString(ordinal), CultureInfo.InvariantCulture);

        private static decimal? ReadNullableDecimal(SqliteDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : ReadDecimal(reader, ordinal);
    }
}
