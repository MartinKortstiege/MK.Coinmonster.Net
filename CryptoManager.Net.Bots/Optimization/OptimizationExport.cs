using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Parameters;

namespace CryptoManager.Net.Bots.Optimization;

/// <summary>The job an exported evaluation belongs to (PLAN_Bot-Optimierer.md §8.1).</summary>
public sealed record OptimizationExportJob
{
    public required long Id { get; init; }

    public required string Name { get; init; }

    public required string Status { get; init; }

    public required DateTime CreatedAt { get; init; }

    /// <summary>The configuration's exchange - trading rules and fees.</summary>
    public required string Exchange { get; init; }

    public required string Symbol { get; init; }

    /// <summary>Where the candles came from, e.g. "Binance BTCUSDT (Archiv)".</summary>
    public required string DataSource { get; init; }

    public required DateTime From { get; init; }

    public required DateTime To { get; init; }

    public required TradeDirection Direction { get; init; }

    public required decimal Leverage { get; init; }

    public required MarginMode MarginMode { get; init; }

    public required decimal InitialMargin { get; init; }

    public required OptimizationGoal Goal { get; init; }

    public required OptimizationLimits Limits { get; init; }

    public required string ObjectiveVersion { get; init; }

    public required string EngineVersion { get; init; }

    public required int Budget { get; init; }

    public required ulong Seed { get; init; }

    public required string Strategy { get; init; }

    public required BacktestSettings Settings { get; init; }
}

/// <summary>One evaluation of a candidate - a row of the export.</summary>
public sealed record OptimizationExportRow
{
    public required OptimizationExportJob Job { get; init; }

    /// <summary>The job's evaluation id (<see cref="CandidateEvaluation.Id"/>).</summary>
    public required int EvaluationId { get; init; }

    public required OptimizationStage Stage { get; init; }

    public required PeriodPart Part { get; init; }

    public required DateTime From { get; init; }

    public required DateTime To { get; init; }

    public required CandidateStatus Status { get; init; }

    public decimal? Score { get; init; }

    /// <summary>Rank in the job's ranking (whole-period evaluations only).</summary>
    public int? Rank { get; init; }

    public bool OnParetoFront { get; init; }

    public string? Reason { get; init; }

    public IReadOnlyList<string> IssueCodes { get; init; } = [];

    public required string ConfigHash { get; init; }

    public required DcaBotConfig Config { get; init; }

    /// <summary>The grid indices of the candidate (<see cref="ParameterVector"/>).</summary>
    public IReadOnlyList<int> Vector { get; init; } = [];

    public required string RunKey { get; init; }

    /// <summary>Null for invalid candidates (never run).</summary>
    public BacktestMetrics? Metrics { get; init; }

    /// <summary>Market features of the evaluation's part of the period.</summary>
    public MarketSegment? Segment { get; init; }

    public TimeSpan Duration { get; init; }

    /// <summary>O4: the checks of the candidate if it was a finalist (the same on all its rows).</summary>
    public FinalistSummary? Finalist { get; init; }

    /// <summary>DCA-19: the static twin of a dynamic finalist or template (the same on all its rows).</summary>
    public StaticTwinSummary? Twin { get; init; }
}

/// <summary>A column of the export, with what the schema description says about it.</summary>
/// <param name="Type">"string", "number", "integer", "boolean" or "datetime" (ISO 8601, UTC).</param>
public sealed record OptimizationExportColumn(string Name, string Type, string? Unit, string Meaning, Func<OptimizationExportRow, object?> Value);

/// <summary>
/// Export of optimization evaluations for an analysis with an AI or a spreadsheet (PLAN_Bot-Optimierer.md §8.1): JSONL
/// (one object per evaluation: the flat columns, plus the full configuration and all metrics as objects), CSV (the
/// flat columns, the configuration as canonical JSON in <c>config_json</c>) and a schema description of every column -
/// all produced from the same column list, so they never disagree. Pure: the host writes the strings to files.
/// </summary>
/// <remarks>CSV: RFC 4180, separator ',' or the host's list separator, decimal point '.', times ISO 8601 UTC, an empty
/// field = null, UTF-8 (the host adds a BOM for spreadsheet programs). A row's <c>config_json</c> / <c>config</c> deserializes
/// (<see cref="DcaConfigSchema.Deserialize"/>) to the configuration with the row's <c>eval.configHash</c>.</remarks>
public static class OptimizationExport
{
    /// <summary>3 (DCA-19): stage StaticTwin, <c>cand.variant</c>, <c>cand.dynamics</c>, <c>cand.twin.*</c> and the
    /// <c>p.dynamics.*</c> columns.</summary>
    public const string FormatVersion = "optimization-export-3";

    /// <summary>RFC 4180. A host may pass the system's list separator instead - spreadsheet programs split by it
    /// (seen live: an en-US Excel put a ';' file into one column).</summary>
    public const char DefaultCsvSeparator = ',';

    public const string ConfigJsonColumn = "config_json";

    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>All flat columns, in file order.</summary>
    public static IReadOnlyList<OptimizationExportColumn> Columns { get; } = CreateColumns();

    public static string ToJsonl(IEnumerable<OptimizationExportRow> rows)
    {
        var builder = new StringBuilder();
        using var buffer = new MemoryStream();
        foreach (var row in rows)
        {
            buffer.SetLength(0);
            using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
            {
                writer.WriteStartObject();
                foreach (var column in Columns)
                {
                    writer.WritePropertyName(column.Name);
                    WriteValue(writer, column.Value(row));
                }

                writer.WritePropertyName("config");
                writer.WriteRawValue(DcaConfigSchema.ToCanonicalJson(row.Config));
                writer.WritePropertyName("metrics");
                if (row.Metrics == null)
                {
                    writer.WriteNullValue();
                }
                else
                {
                    writer.WriteRawValue(BacktestResultSerializer.SerializeMetrics(row.Metrics));
                }

                writer.WriteEndObject();
            }

            builder.Append(Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length)).Append('\n');
        }

        return builder.ToString();
    }

    /// <param name="separator">Field separator; the decimal point is always '.', so it must not be '.'.</param>
    public static string ToCsv(IEnumerable<OptimizationExportRow> rows, char separator = DefaultCsvSeparator)
    {
        if (separator is '.' or '"' or '\r' or '\n')
        {
            throw new ArgumentException($"'{separator}' can't separate CSV fields.", nameof(separator));
        }

        var builder = new StringBuilder();
        builder.AppendJoin(separator, Columns.Select(c => Quote(c.Name, separator)).Append(ConfigJsonColumn)).Append("\r\n");
        foreach (var row in rows)
        {
            builder.AppendJoin(separator, Columns.Select(c => Quote(Format(c.Value(row)), separator))
                    .Append(Quote(DcaConfigSchema.ToCanonicalJson(row.Config), separator)))
                .Append("\r\n");
        }

        return builder.ToString();
    }

    /// <summary>JSON description of the files: format, conventions and every column (name, type, unit, meaning).</summary>
    /// <param name="csvSeparator">The separator the CSV next to it was written with.</param>
    public static string SchemaJson(DateTime createdAt, string scope, char csvSeparator = DefaultCsvSeparator)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("format", FormatVersion);
            writer.WriteString("createdAt", Iso(createdAt));
            writer.WriteString("scope", scope);
            writer.WriteString("description",
                "Auswertungen des DCA-Bot-Optimierers (CoinMonsterMaui.Net). Eine Zeile je Auswertung eines Kandidaten - auch ausgeschlossene " +
                "(Grenze verletzt, liquidiert) und ungültige (vom Validator abgelehnt, nie gerechnet). Ein Kandidat kann mehrere Auswertungen haben " +
                "(Successive Halving: 1/3, 2/3 und ganzer Optimierungsteil; für Finalisten zusätzlich Walk-Forward-Abschnitte, Prüfabschnitt, " +
                "versetzte Starts und Nachbarn).");
            writer.WriteStartObject("files");
            writer.WriteString("jsonl", "Eine JSON-Zeile je Auswertung: die Spalten unten (gleiche Namen), dazu 'config' (vollständige Konfiguration, " +
                                        "kanonisches JSON) und 'metrics' (alle Kennzahlen des Laufs, null bei ungültigen Kandidaten).");
            writer.WriteString("csv", $"Dieselben Spalten flach (RFC 4180); Trennzeichen '{csvSeparator}', Dezimalpunkt '.', UTF-8 mit BOM, leeres Feld = null; " +
                                      $"'{ConfigJsonColumn}' enthält die Konfiguration als kanonisches JSON.");
            writer.WriteEndObject();
            writer.WriteString("csvSeparator", csvSeparator.ToString());
            writer.WriteStartArray("conventions");
            writer.WriteStringValue("Zeiten in UTC (ISO 8601). Zeiträume sind [von, bis), 'bis' exklusiv.");
            writer.WriteStringValue("Prozentwerte in Prozent (12.5 = 12,5 %), Beträge in USDT.");
            writer.WriteStringValue("p.*: tatsächlicher Wert des Parameters in der Konfiguration; leer, wenn er dort keine Wirkung hat (z. B. Stop-Loss-Abstand bei ausgeschaltetem Stop Loss).");
            writer.WriteStringValue("seg.*: Marktmerkmale des Zeitabschnitts der Auswertung; 'Halten' = ganze Marge zum Start kaufen bzw. verkaufen und halten (gleicher Hebel, gleiche Annahmen).");
            writer.WriteStringValue("Reproduzierbar: Gleiche Konfiguration (eval.configHash) auf gleichen Daten ergibt denselben Lauf-Schlüssel (eval.runKey) und dieselben Kennzahlen.");
            writer.WriteStringValue("Scores verschiedener job.objectiveVersion sind nicht vergleichbar.");
            writer.WriteEndArray();
            writer.WriteStartArray("columns");
            foreach (var column in Columns.Append(new OptimizationExportColumn(ConfigJsonColumn, "string", null,
                         "Nur CSV: vollständige Konfiguration als kanonisches JSON (in JSONL als Objekt 'config').", _ => null)))
            {
                writer.WriteStartObject();
                writer.WriteString("name", column.Name);
                writer.WriteString("type", column.Type);
                if (column.Unit != null)
                {
                    writer.WriteString("unit", column.Unit);
                }

                writer.WriteString("meaning", column.Meaning);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    // ================================================================================== columns

    private static IReadOnlyList<OptimizationExportColumn> CreateColumns()
    {
        var columns = new List<OptimizationExportColumn>
        {
            new("job.id", "integer", null, "Nummer des Optimierungs-Jobs", r => r.Job.Id),
            new("job.name", "string", null, "Name des Jobs", r => r.Job.Name),
            new("job.status", "string", null, "Zustand des Jobs (Completed, Cancelled, Interrupted, Failed, Running)", r => r.Job.Status),
            new("job.createdAt", "datetime", null, "Start des Jobs", r => r.Job.CreatedAt),
            new("job.exchange", "string", null, "Börse der Konfiguration - Handelsregeln und Gebühren", r => r.Job.Exchange),
            new("job.symbol", "string", null, "Paar (Perpetual) der Konfiguration", r => r.Job.Symbol),
            new("job.dataSource", "string", null, "Herkunft der Kerzen (immer das Binance-Archiv)", r => r.Job.DataSource),
            new("job.from", "datetime", null, "Beginn des Optimierungszeitraums", r => r.Job.From),
            new("job.to", "datetime", null, "Ende des Optimierungszeitraums (exklusiv)", r => r.Job.To),
            new("job.days", "number", "Tage", "Länge des Zeitraums", r => Math.Round((decimal)(r.Job.To - r.Job.From).TotalDays, 2)),
            new("job.direction", "string", null, "Long oder Short (fest für alle Kandidaten)", r => r.Job.Direction),
            new("job.leverage", "number", "x", "Hebel (fest)", r => r.Job.Leverage),
            new("job.marginMode", "string", null, "Cross oder Isolated (fest)", r => r.Job.MarginMode),
            new("job.initialMargin", "number", "USDT", "Anfängliche Marge (fest) - Basis aller Prozentwerte", r => r.Job.InitialMargin),
            new("job.goal", "string", null, "Ziel: Balanced (Score des Backtests), MaxProfit (Rendite), MinDrawdown (−Drawdown bei Mindestrendite)", r => r.Job.Goal),
            new("job.limit.maxDrawdownPct", "number", "%", "Harte Grenze: höchster Drawdown (leer = keine)", r => r.Job.Limits.MaxDrawdownPct),
            new("job.limit.minLiquidationDistancePct", "number", "%", "Harte Grenze: kleinster Abstand zur Liquidation (leer = keine)", r => r.Job.Limits.MinLiquidationDistancePct),
            new("job.limit.minCycles", "integer", null, "Harte Grenze: Mindestzahl Zyklen auf dem ganzen Zeitraum (auf Teilen anteilig)", r => r.Job.Limits.MinCycles),
            new("job.limit.minNetProfitPct", "number", "%", "Mindestrendite (nur Ziel MinDrawdown)", r => r.Job.Limits.MinNetProfitPct),
            new("job.objectiveVersion", "string", null, "Version der Bewertung (Ziel/Scorer/Strafe)", r => r.Job.ObjectiveVersion),
            new("job.engineVersion", "string", null, "Version der DCA-Engine", r => r.Job.EngineVersion),
            new("job.budget", "integer", "Läufe", "Budget des Jobs", r => r.Job.Budget),
            new("job.seed", "integer", null, "Zufalls-Seed (gleicher Seed, gleiche Daten = gleiche Kandidaten)", r => r.Job.Seed),
            new("job.strategy", "string", null, "Suchverfahren", r => r.Job.Strategy),
            new("job.settings", "string", null, "Backtest-Annahmen als JSON (Gebühren, Slippage, Funding, Kontokapital, Intrabar, Liquidation)",
                r => BacktestResultSerializer.SerializeSettings(r.Job.Settings)),
            new("eval.id", "integer", null, "Nummer der Auswertung im Job (Reihenfolge der Berechnung)", r => r.EvaluationId),
            new("eval.stage", "string", null,
                "Stufe: Screening (1/3 des Optimierungsteils), Narrowing (2/3), Final (ganz), Refinement (Verfeinern, ganz); für Finalisten WalkForward " +
                "(ein Abschnitt allein), Test (Prüfabschnitt, von der Suche nie gesehen), StaggeredStart (Optimierungsteil später gestartet), Neighbor " +
                "(Nachbar: ein Parameter einen Schritt daneben); Template = die Vorlage selbst (die Einstellung im Panel beim Start, exakt, nicht auf " +
                "das Raster gerundet) auf dem Optimierungsteil und dem Prüfabschnitt - zum Vergleich, außerhalb des Budgets; StaticTwin = statischer " +
                "Zwilling eines dynamischen Finalisten bzw. der dynamischen Vorlage (Dynamik aus, sonst gleich) auf denselben Teilen, außerhalb des Budgets",
                r => r.Stage),
            new("eval.part", "string", null,
                "Teil des Zeitraums: '1' ganz, 'a/b' die ersten a/b, 's-e/b' von s/b bis e/b (z. B. '3-4/4' = letztes Viertel)", r => r.Part.ToString()),
            new("eval.from", "datetime", null, "Beginn des ausgewerteten Abschnitts", r => r.From),
            new("eval.to", "datetime", null, "Ende des ausgewerteten Abschnitts (exklusiv)", r => r.To),
            new("eval.status", "string", null, "Evaluated (bewertet), Excluded (Grenze verletzt oder liquidiert), Invalid (vom Validator abgelehnt, nie gerechnet)", r => r.Status),
            new("eval.score", "number", null, "Score nach dem Ziel des Jobs (höher = besser); leer, wenn ausgeschlossen/ungültig", r => r.Score),
            new("eval.rank", "integer", null, "Rang in der Rangliste des Jobs (nur ganzer Zeitraum)", r => r.Rank),
            new("eval.pareto", "boolean", null, "Auf der Pareto-Front Rendite gegen Drawdown", r => r.OnParetoFront),
            new("eval.reason", "string", null, "Grund des Ausschlusses bzw. Validator-Fehler", r => r.Reason),
            new("eval.issueCodes", "string", null, "Validator-Codes (V01–V12) der Konfiguration, durch Leerzeichen getrennt", r => string.Join(' ', r.IssueCodes)),
            new("eval.configHash", "string", null, "SHA-256 der kanonischen Konfiguration", r => r.ConfigHash),
            new("eval.runKey", "string", null, "Lauf-Schlüssel (Engine, Konfiguration, Daten, Annahmen, Regeln) - wie beim normalen Backtest", r => r.RunKey),
            new("eval.durationMs", "integer", "ms", "Rechenzeit des Laufs", r => (long)r.Duration.TotalMilliseconds),
            new("cand.finalist", "boolean", null, "Der Kandidat war Finalist und bekam die Robustheitsprüfungen", r => r.Finalist != null),
            new("cand.optimizationScore", "number", null,
                "Optimierungswert S = ½·s₀ + ½·Mittel der Nachbarn (je min(Nachbar, s₀), ausgeschlossener Nachbar = −|s₀|−1)", r => r.Finalist?.OptimizationScore),
            new("cand.testScore", "number", null, "Prüfwert: Score im Prüfabschnitt (Walk-Forward); die Rangliste sortiert danach", r => r.Finalist?.TestScore),
            new("cand.worstStartScore", "number", null, "s₀: schlechtester Score aus eigenem und versetzten Starts", r => r.Finalist?.WorstStartScore),
            new("cand.neighborScore", "number", null, "Mittel der Nachbar-Werte (je min(Nachbar, s₀))", r => r.Finalist?.NeighborScore),
            new("cand.neighbors", "integer", null, "Gerechnete Nachbar-Konfigurationen", r => r.Finalist?.Neighbors),
            new("cand.exclusion", "string", null, "Warum der Finalist aus der Rangliste fiel (leer = in der Rangliste)", r => r.Finalist?.ExclusionReason),
            new("cand.variant", "string", null, "static (keine Dynamik wirkt) oder dynamic (mindestens ein Dynamik-Baustein wirkt)", r => DcaDynamics.Variant(r.Config)),
            new("cand.dynamics", "string", null, "Wirkende Dynamik-Bausteine, durch Leerzeichen getrennt (impulseTrailing, reentry; leer = statisch)",
                r => DcaDynamics.ActiveKeys(r.Config)),
            new("cand.twin.value", "number", null,
                "Statischer Zwilling (Dynamik aus, sonst gleich): Score im Prüfabschnitt (Walk-Forward), sonst auf dem Optimierungsteil", r => r.Twin?.Value),
            new("cand.twin.worstStartScore", "number", null, "Statischer Zwilling: schlechtester Score aus eigenem und versetzten Starts", r => r.Twin?.WorstStartScore),
            new("cand.twin.netProfitPct", "number", "%", "Statischer Zwilling: Netto-Gewinn dort, wo cand.twin.value gemessen ist", r => r.Twin?.NetProfitPct),
            new("cand.twin.maxDrawdownPct", "number", "%", "Statischer Zwilling: größter Drawdown dort", r => r.Twin?.MaxDrawdownPct),
            new("cand.twin.exclusion", "string", null, "Statischer Zwilling: warum er dort ausgeschlossen ist (leer = bewertet)", r => r.Twin?.ExclusionReason)
        };

        foreach (var dimension in ParameterSpace.SearchDimensions)
        {
            var descriptor = dimension.Descriptor;
            var type = descriptor.Kind switch
            {
                ParameterKind.Boolean => "boolean",
                ParameterKind.Enum => "string",
                ParameterKind.Integer => "integer",
                _ => "number"
            };
            var path = dimension.Path;
            columns.Add(new OptimizationExportColumn($"p.{path}", type, descriptor.Unit, $"{descriptor.DisplayName} - {descriptor.InfoText}",
                r => ParameterSpace.EffectiveValues(r.Config).First(v => v.Dimension.Path == path).Value));
        }

        // I4: the conditions as text (their numbers vary with the job; the configuration has them in full).
        columns.Add(new OptimizationExportColumn("p.entryConditions", "string", null,
            "Einstiegsbedingungen als Text, mit ' + ' verbunden (leer = keine), z. B. 'rsi(14)@1h < 35'",
            r => r.Config.EntryGates.Count == 0 ? null : string.Join(" + ", r.Config.EntryGates.Select(g => Gates.IndicatorGates.TryParse(g, out _)?.Text ?? g.Kind))));
        columns.Add(new OptimizationExportColumn("p.averagingCondition", "string", null,
            "Nachkauf-Bedingung als Text mit Modus (leer = keine)",
            r => r.Config.Averaging.Condition is { } c ? $"{Gates.IndicatorGates.TryParse(c.Gate, out _)?.Text ?? c.Gate.Kind} ({c.Mode})" : null));

        // DCA-19: what the dynamics blocks do (empty where a block doesn't act).
        foreach (var dimension in DynamicsSlot.ValueDimensions)
        {
            var descriptor = dimension.Descriptor;
            var path = dimension.Path;
            var meaning = $"{descriptor.DisplayName} - {descriptor.InfoText}" + (path.EndsWith(".maxWaitMinutes", StringComparison.Ordinal) ? " 0 = kein Zeitlimit." : string.Empty);
            columns.Add(new OptimizationExportColumn($"p.{path}", descriptor.Kind switch
                {
                    ParameterKind.Boolean => "boolean",
                    ParameterKind.Integer => "integer",
                    _ => "number"
                }, descriptor.Unit, meaning,
                r => DynamicsSlot.EffectiveValues(r.Config).First(v => v.Dimension.Path == path).Value));
        }

        columns.AddRange(
        [
            Metric("m.netProfitPct", "number", "%", "Netto-Gewinn in % der Marge (offene Position zum letzten Preis)", m => m.NetProfitPct),
            Metric("m.netProfit", "number", "USDT", "Netto-Gewinn", m => m.NetProfit),
            Metric("m.annualizedPct", "number", "%", "Annualisierte Rendite (leer unter 7 Tagen)", m => m.AnnualizedPct),
            Metric("m.maxDrawdownPct", "number", "%", "Größter Rückgang der Equity vom Höchststand", m => m.MaxDrawdownPct),
            Metric("m.maxDrawdownUsdt", "number", "USDT", "Größter Rückgang der Equity", m => m.MaxDrawdownUsdt),
            Metric("m.cycles", "integer", null, "Abgeschlossene Zyklen", m => m.Cycles),
            Metric("m.cyclesWon", "integer", null, "Gewonnene Zyklen", m => m.CyclesWon),
            Metric("m.winRatePct", "number", "%", "Gewinnquote", m => m.WinRatePct),
            Metric("m.averageCycleHours", "number", "h", "Ø Zyklusdauer", m => Math.Round((decimal)m.AverageCycleDuration.TotalHours, 3)),
            Metric("m.maxCycleHours", "number", "h", "Längster Zyklus", m => Math.Round((decimal)m.MaxCycleDuration.TotalHours, 3)),
            Metric("m.profitFactor", "number", null, "Summe Gewinne / Summe Verluste (leer ohne Verlust)", m => m.ProfitFactor),
            Metric("m.maxAveragingDepth", "integer", null, "Höchste Zahl gefüllter Nachkauf-Orders in einem Zyklus", m => m.MaxAveragingDepth),
            Metric("m.timeInMarketPct", "number", "%", "Anteil der Zeit mit offener Position", m => m.TimeInMarketPct),
            Metric("m.maxBoundMargin", "number", "USDT", "Höchste gebundene Marge", m => m.MaxBoundMargin),
            Metric("m.minLiquidationDistancePct", "number", "%", "Kleinster Abstand des Preises zur Liquidation (leer ohne Position)", m => m.MinLiquidationDistancePct),
            Metric("m.liquidated", "boolean", null, "Position wurde liquidiert", m => m.Liquidated),
            Metric("m.fees", "number", "USDT", "Gebühren", m => m.Fees),
            Metric("m.funding", "number", "USDT", "Funding (negativ = bezahlt)", m => m.Funding),
            Metric("m.realizedGross", "number", "USDT", "Realisierter Gewinn vor Gebühren und Funding", m => m.RealizedGross),
            Metric("m.finalEquity", "number", "USDT", "Equity am Ende", m => m.FinalEquity),
            Metric("m.openPositionUnrealized", "number", "USDT", "Unrealisiertes Ergebnis einer offenen Position am Ende", m => m.OpenPositionUnrealized),
            Metric("m.candles", "integer", null, "Kerzen im Lauf", m => m.Candles),
            Metric("m.missingCandles", "integer", null, "Fehlende Kerzen in den Daten", m => m.MissingCandles),
            Metric("m.ambiguousCandles", "integer", null, "Kerzen, deren Ergebnis das Intrabar-Modell entschied", m => m.AmbiguousCandles),
            Metric("m.endReason", "string", null, "Ende des Laufs: EndOfData, BotStopped, Error, DrawdownLimit (früher Abbruch), Liquidated", m => m.EndReason),
            new("seg.trendPct", "number", "%", "Trend des Abschnitts: letzter Schluss gegen ersten Eröffnungskurs", r => r.Segment?.TrendPct),
            new("seg.volatilityPct", "number", "%", "Volatilität: Standardabweichung der Stundenrenditen, annualisiert", r => r.Segment?.VolatilityPct),
            new("seg.rangePct", "number", "%", "Spanne: höchstes Hoch minus tiefstes Tief in % des ersten Kurses", r => r.Segment?.RangePct),
            new("seg.fundingSumPct", "number", "%", "Summe der Funding-Raten des Abschnitts (positiv = Longs zahlen; leer ohne Funding)", r => r.Segment?.FundingSumPct),
            new("seg.hold.netProfitPct", "number", "%", "Halten: Netto-Gewinn in % der Marge", r => r.Segment?.Hold?.NetProfitPct),
            new("seg.hold.maxDrawdownPct", "number", "%", "Halten: größter Drawdown", r => r.Segment?.Hold?.MaxDrawdownPct),
            new("seg.hold.liquidated", "boolean", null, "Halten: liquidiert", r => r.Segment?.Hold?.Liquidated)
        ]);

        return columns;

        static OptimizationExportColumn Metric(string name, string type, string? unit, string meaning, Func<BacktestMetrics, object?> value)
            => new(name, type, unit, meaning, r => r.Metrics == null ? null : value(r.Metrics));
    }

    // ================================================================================== formatting

    private static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case decimal d:
                writer.WriteNumberValue(d);
                break;
            case int i:
                writer.WriteNumberValue(i);
                break;
            case long l:
                writer.WriteNumberValue(l);
                break;
            case ulong u:
                writer.WriteNumberValue(u);
                break;
            case bool b:
                writer.WriteBooleanValue(b);
                break;
            case DateTime t:
                writer.WriteStringValue(Iso(t));
                break;
            default:
                writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
        }
    }

    private static string Format(object? value) => value switch
    {
        null => string.Empty,
        bool b => b ? "true" : "false",
        DateTime t => Iso(t),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };

    private static string Iso(DateTime time) => DateTime.SpecifyKind(time, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string Quote(string field, char separator)
        => field.IndexOfAny([separator, '"', '\n', '\r']) >= 0 ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;
}
