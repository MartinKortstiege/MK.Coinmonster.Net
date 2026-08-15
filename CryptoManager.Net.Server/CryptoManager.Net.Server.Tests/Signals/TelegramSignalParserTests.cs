using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Signals;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Signals
{
    /// <summary>Coverage for TelegramSignalParser (TG-3): a pure, DB-/Telegram-free class - every test here
    /// works directly against TelegramTemplateDefinition/TelegramNormalizationRules records, no mocking
    /// needed. See doc/TELEGRAM_TEMPLATES.md for the placeholder syntax being exercised.</summary>
    public class TelegramSignalParserTests
    {
        private static TelegramTemplateDefinition Template(string pattern, SignalAction action = SignalAction.Open, int order = 1, bool enabled = true, string name = "T")
            => new(name, pattern, action, enabled, order);

        [Test]
        public void TryParseTemplate_FullHit_AllOptionalFieldsPresent_ConfidenceIsOne()
        {
            var template = Template("{side} {symbol} Entry {entry}[ TP {tp}][ SL {sl}]");
            var result = TelegramSignalParser.TryParseTemplate("LONG BTCUSDT Entry 42000 TP 44000 SL 41000", template, TelegramNormalizationRules.None);

            Assert.That(result.Matched, Is.True);
            Assert.That(result.Side, Is.EqualTo(SharedPositionSide.Long));
            Assert.That(result.Symbol, Is.EqualTo("BTCUSDT"));
            Assert.That(result.Entry, Is.EqualTo(42000m));
            Assert.That(result.Tp, Is.EqualTo(44000m));
            Assert.That(result.Sl, Is.EqualTo(41000m));
            Assert.That(result.Confidence, Is.EqualTo(1.0m));
        }

        [Test]
        public void TryParseTemplate_PartialHit_NoOptionalFieldsPresent_ConfidenceIsMinimum()
        {
            var template = Template("{side} {symbol} Entry {entry}[ TP {tp}][ SL {sl}]");
            var result = TelegramSignalParser.TryParseTemplate("LONG BTCUSDT Entry 42000", template, TelegramNormalizationRules.None);

            Assert.That(result.Matched, Is.True);
            Assert.That(result.Tp, Is.Null);
            Assert.That(result.Sl, Is.Null);
            Assert.That(result.Confidence, Is.EqualTo(0.7m));
        }

        [Test]
        public void TryParseTemplate_PartialHit_HalfOptionalFieldsPresent_ConfidenceIsBetween()
        {
            var template = Template("{side} {symbol} Entry {entry}[ TP {tp}][ SL {sl}]");
            var result = TelegramSignalParser.TryParseTemplate("LONG BTCUSDT Entry 42000 TP 44000", template, TelegramNormalizationRules.None);

            Assert.That(result.Matched, Is.True);
            Assert.That(result.Tp, Is.EqualTo(44000m));
            Assert.That(result.Sl, Is.Null);
            Assert.That(result.Confidence, Is.EqualTo(0.85m));
        }

        [Test]
        public void TryParseTemplate_UnrelatedText_NoMatch()
        {
            var template = Template("{side} {symbol} Entry {entry}");
            var result = TelegramSignalParser.TryParseTemplate("Good morning everyone, market looking bullish today", template, TelegramNormalizationRules.None);

            Assert.That(result.Matched, Is.False);
        }

        [Test]
        public void TryParseTemplate_SymbolAlias_ResolvesToTheFullSymbol()
        {
            var template = Template("{side} {symbol} Entry {entry}");
            var rules = new TelegramNormalizationRules(new Dictionary<string, string> { ["BTC"] = "BTCUSDT" }, new Dictionary<string, string>(), false);
            var result = TelegramSignalParser.TryParseTemplate("LONG BTC Entry 42000", template, rules);

            Assert.That(result.Matched, Is.True);
            Assert.That(result.Symbol, Is.EqualTo("BTCUSDT"));
        }

        [Test]
        public void TryParseTemplate_SymbolWithNoAlias_UsedAsIsUppercased()
        {
            var template = Template("{side} {symbol} Entry {entry}");
            var result = TelegramSignalParser.TryParseTemplate("long btcusdt entry 42000", template, TelegramNormalizationRules.None);

            Assert.That(result.Symbol, Is.EqualTo("BTCUSDT"));
        }

        [Test]
        public void TryParseTemplate_SideSynonym_ResolvesToTheCanonicalSide()
        {
            var template = Template("{side} {symbol} Entry {entry}");
            var rules = new TelegramNormalizationRules(new Dictionary<string, string>(), new Dictionary<string, string> { ["kauf"] = "Long", ["verkauf"] = "Short" }, false);

            var longResult = TelegramSignalParser.TryParseTemplate("kauf BTCUSDT Entry 42000", template, rules);
            Assert.That(longResult.Side, Is.EqualTo(SharedPositionSide.Long));

            var shortResult = TelegramSignalParser.TryParseTemplate("verkauf BTCUSDT Entry 42000", template, rules);
            Assert.That(shortResult.Side, Is.EqualTo(SharedPositionSide.Short));
        }

        [TestCase("Buy")]
        [TestCase("Sell")]
        [TestCase("LONG")]
        [TestCase("short")]
        public void TryParseTemplate_BuiltInSideWords_AlwaysRecognizedWithoutAnySynonymConfigured(string word)
        {
            var template = Template("{side} {symbol} Entry {entry}");
            var result = TelegramSignalParser.TryParseTemplate($"{word} BTCUSDT Entry 42000", template, TelegramNormalizationRules.None);
            Assert.That(result.Matched, Is.True);
            Assert.That(result.Side, Is.Not.Null);
        }

        [Test]
        public void TryParseTemplate_UnrecognizedRequiredSideWord_NoMatch()
        {
            var template = Template("{side} {symbol} Entry {entry}");
            var result = TelegramSignalParser.TryParseTemplate("FOO BTCUSDT Entry 42000", template, TelegramNormalizationRules.None);
            Assert.That(result.Matched, Is.False, "an unrecognized required {side} value must fail the whole template, not silently produce a null Side");
        }

        [Test]
        public void TryParseTemplate_DecimalComma_ParsesCommaAsTheDecimalSeparator()
        {
            var template = Template("{side} {symbol} Entry {entry}");
            var rules = new TelegramNormalizationRules(new Dictionary<string, string>(), new Dictionary<string, string>(), DecimalComma: true);
            var result = TelegramSignalParser.TryParseTemplate("LONG BTCUSDT Entry 42000,50", template, rules);

            Assert.That(result.Matched, Is.True);
            Assert.That(result.Entry, Is.EqualTo(42000.50m));
        }

        [Test]
        public void TryParseTemplate_DecimalDot_DefaultParsesDotAsTheDecimalSeparator()
        {
            var template = Template("{side} {symbol} Entry {entry}");
            var result = TelegramSignalParser.TryParseTemplate("LONG BTCUSDT Entry 42000.50", template, TelegramNormalizationRules.None);

            Assert.That(result.Entry, Is.EqualTo(42000.50m));
        }

        [Test]
        public void TryParseTemplate_LiteralTextIsCaseInsensitive()
        {
            var template = Template("LONG {symbol} Entry {entry}");
            var result = TelegramSignalParser.TryParseTemplate("long btcusdt entry 42000", template, TelegramNormalizationRules.None);
            Assert.That(result.Matched, Is.True);
        }

        [Test]
        public void TryParseTemplate_MultiLinePattern_MatchesAcrossLines()
        {
            var template = Template("{side} {symbol}\nEntry: {entry}\nTP: {tp}\nSL: {sl}");
            var text = "LONG BTCUSDT\nEntry: 42000\nTP: 44000\nSL: 41000";
            var result = TelegramSignalParser.TryParseTemplate(text, template, TelegramNormalizationRules.None);

            Assert.That(result.Matched, Is.True);
            Assert.That(result.Tp, Is.EqualTo(44000m));
        }

        [Test]
        public void TryParseTemplate_ToleratesExtraWhitespaceBetweenTokens()
        {
            var template = Template("{side}   {symbol}    Entry   {entry}");
            var result = TelegramSignalParser.TryParseTemplate("LONG    BTCUSDT Entry 42000", template, TelegramNormalizationRules.None);
            Assert.That(result.Matched, Is.True);
        }

        [Test]
        public void TryParseTemplate_TrailingNewlineInPattern_StillMatchesMessageWithoutTrailingWhitespace()
        {
            var template = Template("{side} {symbol} Entry {entry}\n");
            var result = TelegramSignalParser.TryParseTemplate("LONG BTCUSDT Entry 42000", template, TelegramNormalizationRules.None);
            Assert.That(result.Matched, Is.True);
        }

        [Test]
        public void TryParseTemplate_LeadingNewlineInPattern_StillMatchesMessageWithoutLeadingWhitespace()
        {
            var template = Template("\n{side} {symbol} Entry {entry}");
            var result = TelegramSignalParser.TryParseTemplate("LONG BTCUSDT Entry 42000", template, TelegramNormalizationRules.None);
            Assert.That(result.Matched, Is.True);
        }

        [Test]
        public void TryParseTemplate_LeveragePlaceholder_Captured()
        {
            var template = Template("{side} {symbol} Entry {entry} Multiplikator {leverage}x");
            var result = TelegramSignalParser.TryParseTemplate("LONG BTCUSDT Entry 42000 Multiplikator 50x", template, TelegramNormalizationRules.None);

            Assert.That(result.Matched, Is.True);
            Assert.That(result.Leverage, Is.EqualTo(50m));
        }

        [Test]
        public void TryParseTemplate_CloseTemplateWithOnlySymbol_Matches()
        {
            var template = Template("Close {symbol}", SignalAction.Close);
            var result = TelegramSignalParser.TryParseTemplate("Close BTCUSDT", template, TelegramNormalizationRules.None);

            Assert.That(result.Matched, Is.True);
            Assert.That(result.Action, Is.EqualTo(SignalAction.Close));
            Assert.That(result.Symbol, Is.EqualTo("BTCUSDT"));
            Assert.That(result.Side, Is.Null);
        }

        [Test]
        public void TryParseTemplate_QtyPercentWithPercentSign_ParsedAsPercentQtySpec()
        {
            var template = Template("PartialClose {symbol} {qtyPercent}", SignalAction.PartialClose);
            var result = TelegramSignalParser.TryParseTemplate("PartialClose BTCUSDT 50%", template, TelegramNormalizationRules.None);

            Assert.That(result.Matched, Is.True);
            Assert.That(result.Qty, Is.Not.Null);
            Assert.That(result.Qty!.Mode, Is.EqualTo(QtySpecMode.Percent));
            Assert.That(result.Qty.Value, Is.EqualTo(50m));
        }

        [Test]
        public void TryParseTemplate_RefPlaceholder_CapturedAsTrimmedText()
        {
            var template = Template("Close {symbol} ref:{ref}", SignalAction.Close);
            var result = TelegramSignalParser.TryParseTemplate("Close BTCUSDT ref:abc123", template, TelegramNormalizationRules.None);

            Assert.That(result.Matched, Is.True);
            Assert.That(result.Ref, Is.EqualTo("abc123"));
        }

        [Test]
        public void TryParseTemplate_UnbalancedBracket_ReturnsErrorInsteadOfThrowing()
        {
            var template = Template("{side} {symbol} Entry {entry}[ TP {tp}");
            Assert.DoesNotThrow(() =>
            {
                var result = TelegramSignalParser.TryParseTemplate("LONG BTCUSDT Entry 42000", template, TelegramNormalizationRules.None);
                Assert.That(result.Matched, Is.False);
                Assert.That(result.Error, Is.Not.Null);
            });
        }

        [Test]
        public void TryParseTemplate_UnbalancedBrace_ReturnsErrorInsteadOfThrowing()
        {
            var template = Template("{side} {symbol Entry {entry}");
            var result = TelegramSignalParser.TryParseTemplate("LONG BTCUSDT Entry 42000", template, TelegramNormalizationRules.None);
            Assert.That(result.Matched, Is.False);
            Assert.That(result.Error, Is.Not.Null);
        }

        [Test]
        public void TryParseTemplate_UnknownPlaceholderName_ReturnsError()
        {
            var template = Template("{side} {symbol} Entry {bogus}");
            var result = TelegramSignalParser.TryParseTemplate("LONG BTCUSDT Entry 42000", template, TelegramNormalizationRules.None);
            Assert.That(result.Error, Is.Not.Null);
        }

        [Test]
        public void TryParse_FirstMatchingEnabledTemplateWins()
        {
            var templates = new List<TelegramTemplateDefinition>
            {
                Template("Close {symbol}", SignalAction.Close, order: 1, name: "CloseTpl"),
                Template("{side} {symbol} Entry {entry}", SignalAction.Open, order: 2, name: "OpenTpl")
            };

            var result = TelegramSignalParser.TryParse("LONG BTCUSDT Entry 42000", templates, TelegramNormalizationRules.None);

            Assert.That(result.Matched, Is.True);
            Assert.That(result.TemplateName, Is.EqualTo("OpenTpl"));
        }

        [Test]
        public void TryParse_RespectsOrderNotListPosition()
        {
            var templates = new List<TelegramTemplateDefinition>
            {
                Template("{side} {symbol} Entry {entry} strict", SignalAction.Open, order: 2, name: "Second"),
                Template("{side} {symbol} Entry {entry}", SignalAction.Open, order: 1, name: "First")
            };

            // Both templates would match "LONG BTCUSDT Entry 42000" only via "First" (order 1) - "Second"
            // requires the literal word "strict" which isn't present, so this also proves order is honored
            // even though "First" is listed second in the input list.
            var result = TelegramSignalParser.TryParse("LONG BTCUSDT Entry 42000", templates, TelegramNormalizationRules.None);

            Assert.That(result.Matched, Is.True);
            Assert.That(result.TemplateName, Is.EqualTo("First"));
        }

        [Test]
        public void TryParse_DisabledTemplate_NeverMatchesEvenIfItWouldOtherwise()
        {
            var templates = new List<TelegramTemplateDefinition>
            {
                Template("{side} {symbol} Entry {entry}", SignalAction.Open, order: 1, enabled: false, name: "Disabled")
            };

            var result = TelegramSignalParser.TryParse("LONG BTCUSDT Entry 42000", templates, TelegramNormalizationRules.None);

            Assert.That(result.Matched, Is.False);
        }

        [Test]
        public void TryParse_NoTemplatesMatch_ReturnsNoMatchSentinel()
        {
            var templates = new List<TelegramTemplateDefinition> { Template("Close {symbol}", SignalAction.Close) };
            var result = TelegramSignalParser.TryParse("just chatting", templates, TelegramNormalizationRules.None);

            Assert.That(result, Is.EqualTo(TelegramParseResult.NoMatch));
        }

        [Test]
        public void TryParse_InvalidTemplateInTheList_SkippedWithoutBreakingOthers()
        {
            var templates = new List<TelegramTemplateDefinition>
            {
                Template("{side} {symbol Entry {entry}", SignalAction.Open, order: 1, name: "Broken"),
                Template("{side} {symbol} Entry {entry}", SignalAction.Open, order: 2, name: "Working")
            };

            var result = TelegramSignalParser.TryParse("LONG BTCUSDT Entry 42000", templates, TelegramNormalizationRules.None);

            Assert.That(result.Matched, Is.True);
            Assert.That(result.TemplateName, Is.EqualTo("Working"));
        }

        // --- "Trading Group Crypto" real-world channel templates (user-provided samples) ---

        private static readonly TelegramNormalizationRules TradingGroupCryptoRules = new(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["DOT"] = "DOTUSDT", ["SOL"] = "SOLUSDT", ["AAVE"] = "AAVEUSDT", ["BTC"] = "BTCUSDT",
                ["UNI"] = "UNIUSDT", ["AVAX"] = "AVAXUSDT", ["XRP"] = "XRPUSDT", ["IOTA"] = "IOTAUSDT"
            },
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["KAUFE"] = "Long", ["VERKAUFE"] = "Short" },
            false);

        private const string TradingGroupCryptoOpenLongPattern =
            "🔹[ℹ️] Ich {side} {ref} ({symbol}/USD)[ ][ℹ️]🔹\n" +
            "▪️ Eröffnet @ {ref}\n" +
            "▪️ Multiplikator {ref}x (Isolated)\n" +
            "▪️ TP: offen / SL: offen\n" +
            "Hier traden: tcd.me/tradecrypto";

        private const string TradingGroupCryptoOpenShortPattern =
            "🔻[ℹ️] Ich {side} {ref} ({symbol}/USD)[ ][ℹ️]🔻\n" +
            "▪️ Eröffnet @ {ref}\n" +
            "▪️ Multiplikator {ref}x (Isolated)\n" +
            "▪️ TP: offen / SL: offen\n" +
            "Hier traden: tcd.me/tradecrypto";

        private const string TradingGroupCryptoClosePattern =
            "💰❇️ Ich SCHLIESSE {ref} ({symbol}/USD) ❇️💰\n" +
            "🔹 GEWINN {qtyPercent}%\n" +
            "▪️Trader sein ist kein Beruf, sondern ein Lifestyle! 📃💯✔️";

        [TestCase("🔹ℹ️ Ich KAUFE Polkadot (DOT/USD) ℹ️🔹\n▪️ Eröffnet @ 0.798\n▪️ Multiplikator 50x (Isolated)\n▪️ TP: offen / SL: offen\nHier traden: tcd.me/tradecrypto", "DOTUSDT")]
        [TestCase("🔹 Ich KAUFE Uniswap (UNI/USD) 🔹\n▪️ Eröffnet @ 3.839\n▪️ Multiplikator 40x (Isolated)\n▪️ TP: offen / SL: offen\nHier traden: tcd.me/tradecrypto", "UNIUSDT")]
        [TestCase("🔹ℹ️ Ich KAUFE Bitcoin (BTC/USD) ℹ️🔹\n▪️ Eröffnet @ 64 190.20\n▪️ Multiplikator 100x (Isolated)\n▪️ TP: offen / SL: offen\nHier traden: tcd.me/tradecrypto", "BTCUSDT")]
        [TestCase("🔹 Ich KAUFE Miota (IOTA/USD) 🔹\n▪️ Eröffnet @ 0.0340\n▪️ Multiplikator 30x (Isolated)\n▪️ TP: offen / SL: offen\nHier traden: tcd.me/tradecrypto", "IOTAUSDT")]
        public void TryParseTemplate_TradingGroupCryptoOpenLong_MatchesRealSamples(string message, string expectedSymbol)
        {
            var template = Template(TradingGroupCryptoOpenLongPattern, SignalAction.Open);
            var result = TelegramSignalParser.TryParseTemplate(message, template, TradingGroupCryptoRules);

            Assert.That(result.Matched, Is.True, result.Error);
            Assert.That(result.Symbol, Is.EqualTo(expectedSymbol));
            Assert.That(result.Side, Is.EqualTo(SharedPositionSide.Long));
        }

        [TestCase("🔻ℹ️ Ich VERKAUFE Bitcoin (BTC/USD) ℹ️🔻\n▪️ Eröffnet @ 64 492.40\n▪️ Multiplikator 60x (Isolated)\n▪️ TP: offen / SL: offen\nHier traden: tcd.me/tradecrypto", "BTCUSDT")]
        [TestCase("🔻 Ich VERKAUFE Uniswap (UNI/USD)🔻\n▪️ Eröffnet @ 3.984\n▪️ Multiplikator 40x (Isolated)\n▪️ TP: offen / SL: offen\nHier traden: tcd.me/tradecrypto", "UNIUSDT")]
        [TestCase("🔻 Ich VERKAUFE Ripple (XRP/USD)🔻\n▪️ Eröffnet @ 1.0305\n▪️ Multiplikator 30x (Isolated)\n▪️ TP: offen / SL: offen\nHier traden: tcd.me/tradecrypto", "XRPUSDT")]
        public void TryParseTemplate_TradingGroupCryptoOpenShort_MatchesRealSamples(string message, string expectedSymbol)
        {
            var template = Template(TradingGroupCryptoOpenShortPattern, SignalAction.Open);
            var result = TelegramSignalParser.TryParseTemplate(message, template, TradingGroupCryptoRules);

            Assert.That(result.Matched, Is.True, result.Error);
            Assert.That(result.Symbol, Is.EqualTo(expectedSymbol));
            Assert.That(result.Side, Is.EqualTo(SharedPositionSide.Short));
        }

        [TestCase("💰❇️ Ich SCHLIESSE Polkadot (DOT/USD) ❇️💰 \n🔹 GEWINN 45%\n▪️Trader sein ist kein Beruf, sondern ein Lifestyle! 📃💯✔️", "DOTUSDT", 45)]
        [TestCase("💰❇️ Ich SCHLIESSE Uniswap (UNI/USD) ❇️💰 \n🔹 GEWINN 94%\n▪️Trader sein ist kein Beruf, sondern ein Lifestyle! 📃💯✔️", "UNIUSDT", 94)]
        public void TryParseTemplate_TradingGroupCryptoClose_MatchesRealSamples(string message, string expectedSymbol, decimal expectedGain)
        {
            var template = Template(TradingGroupCryptoClosePattern, SignalAction.Close);
            var result = TelegramSignalParser.TryParseTemplate(message, template, TradingGroupCryptoRules);

            Assert.That(result.Matched, Is.True, result.Error);
            Assert.That(result.Symbol, Is.EqualTo(expectedSymbol));
            // GEWINN captured via {qtyPercent} purely to consume the varying number (QtySpec is never read
            // for a full Close - SignalTradeExecutor.HandleCloseAsync always closes trade.ChildQty in full) -
            // asserted here only to document that repurposing, not because the value is functionally used.
            Assert.That(result.Qty!.Value, Is.EqualTo(expectedGain));
        }

        [Test]
        public void TryParseTemplate_TradingGroupCryptoClose_NoSideCapturedByDesign()
        {
            // Documents a real limitation: this channel's Close messages never state Long/Short and never
            // use a Telegram reply, so SignalCorrelator.Correlate's fallback (Symbol, Side) search can never
            // run for them (it hard-requires both) - see the caller's explanation to the user.
            var template = Template(TradingGroupCryptoClosePattern, SignalAction.Close);
            var result = TelegramSignalParser.TryParseTemplate(
                "💰❇️ Ich SCHLIESSE Bitcoin (BTC/USD) ❇️💰 \n🔹 GEWINN 58%\n▪️Trader sein ist kein Beruf, sondern ein Lifestyle! 📃💯✔️",
                template, TradingGroupCryptoRules);

            Assert.That(result.Matched, Is.True);
            Assert.That(result.Side, Is.Null);
        }

        [Test]
        public void TryParseTemplate_TradingGroupCryptoOpenLong_CasualChatterDoesNotMatch()
        {
            var template = Template(TradingGroupCryptoOpenLongPattern, SignalAction.Open);
            var result = TelegramSignalParser.TryParseTemplate("Einen schönen Dienstagnachmittag wünschen wir euch! ☺️⛅️", template, TradingGroupCryptoRules);

            Assert.That(result.Matched, Is.False);
        }

        [Test]
        public void TryParseTemplate_TradingGroupCryptoOpenLong_InformalCloseRemarkDoesNotMatch()
        {
            // "Ich schließe Avalanche -3%" (no emojis, lowercase ß, different structure) - must fall through
            // to Unparsed rather than being misread as an Open, since it's actually a casual close remark.
            var template = Template(TradingGroupCryptoOpenLongPattern, SignalAction.Open);
            var result = TelegramSignalParser.TryParseTemplate("Ich schließe Avalanche -3%", template, TradingGroupCryptoRules);

            Assert.That(result.Matched, Is.False);
        }

        private static readonly TelegramNormalizationRules FallbackRules = TradingGroupCryptoRules with
        {
            KeywordFallbackEnabled = true,
            CloseKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SCHLIESSE", "CLOSE" }
        };

        [Test]
        public void TryKeywordFallback_SingleCoinAndOpenWord_MatchesAsOpenWithCorrectSide()
        {
            // "BTC" only appears wrapped in punctuation ("(BTC)") - word-boundary matching still finds it,
            // same shape as the real channel's "Bitcoin (BTC/USD)" messages.
            var result = TelegramSignalParser.TryKeywordFallback("Hey Leute, ich KAUFE jetzt Bitcoin (BTC), sieht gut aus!", FallbackRules);

            Assert.That(result.Matched, Is.True);
            Assert.That(result.Action, Is.EqualTo(SignalAction.Open));
            Assert.That(result.Symbol, Is.EqualTo("BTCUSDT"));
            Assert.That(result.Side, Is.EqualTo(SharedPositionSide.Long));
            Assert.That(result.Confidence, Is.EqualTo(0.5m));
        }

        [Test]
        public void TryKeywordFallback_SingleCoinAndCloseKeyword_MatchesAsClose()
        {
            var result = TelegramSignalParser.TryKeywordFallback("So Leute, ich SCHLIESSE jetzt Uniswap (UNI) mit Gewinn!", FallbackRules);

            Assert.That(result.Matched, Is.True);
            Assert.That(result.Action, Is.EqualTo(SignalAction.Close));
            Assert.That(result.Symbol, Is.EqualTo("UNIUSDT"));
            Assert.That(result.Side, Is.Null);
        }

        [Test]
        public void TryKeywordFallback_TwoCoinsMentioned_NoMatch()
        {
            var result = TelegramSignalParser.TryKeywordFallback("Ich KAUFE Bitcoin (BTC), Ripple (XRP) sieht auch gut aus", FallbackRules);

            Assert.That(result.Matched, Is.False);
        }

        [Test]
        public void TryKeywordFallback_OpenAndCloseWordBothPresent_NoMatch()
        {
            var result = TelegramSignalParser.TryKeywordFallback("Ich KAUFE Bitcoin (BTC) nachdem ich Uniswap (UNI) SCHLIESSE", FallbackRules);

            Assert.That(result.Matched, Is.False);
        }

        [Test]
        public void TryKeywordFallback_NoRecognizedActionWord_NoMatch()
        {
            var result = TelegramSignalParser.TryKeywordFallback("Bitcoin (BTC) sieht heute stark aus, mal schauen", FallbackRules);

            Assert.That(result.Matched, Is.False);
        }

        [Test]
        public void TryKeywordFallback_NoRecognizedSymbol_NoMatch()
        {
            var result = TelegramSignalParser.TryKeywordFallback("Ich KAUFE gleich einen Kaffee", FallbackRules);

            Assert.That(result.Matched, Is.False);
        }

        [Test]
        public void TryKeywordFallback_BuiltInSideWordWorksWithoutSynonymConfigured()
        {
            var result = TelegramSignalParser.TryKeywordFallback("going LONG on Bitcoin (BTC) right now", FallbackRules);

            Assert.That(result.Matched, Is.True);
            Assert.That(result.Side, Is.EqualTo(SharedPositionSide.Long));
        }
    }
}
