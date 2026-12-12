namespace CryptoManager.Net.Models.Response
{
    /// <summary>One reject reason's share of every SignalTrade the link/group ever attempted to open.</summary>
    public record ApiSignalRejectReasonStat
    {
        public string ReasonCode { get; set; } = string.Empty;
        public int Count { get; set; }
        public decimal RatePct { get; set; }
    }

    /// <summary>Group/link-level Signal-Trading statistics (ST-6/ST-7 acceptance criteria #4) - all computed
    /// from existing SignalJournalEntry/SignalTrade rows, no new tracking. CorrelationHitRatePct is always
    /// group-wide (SignalCorrelator runs once per signal, before the per-link fan-out - see
    /// SignalEngineService.ProcessSignalAsync) even when signalLinkId filters the other two figures.</summary>
    public record ApiSignalStats
    {
        public int GroupId { get; set; }
        public int? SignalLinkId { get; set; }

        /// <summary>(PositionOpened + PositionMatched) / (PositionOpened + PositionMatched +
        /// CorrelationAmbiguous + CorrelationNoMatch) x 100 - null when the group has processed no signals
        /// yet.</summary>
        public decimal? CorrelationHitRatePct { get; set; }
        public int CorrelationTotalCount { get; set; }

        /// <summary>Average SignalTrade.SlippagePct over every trade where it's known (SignalPriceEntry was
        /// present) - null when no trade has a known slippage yet.</summary>
        public decimal? AvgSlippagePct { get; set; }

        public int TotalOpenAttempts { get; set; }
        public IEnumerable<ApiSignalRejectReasonStat> RejectReasonBreakdown { get; set; } = [];
    }
}
