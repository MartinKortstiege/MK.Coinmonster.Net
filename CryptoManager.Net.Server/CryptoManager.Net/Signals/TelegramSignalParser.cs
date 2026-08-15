using CryptoExchange.Net.SharedApis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CryptoManager.Net.Signals
{
    /// <summary>
    /// TG-3: turns a Telegram message's free text into a Signal, driven entirely by user-authored templates -
    /// a pure class with zero DB/Telegram/HTTP dependency (AC #5), so it's fixture-testable in isolation and
    /// reusable by both the real ingest path (TelegramSignalSource) and the UI's live-preview/regression-test
    /// endpoints (which need to run the exact same logic against draft/saved templates).
    ///
    /// Placeholder syntax (documented in full in doc/TELEGRAM_TEMPLATES.md):
    /// - "{name}" - a required capture. Supported names: symbol, side, entry, tp, sl, qtyPercent, leverage, ref.
    /// - "[...]" - an optional segment (literal text and/or placeholders) - the whole bracketed span either
    ///   matches together or is skipped together, giving the template author explicit control over how much
    ///   surrounding text a missing optional field takes with it (no nesting of [ ] supported).
    /// - Everything else is literal text, matched case-insensitively with tolerant whitespace (any run of
    ///   whitespace in the template, including a literal newline, matches any run of whitespace in the
    ///   message - so a single- and a multi-line template use exactly the same engine).
    /// </summary>
    public static class TelegramSignalParser
    {
        private static readonly Dictionary<string, string> PlaceholderRegexFragments = new(StringComparer.OrdinalIgnoreCase)
        {
            ["symbol"] = "[A-Za-z0-9]+",
            ["side"] = "[A-Za-z]+",
            ["entry"] = @"[0-9]+(?:[.,][0-9]+)?",
            ["tp"] = @"[0-9]+(?:[.,][0-9]+)?",
            ["sl"] = @"[0-9]+(?:[.,][0-9]+)?",
            ["qtyPercent"] = @"[0-9]+(?:[.,][0-9]+)?%?",
            ["leverage"] = @"[0-9]+(?:[.,][0-9]+)?",
            ["ref"] = ".+?"
        };

        /// <summary>Built-in Open-side words recognized without any configured SideSynonym - same set
        /// NormalizeSide always checks first. Shared with TryKeywordFallback so both paths agree on what
        /// counts as an unambiguous "this is an Open" word.</summary>
        private static readonly string[] BuiltInSideWords = ["long", "short", "buy", "sell"];

        /// <summary>Tries every enabled template in `templates`, in Order, returning the first match - "erste
        /// passende Vorlage gewinnt" (AC #3). Disabled templates and templates with a structurally invalid
        /// Pattern are silently skipped (never fatal to the overall ingest). NoMatch when nothing matched.</summary>
        public static TelegramParseResult TryParse(string text, IReadOnlyList<TelegramTemplateDefinition> templates, TelegramNormalizationRules rules)
        {
            foreach (var template in templates.Where(x => x.Enabled).OrderBy(x => x.Order))
            {
                var result = TryParseTemplate(text, template, rules);
                if (result.Matched)
                    return result;
            }
            return TelegramParseResult.NoMatch;
        }

        /// <summary>Matches `text` against a single template regardless of its Enabled flag - used directly by
        /// the live-preview/regression-test endpoints, which need a per-template result even for a disabled
        /// or not-yet-saved draft template.</summary>
        public static TelegramParseResult TryParseTemplate(string text, TelegramTemplateDefinition template, TelegramNormalizationRules rules)
        {
            List<(string Name, bool Optional)> placeholders;
            Regex regex;
            try
            {
                var pattern = CompilePattern(template.Pattern, out placeholders);
                regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);
            }
            catch (FormatException ex)
            {
                return TelegramParseResult.NoMatch with { TemplateName = template.Name, Error = ex.Message };
            }

            var match = regex.Match(text ?? "");
            if (!match.Success)
                return TelegramParseResult.NoMatch with { TemplateName = template.Name };

            // Distinct by name - a placeholder is only "optional" overall if every occurrence of it was
            // (in practice a name never repeats within one template, but this keeps the lookup well-defined
            // either way).
            var byName = placeholders
                .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.All(x => x.Optional), StringComparer.OrdinalIgnoreCase);

            string? Captured(string name)
            {
                var group = match.Groups[name];
                return group.Success && group.Value.Length > 0 ? group.Value : null;
            }

            bool IsOptional(string name) => byName.TryGetValue(name, out var optional) && optional;

            var rawSymbol = Captured("symbol");
            var rawSide = Captured("side");
            var rawEntry = Captured("entry");
            var rawTp = Captured("tp");
            var rawSl = Captured("sl");
            var rawQtyPercent = Captured("qtyPercent");
            var rawLeverage = Captured("leverage");
            var rawRef = Captured("ref");

            string? symbol = rawSymbol != null ? NormalizeSymbol(rawSymbol, rules) : null;
            if (byName.ContainsKey("symbol") && !IsOptional("symbol") && symbol == null)
                return TelegramParseResult.NoMatch with { TemplateName = template.Name };

            SharedPositionSide? side = null;
            if (rawSide != null)
            {
                side = NormalizeSide(rawSide, rules);
                if (side == null && !IsOptional("side"))
                    return TelegramParseResult.NoMatch with { TemplateName = template.Name };
            }
            else if (byName.ContainsKey("side") && !IsOptional("side"))
            {
                return TelegramParseResult.NoMatch with { TemplateName = template.Name };
            }

            if (!TryNormalizeDecimal(rawEntry, rules, IsOptional("entry"), out var entry, out var entryFailed) && entryFailed)
                return TelegramParseResult.NoMatch with { TemplateName = template.Name };
            if (!TryNormalizeDecimal(rawTp, rules, IsOptional("tp"), out var tp, out var tpFailed) && tpFailed)
                return TelegramParseResult.NoMatch with { TemplateName = template.Name };
            if (!TryNormalizeDecimal(rawSl, rules, IsOptional("sl"), out var sl, out var slFailed) && slFailed)
                return TelegramParseResult.NoMatch with { TemplateName = template.Name };

            var qtyPercentRaw = rawQtyPercent?.TrimEnd('%');
            if (!TryNormalizeDecimal(qtyPercentRaw, rules, IsOptional("qtyPercent"), out var qtyPercent, out var qtyFailed) && qtyFailed)
                return TelegramParseResult.NoMatch with { TemplateName = template.Name };

            if (!TryNormalizeDecimal(rawLeverage, rules, IsOptional("leverage"), out var leverage, out var leverageFailed) && leverageFailed)
                return TelegramParseResult.NoMatch with { TemplateName = template.Name };

            var confidence = ComputeConfidence(byName, match);

            return new TelegramParseResult(
                Matched: true,
                TemplateName: template.Name,
                Action: template.Action,
                Symbol: symbol,
                Side: side,
                Entry: entry,
                Tp: tp,
                Sl: sl,
                Qty: qtyPercent != null ? new QtySpec(QtySpecMode.Percent, qtyPercent) : null,
                Ref: rawRef?.Trim(),
                Confidence: confidence,
                Leverage: leverage);
        }

        /// <summary>TG-6 error tolerance: when no template matched at all, tries to still recognize an
        /// unambiguous Open/Close intent from bare keywords - a single configured Symbol alias found in the
        /// text (word-boundary match, case-insensitive) plus exactly one of "an Open-side word/synonym" or
        /// "a configured Close keyword" (never both - that's a contradiction, never guessed). Deliberately
        /// only matches against the source's own curated SymbolAliases/SideSynonyms/CloseKeywords, never a
        /// free-form "looks like a ticker" heuristic - false positives here place real orders. Confidence is
        /// fixed at 0.5, below ComputeConfidence's 0.7 floor for any real template hit, so this path is always
        /// distinguishable in the journal/preview. Caller (TelegramSignalSource) only invokes this when the
        /// source has opted in (TelegramNormalizationRules.KeywordFallbackEnabled) and TryParse already
        /// returned no match.</summary>
        public static TelegramParseResult TryKeywordFallback(string text, TelegramNormalizationRules rules)
        {
            text ??= "";

            var matchedSymbols = rules.SymbolAliases
                .Where(kv => Regex.IsMatch(text, $@"\b{Regex.Escape(kv.Key)}\b", RegexOptions.IgnoreCase))
                .Select(kv => kv.Value.ToUpperInvariant())
                .Distinct()
                .ToList();
            if (matchedSymbols.Count != 1)
                return TelegramParseResult.NoMatch;

            var openWords = BuiltInSideWords.Concat(rules.SideSynonyms.Keys);
            var matchedSides = openWords
                .Where(w => Regex.IsMatch(text, $@"\b{Regex.Escape(w)}\b", RegexOptions.IgnoreCase))
                .Select(w => NormalizeSide(w, rules))
                .Where(s => s != null)
                .Distinct()
                .ToList();
            var isCloseKeywordPresent = rules.CloseKeywords.Any(k => Regex.IsMatch(text, $@"\b{Regex.Escape(k)}\b", RegexOptions.IgnoreCase));

            var isOpenCandidate = matchedSides.Count == 1;
            if (isOpenCandidate == isCloseKeywordPresent)
                // Neither recognized, or both at once (contradictory message) - never guess.
                return TelegramParseResult.NoMatch;

            return isOpenCandidate
                ? new TelegramParseResult(true, "Keyword fallback", SignalAction.Open, matchedSymbols[0], matchedSides[0], null, null, null, null, null, 0.5m)
                : new TelegramParseResult(true, "Keyword fallback", SignalAction.Close, matchedSymbols[0], null, null, null, null, null, null, 0.5m);
        }

        /// <summary>1.0 when the template's Pattern has no optional placeholders (or all of them matched);
        /// otherwise 0.7 + 0.3 * (matched optional placeholders / total optional placeholders) - a structural
        /// hit missing only "extras" like TP/SL is still a confident match, never below 0.7 (see the TG-3
        /// plan's Design-Entscheidung #3 for the reasoning - this exact formula isn't dictated by the
        /// acceptance criteria, only that it must be "abgestuft").</summary>
        private static decimal ComputeConfidence(Dictionary<string, bool> byName, Match match)
        {
            var optionalNames = byName.Where(x => x.Value).Select(x => x.Key).ToList();
            if (optionalNames.Count == 0)
                return 1.0m;

            var matchedOptional = optionalNames.Count(name => match.Groups[name].Success && match.Groups[name].Value.Length > 0);
            return 0.7m + 0.3m * matchedOptional / optionalNames.Count;
        }

        private static string? NormalizeSymbol(string raw, TelegramNormalizationRules rules)
        {
            var upper = raw.Trim().ToUpperInvariant();
            return rules.SymbolAliases.TryGetValue(upper, out var alias) ? alias.ToUpperInvariant() : upper;
        }

        private static SharedPositionSide? NormalizeSide(string raw, TelegramNormalizationRules rules)
        {
            var trimmed = raw.Trim();
            if (string.Equals(trimmed, "long", StringComparison.OrdinalIgnoreCase) || string.Equals(trimmed, "buy", StringComparison.OrdinalIgnoreCase))
                return SharedPositionSide.Long;
            if (string.Equals(trimmed, "short", StringComparison.OrdinalIgnoreCase) || string.Equals(trimmed, "sell", StringComparison.OrdinalIgnoreCase))
                return SharedPositionSide.Short;

            if (rules.SideSynonyms.TryGetValue(trimmed, out var mapped))
            {
                if (string.Equals(mapped, "Long", StringComparison.OrdinalIgnoreCase)) return SharedPositionSide.Long;
                if (string.Equals(mapped, "Short", StringComparison.OrdinalIgnoreCase)) return SharedPositionSide.Short;
            }
            return null;
        }

        /// <summary>Returns true (with `value` set) on a successful parse or a legitimately-absent optional
        /// field; `failed` is only true when a value WAS captured but couldn't be parsed as a number - the
        /// one case that should fail the whole template match rather than just leaving the field null.</summary>
        private static bool TryNormalizeDecimal(string? raw, TelegramNormalizationRules rules, bool optional, out decimal? value, out bool failed)
        {
            value = null;
            failed = false;
            if (raw == null)
                return true;

            var cleaned = rules.DecimalComma
                ? raw.Replace(".", "").Replace(",", ".")
                : raw.Replace(",", "");

            if (decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            {
                value = parsed;
                return true;
            }

            failed = true;
            return false;
        }

        /// <summary>Compiles a template Pattern into an anchored (^...$) regex, tracking every placeholder
        /// declared (and whether it sits inside an optional [ ] segment) so TryParseTemplate can tell a
        /// required miss from an optional one. Throws FormatException on unbalanced { } or [ ] - callers
        /// convert that into a per-template Error rather than letting it propagate.</summary>
        private static string CompilePattern(string pattern, out List<(string Name, bool Optional)> placeholders)
        {
            // A leading/trailing newline is easy to pick up unnoticed from the Pattern textarea (Enter after
            // the last line, or a copy-paste with a trailing blank line) and would otherwise compile to a
            // dangling \s+ right against the ^/$ anchors - requiring whitespace the real message never has,
            // so the template silently never matches again. Outer whitespace never carries matching intent.
            pattern = pattern.Trim();

            placeholders = new List<(string, bool)>();
            var sb = new StringBuilder("^");
            CompileSegment(pattern, 0, pattern.Length, sb, placeholders, optional: false);
            sb.Append('$');
            return sb.ToString();
        }

        private static void CompileSegment(string pattern, int start, int end, StringBuilder sb, List<(string Name, bool Optional)> placeholders, bool optional)
        {
            var literal = new StringBuilder();
            void FlushLiteral()
            {
                if (literal.Length == 0)
                    return;
                sb.Append(EscapeLiteralWithTolerantWhitespace(literal.ToString()));
                literal.Clear();
            }

            var i = start;
            while (i < end)
            {
                var c = pattern[i];
                if (c == '{')
                {
                    var close = pattern.IndexOf('}', i, end - i);
                    if (close < 0)
                        throw new FormatException($"Unbalanced '{{' at position {i}");
                    FlushLiteral();
                    var name = pattern.Substring(i + 1, close - i - 1).Trim();
                    if (!PlaceholderRegexFragments.TryGetValue(name, out var fragment))
                        throw new FormatException($"Unknown placeholder '{{{name}}}'");
                    placeholders.Add((name, optional));
                    sb.Append("(?<").Append(name).Append('>').Append(fragment).Append(')');
                    i = close + 1;
                }
                else if (c == '[')
                {
                    var close = pattern.IndexOf(']', i, end - i);
                    if (close < 0)
                        throw new FormatException($"Unbalanced '[' at position {i}");
                    FlushLiteral();
                    sb.Append("(?:");
                    CompileSegment(pattern, i + 1, close, sb, placeholders, optional: true);
                    sb.Append(")?");
                    i = close + 1;
                }
                else if (c == ']')
                {
                    throw new FormatException($"Unbalanced ']' at position {i}");
                }
                else
                {
                    literal.Append(c);
                    i++;
                }
            }
            FlushLiteral();
        }

        private static string EscapeLiteralWithTolerantWhitespace(string text)
        {
            var sb = new StringBuilder();
            var i = 0;
            while (i < text.Length)
            {
                if (char.IsWhiteSpace(text[i]))
                {
                    sb.Append(@"\s+");
                    while (i < text.Length && char.IsWhiteSpace(text[i]))
                        i++;
                }
                else
                {
                    sb.Append(Regex.Escape(text[i].ToString()));
                    i++;
                }
            }
            return sb.ToString();
        }
    }
}
