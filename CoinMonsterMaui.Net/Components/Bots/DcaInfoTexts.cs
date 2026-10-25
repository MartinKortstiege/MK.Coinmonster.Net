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
        public const string InitialMargin = "Eingesetztes Kapital ohne Hebel: Betrag der Basisorder plus aller mittelwertbildenden Orders. Der Regler zeigt den Anteil am verfügbaren Kapital; Änderungen verteilen sich anteilig auf beide Teile.";
        public const string QuickSetup = "Startwerte für kurz-, mittel- oder langfristiges Trading. Übernimmt Aufteilung der Marge, Leiter und Take Profit; Hebel, Margin-Modus, Stop Loss und Risikomanagement bleiben.";
        public const string StartConditions = "Wann und womit ein neuer Zyklus startet: Betrag und Ordertyp der Basisorder.";
        public const string AveragingOrders = "Nachkauf- (Long) bzw. Nachverkauf-Orders (Short), die den Durchschnittspreis bei Gegenbewegung verbessern.";
        public const string Cycle = "Was zwischen zwei Zyklen passiert.";
        public const string TakeProfit = "Schließt die ganze Position mit Gewinn. Der Zielpreis wird nach jeder Füllung neu berechnet.";
        public const string StopLoss = "Begrenzt den Verlust eines Zyklus. Muss vor dem Liquidationspreis liegen.";
        public const string Available = "Kapital, auf das sich der Regler der anfänglichen Marge bezieht. In Ausbaustufe 1 ein frei einstellbares Backtest-Kapital, ab Ausbaustufe 2 das verfügbare Futures-Guthaben des Kontos.";
        public const string BacktestPeriod = "Zeitraum, über den die Konfiguration auf echten 1-Minuten-Perpetual-Kerzen getestet wird (bis 365 Tage).";
        public const string Feasible = "Durchführbar: Die Konfiguration hat keine Fehler. Ob die Kursdaten für den Zeitraum vollständig geladen werden können, prüft der Backtest.";
        public const string RoundingRemainder = "Mengen werden immer auf den Mengenschritt der Börse abgerundet. Dieser Teil der Marge bleibt deshalb ungenutzt.";

        public static string For(string path) => DcaParameterCatalog.Find(path)?.InfoText ?? string.Empty;
    }
}
