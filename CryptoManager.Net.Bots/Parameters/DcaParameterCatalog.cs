using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Parameters;

/// <summary>
/// <see cref="ParameterDescriptor"/> for every numeric, enum and boolean field of <see cref="DcaBotConfig"/>
/// (identity strings like exchange/symbol and the stage-3 entry gates excluded). Defaults match
/// <see cref="DcaBotConfig.CreateDefault"/> and field classes match <see cref="DcaConfigSchema.GetFieldClass"/> -
/// both enforced by tests.
/// </summary>
/// <remarks>
/// Search space of the stage-3 optimizer (PLAN_Bot-Optimierer.md §3, O1): <see cref="ParameterDescriptor.Search"/> per
/// field it varies directly, optimizable enums/booleans over all their values, and two derived dimensions
/// (<see cref="DerivedSearch"/>): the base order's share of the margin (base + averaging margin = the fixed initial
/// margin) and the coverage, from which the step follows (§5.2) - so number and width of the ladder are searched
/// independently. The leverage stays optimizable but has no range: the user fixes it (PLAN §2).
/// </remarks>
public static class DcaParameterCatalog
{
    /// <summary>Derived dimension: base order margin in % of the initial margin.</summary>
    public const string BaseSharePath = "search.baseSharePct";

    /// <summary>Derived dimension: distance of the last averaging order from the base price, in %.</summary>
    public const string CoveragePath = "search.coveragePct";

    private const decimal MaxMargin = 10_000_000m;
    private const decimal MaxPrice = 100_000_000m;

    public static IReadOnlyList<ParameterDescriptor> All { get; } =
    [
        Enum<TradeDirection>("direction", "Strategie", TradeDirection.Long, FieldClass.Identity, optimizable: false,
            "Long profitiert von steigenden Kursen (Nachkäufe unter dem Einstieg), Short von fallenden (Nachverkäufe darüber)."),
        Number("leverage", "Hebel", "x", 1m, 125m, 0.01m, 10m, FieldClass.Ladder, optimizable: true,
            "Hebel auf die Marge: Positionswert = Marge × Hebel. Höherer Hebel bringt den Liquidationspreis näher."),
        Enum<MarginMode>("marginMode", "Margin-Modus", MarginMode.Cross, FieldClass.Ladder, optimizable: false,
            "Cross: das Kontoguthaben stützt die Position. Isolated: nur die Marge der gefüllten Orders."),
        Enum<StartConditionKind>("startCondition.kind", "Basisorder platzieren", StartConditionKind.Immediate, FieldClass.Ladder, optimizable: false,
            "Wann ein neuer Zyklus startet. In Stufe 1 und 2 immer sofort (sobald die Schutzregeln es erlauben)."),

        Number("baseOrder.margin", "Betrag Basisorder", "USDT", 1m, MaxMargin, 0.01m, 25m, FieldClass.Ladder, optimizable: true,
            "Marge (ohne Hebel) der ersten Order eines Zyklus.") with { SearchVia = BaseSharePath },
        Enum<DcaOrderType>("baseOrder.orderType", "Basisorder Limit/Markt", DcaOrderType.Limit, FieldClass.Ladder, optimizable: false,
            "Limit platziert zum aktuellen Preis (Maker-Gebühr), Markt füllt sofort (Taker-Gebühr, evtl. Slippage)."),
        Integer("baseOrder.limitTimeoutSec", "Limit-Timeout Basisorder", "s", 10, 3600, 120, FieldClass.Ladder, optimizable: false,
            "Wird die Limit-Basisorder in dieser Zeit nicht gefüllt, wird sie zum aktuellen Preis neu platziert."),
        Integer("baseOrder.maxReprices", "Max. Neubepreisungen", null, 0, 10, 3, FieldClass.Ladder, optimizable: false,
            "Nach so vielen erfolglosen Neubepreisungen wird die Basisorder als Markt-Order platziert."),

        Number("averaging.margin", "Betrag mittelwertb. Orders", "USDT", 0m, MaxMargin, 0.01m, 75m, FieldClass.Ladder, optimizable: true,
            "Gesamte Marge (ohne Hebel) aller mittelwertbildenden Orders zusammen.") with { SearchVia = BaseSharePath },
        Integer("averaging.count", "Menge mittelwertb. Orders", null, 0, 50, 5, FieldClass.Ladder, optimizable: true,
            "Anzahl der Nachkauf- (Long) bzw. Nachverkauf-Orders (Short) eines Zyklus.") with { Search = new(0m, 15m, 1m) },
        Number("averaging.stepPct", "Schritt", "%", 0.01m, 50m, 0.01m, 1.5m, FieldClass.Ladder, optimizable: true,
            "Abstand der ersten mittelwertbildenden Order vom Basispreis.") with { SearchVia = CoveragePath },
        Number("averaging.stepMultiplier", "Schritt-Multiplikator", null, 1m, 3m, 0.01m, 1m, FieldClass.Ladder, optimizable: true,
            "Jeder weitere Abstand wird mit diesem Faktor multipliziert – die Leiter wird nach unten (Long) weiter.") with { Search = new(1m, 2m, 0.05m) },
        Number("averaging.amountMultiplier", "Betrags-Multiplikator", null, 1m, 3m, 0.01m, 1m, FieldClass.Ladder, optimizable: true,
            "Jede weitere Order-Marge wird mit diesem Faktor multipliziert. Über 2 steigt das Risiko stark (Martingale).") with { Search = new(1m, 2.5m, 0.05m) },
        Integer("averaging.maxActive", "Limit aktiver Orders", null, 1, 50, 5, FieldClass.Ladder, optimizable: true,
            "Nur so viele der nächsten mittelwertbildenden Orders liegen gleichzeitig an der Börse; die Marge der übrigen bleibt frei.")
            with { Search = new(1m, 15m, 1m) },

        Enum<TakeProfitMode>("takeProfit.mode", "Take Profit Regulär/Trailing", TakeProfitMode.Regular, FieldClass.Risk, optimizable: true,
            "Regulär schließt beim Zielpreis, Trailing folgt dem Kurs nach Erreichen des Auslösers und schließt beim Rücklauf."),
        Number("takeProfit.pct", "Preisänderung (Take Profit)", "%", 0.01m, 100m, 0.01m, 1m, FieldClass.Risk, optimizable: true,
            "Gewinnziel in Prozent vom Bezugspreis; muss die Gebühren für Ein- und Ausstieg decken.") with { Search = new(0.3m, 5m, 0.05m) },
        Enum<TakeProfitReference>("takeProfit.reference", "Prozent von", TakeProfitReference.AveragePrice, FieldClass.Risk, optimizable: false,
            "Bezugspreis des Take Profits: Durchschnittspreis der Position oder Preis der Basisorder."),
        Enum<DcaOrderType>("takeProfit.orderType", "Take Profit Limit/Markt", DcaOrderType.Limit, FieldClass.Risk, optimizable: false,
            "Limit liegt als Order an der Börse (Maker-Gebühr), Markt wird beim Erreichen ausgeführt (Taker-Gebühr)."),
        Number("takeProfit.trailingActivationPct", "Auslöser Trailing", "%", 0.01m, 100m, 0.01m, 1m, FieldClass.Risk, optimizable: true,
            "Ab dieser Preisänderung vom Bezugspreis wird der Trailing Take Profit aktiv.", optional: true) with { Search = new(0.5m, 5m, 0.05m) },
        Number("takeProfit.trailingDeviationPct", "Preisabweichung Trailing", "%", 0.01m, 50m, 0.01m, 0.3m, FieldClass.Risk, optimizable: true,
            "Läuft der Kurs vom besten Preis um diesen Wert zurück, wird die Position geschlossen. Muss kleiner als der Auslöser sein.", optional: true)
            with { Search = new(0.1m, 2m, 0.05m) },

        Bool("stopLoss.enabled", "Stop Loss", false, FieldClass.Risk, optimizable: true,
            "Schließt die Position mit Verlust, wenn sich der Kurs zu weit gegen sie bewegt."),
        Enum<StopLossMode>("stopLoss.mode", "Stop Loss Regulär/Trailing", StopLossMode.Regular, FieldClass.Risk, optimizable: false,
            "Trailing zieht den Stop Loss in Gewinnrichtung nach (nie zurück) und storniert Orders dahinter."),
        Number("stopLoss.pct", "Preisänderung (Stop Loss)", "%", 0.01m, 100m, 0.01m, 5m, FieldClass.Risk, optimizable: true,
            "Abstand des Stop Loss vom Bezugspreis; muss vor dem Liquidationspreis liegen.") with { Search = new(2m, 30m, 0.5m) },
        Enum<StopLossReference>("stopLoss.reference", "Stop Loss Prozent von", StopLossReference.MaxWeightedAverage, FieldClass.Risk, optimizable: false,
            "Max. gewichteter Durchschnitt (fix ab Zyklusstart, als wären alle Orders gefüllt) oder aktueller Durchschnittspreis."),
        Enum<AfterStopLossAction>("stopLoss.afterHit", "Nach Stop Loss", AfterStopLossAction.StopBot, FieldClass.Risk, optimizable: false,
            "Nach einem ausgelösten Stop Loss den Bot stoppen oder einen neuen Zyklus starten."),

        Bool("risk.pumpDump.enabled", "Schutz vor Pump/Dump", true, FieldClass.Risk, optimizable: true,
            "Startet keinen neuen Zyklus direkt nach einer ungewöhnlich starken Kursbewegung."),
        Integer("risk.pumpDump.windowMinutes", "Pump/Dump-Zeitfenster", "min", 1, 1440, 15, FieldClass.Risk, optimizable: true,
            "Zeitraum, über den die Kursbewegung für den Pump/Dump-Schutz gemessen wird.") with { Search = new(5m, 60m, 5m) },
        Number("risk.pumpDump.thresholdPct", "Pump/Dump-Schwelle", "%", 0.1m, 50m, 0.1m, 3m, FieldClass.Risk, optimizable: true,
            "Bewegt sich der Kurs im Zeitfenster um mindestens diesen Wert, wird der Zyklusstart gesperrt.") with { Search = new(1m, 8m, 0.5m) },
        Integer("risk.pumpDump.cooldownMinutes", "Pump/Dump-Sperrzeit", "min", 0, 1440, 30, FieldClass.Risk, optimizable: true,
            "So lange bleibt der Zyklusstart nach einer erkannten Pump/Dump-Bewegung gesperrt.") with { Search = new(0m, 240m, 15m) },
        Number("risk.totalProfitTarget.value", "Ziel Gesamtgewinn", null, 0.01m, MaxMargin, 0.01m, 20m, FieldClass.Risk, optimizable: false,
            "Erreicht der Gesamtgewinn (realisiert + unrealisiert) diesen Wert, wird die Position geschlossen und der Bot gestoppt.", optional: true),
        Enum<ThresholdUnit>("risk.totalProfitTarget.unit", "Ziel Gesamtgewinn Einheit", ThresholdUnit.PercentOfMargin, FieldClass.Risk, optimizable: false,
            "Gesamtgewinn-Ziel in Prozent der anfänglichen Marge oder in USDT.", optional: true),
        Number("risk.maxTotalLoss.value", "Erlaubter max. Verlust", null, 0.01m, MaxMargin, 0.01m, 20m, FieldClass.Risk, optimizable: false,
            "Erreicht der Gesamtverlust diesen Wert, wird die Position geschlossen und der Bot gestoppt.", optional: true),
        Enum<ThresholdUnit>("risk.maxTotalLoss.unit", "Max. Verlust Einheit", ThresholdUnit.PercentOfMargin, FieldClass.Risk, optimizable: false,
            "Maximaler Verlust in Prozent der anfänglichen Marge oder in USDT.", optional: true),
        Number("risk.maxPrice", "Max. Preis", "USDT", 0.00000001m, MaxPrice, null, null, FieldClass.Risk, optimizable: false,
            "Über diesem Preis startet kein neuer Zyklus; Orders darüber werden nicht platziert.", optional: true),
        Number("risk.minPrice", "Min. Preis", "USDT", 0.00000001m, MaxPrice, null, null, FieldClass.Risk, optimizable: false,
            "Unter diesem Preis startet kein neuer Zyklus; Orders darunter werden nicht platziert.", optional: true),
        Bool("risk.reinvestProfit", "Gewinn reinvestieren", false, FieldClass.Risk, optimizable: false,
            "Vergrößert die Order-Margen neuer Zyklen um den bisher realisierten Gewinn."),

        Integer("cycleCooldownSeconds", "Wartezeit zwischen Zyklen", "s", 0, 86400, 0, FieldClass.Ladder, optimizable: true,
            "Pause nach dem Abschluss eines Zyklus, bevor der nächste startet.") with { Search = new(0m, 3600m, 60m) }
    ];

    /// <summary>
    /// The optimizer's derived search dimensions (no config fields): it searches them instead of the fields that name
    /// them in <see cref="ParameterDescriptor.SearchVia"/> and computes those fields from them (O2: ParameterSpace).
    /// </summary>
    public static IReadOnlyList<ParameterDescriptor> DerivedSearch { get; } =
    [
        Number(BaseSharePath, "Basis-Anteil an der Marge", "%", 1m, 100m, 1m, 25m, FieldClass.Ladder, optimizable: true,
            "Anteil der Basisorder an der anfänglichen Marge; der Rest verteilt sich auf die mittelwertbildenden Orders.")
            with { Search = new(10m, 60m, 5m) },
        Number(CoveragePath, "Abdeckung", "%", 0.1m, 90m, 0.1m, 7.5m, FieldClass.Ladder, optimizable: true,
            "Abstand der letzten mittelwertbildenden Order vom Basispreis; der Schritt ergibt sich daraus (s = C / Σ m^j).")
            with { Search = new(2m, 30m, 0.5m) }
    ];

    /// <summary>Y4: the impulse windows the optimizer tries (ARCHITEKTUR §9.7 D) - the template's own is added.</summary>
    public static IReadOnlyList<int> ImpulseWindowChoices { get; } = [5, 15, 30, 60];

    /// <summary>Y4: the reentry time limits the optimizer tries, 0 = none (§9.7 D: aus/1 h/6 h/24 h) - the template's own is added.</summary>
    public static IReadOnlyList<int> ReentryMaxWaitChoices { get; } = [0, 60, 360, 1440];

    /// <summary>
    /// The fields of <see cref="DcaBotConfig.Dynamics"/> (DCA-16 ff.): bounds, defaults and ⓘ texts for panel and
    /// validator. Kept apart from <see cref="All"/>: the block is absent in the default configuration (not null), and
    /// the optimizer searches a block only when the template uses it (Y4, <c>DynamicsSlot</c>) - with the ranges here,
    /// <see cref="ImpulseWindowChoices"/> and <see cref="ReentryMaxWaitChoices"/>.
    /// </summary>
    public static IReadOnlyList<ParameterDescriptor> Dynamics { get; } =
    [
        Bool("dynamics.enabled", "Dynamik", true, FieldClass.Ladder, optimizable: false,
            "Hauptschalter: „Statisch“ rechnet ohne alle Bausteine, ihre Einstellungen bleiben erhalten."),
        Bool("dynamics.impulseTrailing.enabled", "Impuls-Trailing am TP", true, FieldClass.Ladder, optimizable: true,
            "Läuft beim Erreichen des TP ein Impuls, folgt der Bot dem Kurs und nimmt den Gewinn erst mit, wenn der Impuls abflacht."),
        Integer("dynamics.impulseTrailing.windowMinutes", "Impuls-Zeitfenster", "min", 1, 240, 15, FieldClass.Ladder, optimizable: true,
            "Über dieses Zeitfenster wird der Anstieg gemessen (Long; Short: der Fall)."),
        Number("dynamics.impulseTrailing.risePct", "Impuls ab", "%", 0.1m, 50m, 0.1m, 1.5m, FieldClass.Ladder, optimizable: true,
            "Ein Impuls beginnt, wenn der Kurs im Zeitfenster um mindestens diesen Wert gestiegen ist.") with { Search = new(0.5m, 5m, 0.5m) },
        Number("dynamics.impulseTrailing.fadePct", "Impuls vorbei unter", "%", 0m, 50m, 0.1m, 0.5m, FieldClass.Ladder, optimizable: false,
            "Der Impuls gilt erst als vorbei, wenn der Anstieg im Zeitfenster unter diesen Wert fällt - kleiner als „Impuls ab“, " +
            "damit der Bot an der Schwelle nicht hin und her schaltet."),
        Number("dynamics.impulseTrailing.approachPct", "Annäherungszone", "%", 1m, 100m, 1m, 50m, FieldClass.Ladder, optimizable: false,
            "Ab welchem Anteil des Wegs vom Bezugspreis zum TP ein Impuls den Limit-TP aus dem Buch nimmt (50 = ab halbem Weg)."),
        Number("dynamics.impulseTrailing.deviationPct", "Rücklauf", "%", 0.05m, 20m, 0.05m, 0.5m, FieldClass.Ladder, optimizable: true,
            "Fällt der Kurs während des Ritts um diesen Wert unter den besten Kurs seit dem TP, wird die Position geschlossen.") with { Search = new(0.2m, 3m, 0.2m) },
        Number("dynamics.impulseTrailing.floorBufferPct", "Puffer Boden", "%", 0m, 20m, 0.05m, 0.3m, FieldClass.Ladder, optimizable: false,
            "Der Boden-Stop an der Börse liegt so weit unter dem TP. Er sichert den Gewinn, wenn der Kurs plötzlich einbricht; 0 = genau am TP."),
        Integer("dynamics.impulseTrailing.maxRideMinutes", "Max. Ritt-Dauer", "min", 1, 10080, 240, FieldClass.Ladder, optimizable: false,
            "Spätestens nach dieser Zeit wird die Position geschlossen, auch wenn der Impuls noch läuft.", optional: true),
        Bool("dynamics.reentry.enabled", "Wiedereinstieg nach Rücksetzer", true, FieldClass.Ladder, optimizable: true,
            "Nach einer Gewinnmitnahme startet der nächste Zyklus erst, wenn der Kurs zurückgesetzt hat und danach wieder dreht."),
        Number("dynamics.reentry.pullbackPct", "Rücksetzer", "%", 0.1m, 50m, 0.1m, 2m, FieldClass.Ladder, optimizable: true,
            "So weit muss der Kurs unter den Verkaufspreis fallen (Short: darüber steigen), bevor der Bot bereit ist.") with { Search = new(0.5m, 10m, 0.5m) },
        Number("dynamics.reentry.reversalPct", "Drehung", "%", 0.05m, 20m, 0.05m, 0.5m, FieldClass.Ladder, optimizable: true,
            "Ist der Bot bereit, startet der neue Zyklus, sobald der Kurs um diesen Wert vom tiefsten Kurs seit dem Rücksetzer " +
            "wieder gestiegen ist (Short: vom höchsten gefallen). Kleiner als der Rücksetzer.") with { Search = new(0.2m, 3m, 0.2m) },
        Integer("dynamics.reentry.maxWaitMinutes", "Zeitlimit Wiedereinstieg", "min", 1, 43200, 1440, FieldClass.Ladder, optimizable: true,
            "Nach dieser Zeit ohne Rücksetzer und Drehung startet der Bot trotzdem normal. Aus = er wartet, so lange es dauert.", optional: true),
        Enum<ReentryTimeout>("dynamics.reentry.onTimeout", "Nach dem Zeitlimit", ReentryTimeout.Wait, FieldClass.Ladder, optimizable: false,
            "Weiter warten (Vorgabe) oder nach dem Zeitlimit normal starten."),
        Bool("dynamics.levelTakeProfit.enabled", "TP am Level", true, FieldClass.Ladder, optimizable: true,
            "Der Take Profit liegt knapp vor dem nächsten Level (VWAP, POC, Anchored VWAP) über dem Durchschnittspreis (Short: darunter), " +
            "das ein Chance/Risiko von mindestens „Mindest-RR“ zum Stop Loss bietet. Er wird bei jedem Kerzenschluss und nach jeder MO neu bestimmt."),
        Integer("dynamics.levelTakeProfit.swingPct", "Schwankung Swing-VWAP", "%", 1, 20, 2, FieldClass.Ladder, optimizable: false,
            "Mindestbewegung, mit der ein Zickzack-Tief oder -Hoch als Anker der Swing-VWAPs bestätigt ist."),
        Number("dynamics.levelTakeProfit.clusterPct", "Zone", "%", 0m, 5m, 0.05m, 0.2m, FieldClass.Ladder, optimizable: false,
            "Levels, die näher als dieser Abstand beieinander liegen, zählen als eine Zone; maßgeblich ist ihr dem Kurs zugewandter Rand."),
        Number("dynamics.levelTakeProfit.minPct", "Mindestabstand TP", "%", 0.01m, 50m, 0.01m, 0.5m, FieldClass.Ladder, optimizable: false,
            "Der Take Profit liegt mindestens so weit vom Durchschnittspreis entfernt – deckt die Gebühren und einen Mindestgewinn."),
        Number("dynamics.levelTakeProfit.maxPct", "Höchstabstand TP", "%", 0.1m, 100m, 0.1m, 10m, FieldClass.Ladder, optimizable: false,
            "Levels weiter weg als dieser Abstand vom Durchschnittspreis zählen nicht."),
        Number("dynamics.levelTakeProfit.bufferPct", "Puffer vor dem Level", "%", 0m, 5m, 0.01m, 0.1m, FieldClass.Ladder, optimizable: true,
            "Der Limit-TP liegt so weit vor dem Level, damit er füllt, bevor der Kurs dort abprallt.") with { Search = new(0m, 0.5m, 0.05m) },
        Number("dynamics.levelTakeProfit.rrMin", "Mindest-RR", null, 0.1m, 20m, 0.05m, 2m, FieldClass.Ladder, optimizable: true,
            "Chance/Risiko mindestens: (TP − Durchschnitt) / (Durchschnitt − Stop Loss). Ohne solches Level startet kein Zyklus " +
            "(oder der Prozent-TP gilt, je nach „Ohne Level“).") with { Search = new(1.5m, 3m, 0.25m) },
        Enum<LevelFallback>("dynamics.levelTakeProfit.fallback", "Ohne Level", LevelFallback.NoStart, FieldClass.Ladder, optimizable: false,
            "Kein Start (Vorgabe): ein Zyklus startet nur mit einem Level, das das Mindest-RR bietet. Prozent-TP: dann gilt der Take Profit in Prozent."),
        Number("dynamics.levelTakeProfit.minMovePct", "Mindest-Versatz", "%", 0m, 5m, 0.01m, 0.05m, FieldClass.Ladder, optimizable: false,
            "Der TP wird erst versetzt, wenn er sich um mindestens diesen Wert ändert (schont die API-Limits live)."),
        Number("dynamics.levelTakeProfit.maxStepPct", "Max. Versatz je Kerze", "%", 0.01m, 20m, 0.01m, 0.5m, FieldClass.Ladder, optimizable: false,
            "Vom Kurs weg folgt der TP seinem Level höchstens so weit je Kerze – z. B. beim Sprung des Tages-VWAP um 00:00 UTC."),
        Number("dynamics.levelTakeProfit.freezePct", "Einfrieren ab", "%", 0m, 10m, 0.05m, 0.3m, FieldClass.Ladder, optimizable: false,
            "Ist der Kurs näher als dieser Abstand am TP, bleibt der TP stehen – kein Hinterherjagen."),
        Bool("dynamics.levelStopLoss.enabled", "SL am Level und Einstand", true, FieldClass.Ladder, optimizable: true,
            "Der Stop Loss liegt knapp hinter dem nächsten Level hinter der Leiter (Long: unter der letzten MO), höchstens „Höchstabstand“ " +
            "vom max. gewichteten Durchschnitt und vor der Liquidation. Er rückt nur in Gewinnrichtung. Ab dem Einstands-Auslöser geht er " +
            "auf Einstand oder unter das höchste Level zwischen Einstieg und Kurs."),
        Integer("dynamics.levelStopLoss.swingPct", "Schwankung Swing-VWAP (SL)", "%", 1, 20, 2, FieldClass.Ladder, optimizable: false,
            "Mindestbewegung, mit der ein Zickzack-Tief oder -Hoch als Anker der Swing-VWAPs bestätigt ist."),
        Number("dynamics.levelStopLoss.clusterPct", "Zone (SL)", "%", 0m, 5m, 0.05m, 0.2m, FieldClass.Ladder, optimizable: false,
            "Levels, die näher als dieser Abstand beieinander liegen, zählen als eine Zone; maßgeblich ist ihr dem Kurs zugewandter Rand."),
        Number("dynamics.levelStopLoss.bufferPct", "Puffer hinter dem Level", "%", 0m, 5m, 0.01m, 0.2m, FieldClass.Ladder, optimizable: true,
            "Der Stop liegt so weit hinter dem Level (Long: darunter), damit ein kurzes Antesten ihn nicht auslöst.") with { Search = new(0.1m, 1m, 0.1m) },
        Number("dynamics.levelStopLoss.maxPct", "Höchstabstand SL", "%", 0.1m, 50m, 0.1m, 10m, FieldClass.Ladder, optimizable: true,
            "Der Stop liegt höchstens so weit vom max. gewichteten Durchschnitt entfernt („nicht zu groß“).") with { Search = new(4m, 20m, 1m) },
        Enum<LevelFallback>("dynamics.levelStopLoss.fallback", "Ohne SL-Level", LevelFallback.NoStart, FieldClass.Ladder, optimizable: false,
            "Kein Start (Vorgabe): ohne Level hinter der Leiter startet kein Zyklus. Prozent-SL: dann gilt der Stop Loss in Prozent."),
        Enum<LevelLadder>("dynamics.levelStopLoss.ladder", "Leiter", LevelLadder.Fixed, FieldClass.Ladder, optimizable: true,
            "Fest (Vorgabe): die Leiter wie eingestellt, der Stop hinter dem ersten Level dahinter. Bis zum Level: je Zyklus endet die " +
            "Leiter knapp vor dem nächsten Level (Abdeckung = Abstand zum Level − Puffer, der Schritt folgt daraus), der Stop liegt " +
            "dahinter – nachgekauft wird nur bis zur Unterstützung."),
        Number("dynamics.levelStopLoss.ladderMinPct", "Mindestabdeckung der Leiter", "%", 0.1m, 50m, 0.1m, 1m, FieldClass.Ladder, optimizable: true,
            "Bei „Leiter bis zum Level“: ein Level näher als diese Abdeckung nimmt die Leiter nicht – sie reicht bis zum nächsten dahinter.")
            with { Search = new(1m, 4m, 0.5m) },
        Bool("dynamics.levelStopLoss.breakEven.enabled", "Einstand", true, FieldClass.Ladder, optimizable: false,
            "Ab dem Auslöser kommt der Stop auf Einstand (plus Gebühren und Puffer) oder unter das höchste Level zwischen Einstieg und Kurs."),
        Number("dynamics.levelStopLoss.breakEven.triggerRr", "Einstand ab RR", null, 0.1m, 10m, 0.05m, 1m, FieldClass.Ladder, optimizable: true,
            "Der Einstand greift, sobald der Kurs Durchschnitt + RR × Risiko erreicht (1 = so weit im Gewinn, wie der Stop entfernt ist).")
            with { Search = new(0.7m, 1.5m, 0.1m) },
        Number("dynamics.levelStopLoss.breakEven.bufferPct", "Einstands-Puffer", "%", 0m, 5m, 0.01m, 0.1m, FieldClass.Ladder, optimizable: false,
            "Der Einstand liegt so weit über dem Durchschnitt plus Gebühren – auch ein Stop-Ausstieg mit Slippage ist kein Verlust."),
        Number("dynamics.levelStopLoss.breakEven.minGapPct", "Mindestabstand zum Kurs", "%", 0m, 10m, 0.05m, 0.3m, FieldClass.Ladder, optimizable: true,
            "Ein Level näher am Kurs als dieser Abstand nimmt den Stop nicht – er würde sofort auslösen.") with { Search = new(0.1m, 1m, 0.1m) },
        Bool("dynamics.levelRetest.enabled", "Einstieg nach Level-Retest", true, FieldClass.Ladder, optimizable: true,
            "Ein Zyklus startet erst, wenn der Kurs ein Level (z. B. den Wochen-VWAP) von unten durchbrochen hat (Short: von oben) und " +
            "danach – innerhalb des Zeitfensters – ein Tief das Level wieder berührt und die Kerze darüber schließt."),
        Integer("dynamics.levelRetest.swingPct", "Schwankung Swing-VWAP (Retest)", "%", 1, 20, 2, FieldClass.Ladder, optimizable: false,
            "Mindestbewegung, mit der ein Zickzack-Tief oder -Hoch als Anker der Swing-VWAPs bestätigt ist."),
        Integer("dynamics.levelRetest.validCandles", "Retest innerhalb", "Kerzen (1m)", 5, 10_080, 240, FieldClass.Ladder, optimizable: true,
            "So viele 1m-Kerzen nach dem Durchbruch zählt ein Retest; danach ist der Durchbruch vergessen.") with { Search = new(60m, 720m, 60m) },
        Number("dynamics.levelRetest.tolerancePct", "Toleranz Retest", "%", 0m, 5m, 0.01m, 0.1m, FieldClass.Ladder, optimizable: true,
            "So weit darf das Tief über dem Level bleiben (Long) und zählt noch als Berührung.") with { Search = new(0m, 0.5m, 0.05m) },
        Number("dynamics.levelRetest.impulsePct", "Impulsiver Durchbruch ab", "%", 0.05m, 20m, 0.05m, 1m, FieldClass.Ladder, optimizable: true,
            "Nur ein Durchbruch, vor dem der Kurs im Impuls-Fenster mindestens so weit gestiegen ist (Short: gefallen), zählt. Aus = jeder Durchbruch.",
            optional: true) with { Search = new(0.5m, 3m, 0.5m) },
        Integer("dynamics.levelRetest.impulseWindowMinutes", "Impuls-Fenster", "min", 1, 240, 15, FieldClass.Ladder, optimizable: false,
            "Über diese Minuten bis zum Durchbruch wird der Impuls gemessen.")
    ];

    /// <summary>Y6: one on/off dimension per level family of "TP am Level" (no config field of its own - the families are a
    /// list); the optimizer switches the template's families on and off.</summary>
    public static IReadOnlyList<ParameterDescriptor> LevelFamilies { get; } = Features.LevelModel.All
        .Select(f => Bool(LevelFamilyPath(f), Features.LevelModel.DisplayName(f), false, FieldClass.Ladder, optimizable: true,
            $"TP am Level: {Features.LevelModel.DisplayName(f)} zählt als Level."))
        .ToList();

    public static string LevelFamilyPath(Features.LevelFamily family) => $"dynamics.levelTakeProfit.family.{System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(family.ToString())}";

    private static readonly Dictionary<string, ParameterDescriptor> ByPath = All.Concat(Dynamics).Concat(LevelFamilies).ToDictionary(d => d.Path, StringComparer.Ordinal);

    public static ParameterDescriptor? Find(string path) => ByPath.GetValueOrDefault(path);

    public static ParameterDescriptor Get(string path)
        => Find(path) ?? throw new ArgumentException($"No parameter descriptor for path '{path}'.", nameof(path));

    private static ParameterDescriptor Number(string path, string name, string? unit, decimal min, decimal max, decimal? step,
        decimal? defaultValue, FieldClass fieldClass, bool optimizable, string info, bool optional = false)
        => new(path, name, ParameterKind.Decimal, unit, min, max, step, defaultValue, fieldClass, optimizable, info) { IsOptional = optional };

    private static ParameterDescriptor Integer(string path, string name, string? unit, int min, int max, int defaultValue,
        FieldClass fieldClass, bool optimizable, string info, bool optional = false)
        => new(path, name, ParameterKind.Integer, unit, min, max, 1m, (decimal)defaultValue, fieldClass, optimizable, info) { IsOptional = optional };

    private static ParameterDescriptor Enum<TEnum>(string path, string name, TEnum defaultValue, FieldClass fieldClass, bool optimizable,
        string info, bool optional = false) where TEnum : struct, System.Enum
        => new(path, name, ParameterKind.Enum, null, null, null, null, defaultValue, fieldClass, optimizable, info)
        {
            IsOptional = optional,
            EnumType = typeof(TEnum)
        };

    private static ParameterDescriptor Bool(string path, string name, bool defaultValue, FieldClass fieldClass, bool optimizable, string info)
        => new(path, name, ParameterKind.Boolean, null, null, null, null, defaultValue, fieldClass, optimizable, info);
}
