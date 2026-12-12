using CryptoManager.Net.Bots.Parameters;

namespace CoinMonsterMaui.Net.Components.Bots
{
    /// <summary>
    /// ⓘ texts of the bot panel (story DCA-5, AK 5). Every configurable field takes its sentence from
    /// <see cref="DcaParameterCatalog"/> - the one source shared with validation and the stage-3 optimizer; only the
    /// panel's own headings (no field of their own) are defined here.
    /// </summary>
    public static class DcaInfoTexts
    {
        public const string Panel = "Ein DCA-Bot eröffnet eine Position und kauft (Long) bzw. verkauft (Short) bei Gegenbewegung in festen Abständen nach. Der Take Profit bezieht sich auf den Durchschnittspreis, schon ein kleiner Rücklauf schließt den Zyklus mit Gewinn.";
        public const string Exchange = "Börse des Bots: in Ausbaustufe 1 jede Börse, die CryptoClients.Net mit USDT-Perpetuals anbietet (Backtest mit deren Perpetual-Kerzen).";
        public const string Pair = "Das USDT-Perpetual muss auf der Börse existieren, sonst erscheint der Hinweis „nicht als Perpetual verfügbar“.";
        public const string InitialMargin = "Eingesetztes Kapital ohne Hebel: Betrag der Basisorder plus aller mittelwertbildenden Orders. Der Regler zeigt den Anteil am verfügbaren Kapital; Änderungen verteilen sich anteilig auf beide Teile.";
        public const string QuickSetup = "Startwerte für kurz-, mittel- oder langfristiges Trading. Übernimmt Aufteilung der Marge, Leiter und Take Profit; Hebel, Margin-Modus, Stop Loss und Risikomanagement bleiben.";
        public const string StartConditions = "Wann und womit ein neuer Zyklus startet: Betrag und Ordertyp der Basisorder.";
        public const string AveragingOrders = "Nachkauf- (Long) bzw. Nachverkauf-Orders (Short), die den Durchschnittspreis bei Gegenbewegung verbessern.";
        public const string Cycle = "Was zwischen zwei Zyklen passiert.";
        public const string TakeProfit = "Schließt die ganze Position mit Gewinn. Der Zielpreis wird nach jeder Füllung neu berechnet.";
        public const string StopLoss = "Begrenzt den Verlust eines Zyklus. Muss vor dem Liquidationspreis liegen.";
        public const string Available = "Kapital, auf das sich der Regler der anfänglichen Marge bezieht. In Ausbaustufe 1 ein frei einstellbares Backtest-Kapital, ab Ausbaustufe 2 das verfügbare Futures-Guthaben des Kontos.";
        public const string BacktestPeriod = "Zeitraum, über den die Konfiguration auf echten 1-Minuten-Perpetual-Kerzen getestet wird (bis 5 Jahre). " +
                                             "Der Zeitraum endet mit der letzten veröffentlichten Tagesdatei des Binance-Archivs, meist gestern.";

        public const string BacktestDataSource = "Backtests rechnen immer mit 1-Minuten-Kerzen und Funding aus dem Binance-Archiv (Monats- und " +
                                                 "Tagesdateien: lückenlos, unveränderlich, Jahre zurück) - auch für Bybit, Bitget usw. Handelsregeln " +
                                                 "(Tick, Mengenschritt, Hebel, Wartungsmarge) und Gebühren kommen von der gewählten Börse. Die Kurse der " +
                                                 "Börsen weichen nur gering ab (BTC im Mittel ~0,005 %, Altcoins etwa ein Tick, einzelne Dochte bis ~0,85 %).";

        public const string ChartCandleSource = "Das Ergebnis wurde mit Binance-Kerzen gerechnet; der Chart zeigt dieselben, damit Füllungen und Dochte " +
                                                "zusammenpassen. Sobald die Konfiguration geändert wird, zeigt er wieder die Kerzen der gewählten Börse.";
        public const string Feasible = "Durchführbar: Die Konfiguration hat keine Fehler. Ob die Kursdaten für den Zeitraum vollständig geladen werden können, prüft der Backtest.";
        public const string RoundingRemainder = "Mengen werden immer auf den Mengenschritt der Börse abgerundet. Dieser Teil der Marge bleibt deshalb ungenutzt.";

        public const string Assumptions = "Annahmen, mit denen der Backtest rechnet. Sie gehören nicht zur Bot-Konfiguration, werden aber mit jedem Lauf gespeichert, weil sie das Ergebnis verändern.";
        public const string Fees = "Maker-Gebühr für ruhende Limit-Orders, Taker-Gebühr für Markt-, Stop- und sofort ausgeführte Orders. Standard: die Standardgebühren (VIP 0) der Börse ohne Kontorabatte, für Börsen ohne hinterlegte Werte 0.02 % / 0.06 %.";
        public const string Slippage = "Ungünstige Preisabweichung von Markt- und Stop-Orders in Basispunkten (1 bp = 0.01 %). Limit-Orders füllen immer zu ihrem Preis.";
        public const string Funding = "Historisch: echte Funding-Zahlungen der Börse (fehlen sie, ohne Funding mit Hinweis). Konstant: feste Rate alle 8 Stunden. Positive Rate: Long zahlt.";
        public const string AccountEquity = "Nur bei Cross: Kontoguthaben, das die Position stützt. Mehr Guthaben schiebt die Liquidation weiter weg. Leer = nur die anfängliche Marge (vorsichtig). Gilt auch für Vorschau und Prüfung im Panel.";
        public const string Intrabar = "Reihenfolge der Preise innerhalb einer 1-Minuten-Kerze. TradingView-Heuristik: zuerst das Extrem näher am Open. Pessimistisch: zuerst das für die Position ungünstige Extrem.";

        public const string Optimize = "Sucht in vielen Backtests automatisch Einstellungen, mit denen der Bot im Zeitraum gut abschneidet. Fest bleiben Paar, " +
                                       "Börse, Marge, Margin-Modus, Richtung und Hebel; alles andere (Basis-Anteil, Nachkäufe, Abdeckung, Multiplikatoren, " +
                                       "Take Profit, Stop Loss, Pump/Dump-Schutz, Wartezeit, wirkende Dynamik-Bausteine an/aus und ihre Zahlen) " +
                                       "variiert der Optimierer in seinen Suchbereichen.";

        public const string OptimizeEffort = "Zahl der Backtests. Die meisten Kandidaten rechnen erst nur auf einem oder zwei Dritteln des Zeitraums " +
                                             "(Successive Halving); nur die besten laufen über den ganzen. Die Dauer ist eine Schätzung für diesen Rechner.";

        public const string OptimizeGoal = "Ausgewogen: Score wie in der Backtest-Liste (Rendite × (1 − Drawdown)). Max. Gewinn: höchste Rendite, der Drawdown " +
                                           "nur als Grenze. Min. Drawdown: kleinster Drawdown unter den Kandidaten mit der Mindestrendite.";

        public const string OptimizeLimits = "Harte Grenzen: Wer sie verletzt, scheidet aus, statt nur schlechter bewertet zu werden. Liquidierte Kandidaten " +
                                             "scheiden immer aus. Wenige Zyklen sind Zufall - die Mindestzahl gilt anteilig auch für die gekürzten Stufen.";

        public const string OptimizeRobustness = "Gegen Überanpassung. Walk-Forward: Die Suche sieht nur die ersten drei Viertel des Zeitraums; die 10 " +
                                                 "besten Ergebnisse werden auf dem letzten Viertel geprüft, und die Rangliste sortiert nach diesem " +
                                                 "Prüfwert. Immer: Jeder Finalist wird zusätzlich auf jedem Viertel einzeln (mit Walk-Forward), mit 4 " +
                                                 "um 2,5–10 % später gestarteten Läufen und mit allen Nachbarn (ein Parameter einen Schritt daneben) " +
                                                 "gerechnet. Eine Liquidation darin wirft ihn raus; der schlechteste Start zählt, und schlechte " +
                                                 "Nachbarn senken den Optimierungswert (Spitzen, die nur mit genau einem Wert funktionieren).";

        public const string OptimizeOptimizationValue = "S = ½ · s₀ + ½ · Mittel der Nachbarn. s₀ ist der schlechteste Score aus dem eigenen und den 4 " +
                                                        "versetzten Starts. Jeder Nachbar zählt höchstens s₀; ein ausgeschlossener (z. B. " +
                                                        "liquidierter) Nachbar zählt −|s₀| − 1. Ein Plateau behält seinen Wert, eine Spitze " +
                                                        "zwischen schlechten Nachbarn verliert bis zur Hälfte.";

        public const string OptimizeDisclaimer = "Die Vergangenheit garantiert nichts: Das Ergebnis gilt nur für diese Datenquelle, dieses Paar und diesen " +
                                                 "Zeitraum. Ein Optimum, das nur hier funktioniert, kann anderswo verlieren.";

        public const string OptimizeTemplate = "Die Konfiguration, die beim Start der Optimierung im Panel stand - genau so gerechnet (nicht auf das Suchraster " +
                                               "gerundet), auf demselben Teil des Zeitraums wie die Kandidaten und mit Walk-Forward auch im Prüfabschnitt. " +
                                               "Sie läuft außerhalb des Budgets und steht auch in der Rangliste, wenn sie gut genug ist.";

        public const string OptimizeCounts = "Je Anzahl mittelwertbildender Orders (MOs) der beste Kandidat: ein platzierter Finalist, sonst der beste Score der " +
                                             "Suche. So sieht man, was die Tiefe der Leiter bringt, auch wenn die Rangliste nur eine Anzahl enthält. Die besten " +
                                             "ohne Rang haben keine Robustheitsprüfung bekommen - für einen Vergleich auf dem ganzen Zeitraum ankreuzen und " +
                                             "„Vergleichen“.";

        public const string OptimizeTwin = "Statischer Zwilling: dieselbe Konfiguration mit Dynamik aus, auf denselben Teilen gerechnet wie die Prüfungen " +
                                           "des Finalisten (Walk-Forward-Abschnitte, Prüfabschnitt, versetzte Starts) - außerhalb des Budgets. Gezeigt " +
                                           "werden Prüfwert (ohne Walk-Forward der Score auf dem Optimierungsteil) und Netto-Gewinn dort. Nur für " +
                                           "dynamische Finalisten und eine dynamische Vorlage; „statisch“ = der Kandidat ist selbst statisch.";

        public const string OptimizeAdvantage = "Was die Dynamik bringt: Kandidat minus statischer Zwilling, beim Prüfwert (ohne Walk-Forward beim Score " +
                                                "der Suche) und beim Netto-Gewinn auf demselben Teil des Zeitraums. Positiv = dynamisch besser.";

        public const string OptimizeVariants = "Der beste statische gegen den besten dynamischen Kandidaten: ein platzierter Finalist, sonst der beste Score " +
                                               "der Suche. Die Suche probiert jeden in der Vorlage wirkenden Dynamik-Baustein an und aus und variiert seine " +
                                               "Zahlen; so enthält sie statische und dynamische Kandidaten.";

        public const string EntryConditions = "Ein neuer Zyklus startet erst, wenn alle Bedingungen bei Kerzenschluss erfüllt sind. Indikatoren werden selbst " +
                                              "aus den 1-Minuten-Kerzen berechnet (wie im Chart); ein Wert eines höheren Intervalls gilt erst ab dem " +
                                              "Schluss seiner Kerze. Ist ein Indikator noch nicht berechenbar (zu wenig Historie), startet der Bot nicht.";

        public const string EntryConditionKinds = "Schwelle: Indikator unter/über einem Wert (z. B. RSI < 35). Kurs: Schlusskurs unter/über einem " +
                                                  "Durchschnitt (EMA, DEMA, VWAP). Kreuzung: Indikator kreuzt einen Wert oder einen zweiten Indikator " +
                                                  "(z. B. MACD-Linie über Signal).";

        public const string EntryConditionCrossWindow = "Wie lange nach der Kreuzung ein Start noch erlaubt ist, in Kerzen des Intervalls - solange " +
                                                        "der Indikator auf der neuen Seite bleibt.";

        public const string AveragingCondition = "Nachgekauft wird nur, solange eine Indikator-Bedingung bei Kerzenschluss erfüllt ist (z. B. RSI < 30). " +
                                                 "Der Stop Loss und das Risiko rechnen weiter so, als würden alle Orders gefüllt. Ist der Indikator " +
                                                 "noch nicht berechenbar, wird zurückgehalten. Gilt ab dem nächsten Zyklus.";

        public const string AveragingConditionModes = "Im Buch, solange erfüllt: die Limit-Orders liegen nur bei erfüllter Bedingung im Buch und werden " +
                                                      "sonst bei Kerzenschluss zurückgezogen - ein Level, das dabei erreicht wird, ist verpasst (oder wird " +
                                                      "beim erneuten Platzieren gleich zum besseren Kurs gefüllt). Markt nach Level: keine Orders im Buch; " +
                                                      "schließt eine Kerze auf oder hinter einem Level und ist die Bedingung erfüllt, wird es zum Markt " +
                                                      "gekauft (Taker-Gebühr, Schlusskurs statt Level-Preis).";

        public const string Dynamics = "Statisch ist der Bot wie bisher: TP und SL in festen Prozent. Dynamisch heißt: einer oder mehrere " +
                                       "Bausteine sind eingeschaltet. Jeder lässt sich einzeln ein- und ausschalten; „Statisch“ schaltet " +
                                       "alle ab, ihre Einstellungen bleiben erhalten. Änderungen gelten ab dem nächsten Zyklus.";

        public const string ImpulseTrailing = "Steigt der Kurs impulsiv zum TP, nimmt der Bot den Limit-TP aus dem Buch (er würde sonst beim " +
                                              "ersten Berühren füllen). Ab dem TP folgt er dem Kurs und schließt erst, wenn der Kurs um den " +
                                              "Rücklauf vom besten Kurs zurückfällt, der Impuls abflacht oder der Boden-Stop greift - per " +
                                              "Markt (Taker-Gebühr). Die übrigen MOs entfallen dann. Ohne Impuls füllt der TP wie immer. " +
                                              "Braucht den regulären TP.";

        public const string ImpulseDetection = "Momentum: Impuls, solange der Kurs im Zeitfenster um mindestens „Impuls ab“ gestiegen ist (Short: " +
                                               "gefallen); vorbei erst unter „Impuls vorbei unter“. Indikator-Bedingung: Impuls, solange die " +
                                               "Bedingung bei Kerzenschluss erfüllt ist (z. B. RSI über 70).";

        public const string Reentry = "Nach einer Gewinnmitnahme (TP, Trailing-TP, Impuls-Ritt) startet der nächste Zyklus erst, wenn der Kurs " +
                                      "um den Rücksetzer unter den Verkaufspreis gefallen ist (Short: darüber gestiegen) und danach wieder " +
                                      "dreht. Nach Stop Loss, Liquidation oder Stopp gilt das nicht. Einstiegsbedingungen und Pump/Dump-Schutz " +
                                      "gelten zusätzlich.";

        public const string ReentryReversal = "Prozent: Drehung, sobald der Kurs um diesen Wert vom tiefsten Kurs seit dem Rücksetzer gestiegen ist " +
                                              "(Short: vom höchsten gefallen). Indikator-Bedingung: Drehung, sobald die Bedingung nach dem " +
                                              "Rücksetzer bei Kerzenschluss erfüllt ist (z. B. RSI über 40).";

        public const string LevelTakeProfit = "Der Take Profit liegt knapp vor dem nächsten gewählten Level (VWAP, POC, Anchored VWAP) über dem " +
                                              "Durchschnittspreis (Short: darunter), das ein Chance/Risiko (RR) von mindestens „Mindest-RR“ zum " +
                                              "Stop Loss bietet. Er wird bei jedem Kerzenschluss und nach jeder MO neu bestimmt und gedrosselt " +
                                              "versetzt. Ein Zyklus startet nur, wenn es mit der Basisorder allein ein solches Level gibt " +
                                              "(sonst „Start gesperrt durch RR zu klein“) – oder mit dem Prozent-TP, je nach „Ohne Level“. " +
                                              "Braucht den Stop Loss und den regulären TP.";

        public const string LevelFallback = "Kein Start: ohne Level mit dem Mindest-RR startet kein Zyklus (Vorgabe). Prozent-TP: der Zyklus " +
                                            "startet trotzdem, mit dem Take Profit in Prozent.";

        public const string LevelStopLoss = "Der Stop Loss liegt knapp hinter dem nächsten gewählten Level hinter der Leiter (Long: unter der " +
                                            "letzten MO), höchstens „Höchstabstand“ vom max. gewichteten Durchschnitt und vor der Liquidation. " +
                                            "Er rückt nur in Gewinnrichtung. Mit Einstand: Erreicht der Kurs RR „Einstand ab RR“, kommt der " +
                                            "Stop unter das höchste Level zwischen Einstieg und Kurs, sonst auf Einstand (Durchschnitt plus " +
                                            "Gebühren und Puffer); die offenen MOs entfallen, danach zieht er bei jedem Kerzenschluss nach. " +
                                            "Braucht den Stop Loss „Regulär“ – sein Prozentwert gilt, wenn kein Level passt (je nach „Ohne SL-Level“).";

        public const string LevelStopFallback = "Kein Start: ohne Level hinter der Leiter startet kein Zyklus (Vorgabe). Prozent-SL: der " +
                                                "Zyklus startet mit dem Stop Loss in Prozent.";

        public const string LevelLadder = "Leiter fest (Vorgabe): die MOs wie eingestellt, der Stop hinter dem ersten Level unter der letzten MO. " +
                                          "Leiter bis zum Level: je Zyklus reicht die Leiter nur bis knapp vor das nächste Level (mindestens " +
                                          "„Mindestabdeckung“ entfernt) – der Schritt folgt aus der Abdeckung, der Stop liegt hinter dem Level. " +
                                          "Nachgekauft wird nur bis zur Unterstützung, Stop und Risiko sind kleiner. Passt keine Leiter über ein " +
                                          "Level, startet kein Zyklus („Leiter passt nicht“) – bzw. mit „Prozent-SL“ die feste Leiter.";

        public static string For(string path) => DcaParameterCatalog.Find(path)?.InfoText ?? string.Empty;
    }
}
