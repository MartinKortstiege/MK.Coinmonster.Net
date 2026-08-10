using CryptoClients.Net.Models;
using CryptoExchange.Net.Objects.Errors;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Services;
using CryptoManager.Net.Futures;
using CryptoManager.Net.Models.Response;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Controllers
{
    /// <summary>
    /// Dashboard for a plain (non-Copytrading) Futures account - one tile per configured UserApiKey, and a
    /// detail page with the same kind of tiles/chart/calendar/per-coin breakdown Copytrading's Child
    /// dashboard has, backed by FuturesTrade rows that FuturesTradeSyncService syncs on-demand (called at
    /// the top of every endpoint here that needs trade history) rather than a live background tracker.
    /// </summary>
    [ApiController]
    [Route("[controller]")]
    public class FuturesController : ApiController
    {
        // UserApiKey has no persisted TradingMode - same "Bybit Linear Futures in practice" simplification
        // already established throughout Copytrading (see CopyGroup.MasterTradingMode's own doc comments).
        private const TradingMode Mode = TradingMode.PerpetualLinear;

        private readonly ILogger<FuturesController> _logger;
        private readonly IAccountResolver _accountResolver;
        private readonly IChildTradingClientFactory _clientFactory;
        private readonly FuturesTradeSyncService _syncService;

        public FuturesController(ILogger<FuturesController> logger, TrackerContext dbContext, IAccountResolver accountResolver, IChildTradingClientFactory clientFactory, FuturesTradeSyncService syncService) : base(dbContext)
        {
            _logger = logger;
            _accountResolver = accountResolver;
            _clientFactory = clientFactory;
            _syncService = syncService;
        }

        private async Task<(UserApiKey? Account, ApiError? Error)> ResolveAccountAsync(int apiKeyId)
        {
            var account = await _dbContext.UserApiKeys.Where(x => x.UserId == UserId && x.Id == apiKeyId).AsNoTracking().SingleOrDefaultAsync();
            if (account == null)
                return (null, ApiErrors.NoApiKeyConfigured);

            return (account, null);
        }

        [HttpGet("apikeys")]
        public async Task<ApiResult<IEnumerable<ApiFuturesAccountSummary>>> ListAccountsAsync()
        {
            var accounts = await _dbContext.UserApiKeys
                .Where(x => x.UserId == UserId && !x.Invalid)
                .OrderBy(x => x.Exchange).ThenBy(x => x.Name)
                .AsNoTracking()
                .ToListAsync();

            return ApiResult<IEnumerable<ApiFuturesAccountSummary>>.Ok(accounts.Select(x => new ApiFuturesAccountSummary
            {
                ApiKeyId = x.Id,
                Name = x.Name,
                Exchange = x.Exchange,
                Environment = x.Environment ?? string.Empty
            }));
        }

        [HttpGet("apikeys/{id}/balance")]
        public async Task<ApiResult<ApiChildAccountBalance>> GetBalanceAsync(int id)
        {
            var (account, error) = await ResolveAccountAsync(id);
            if (error != null)
                return ApiResult<ApiChildAccountBalance>.Error(error);

            var ct = HttpContext.RequestAborted;
            var client = _clientFactory.Create(account!, Mode);

            try
            {
                var summary = await client.GetAccountBalanceSummaryAsync(ct);
                var positions = await client.GetPositionsAsync(ct);
                var activatedCoins = positions.Where(x => x.PositionSize != 0).Select(x => x.Symbol).Distinct().Count();

                if (summary == null)
                    return ApiResult<ApiChildAccountBalance>.Ok(new ApiChildAccountBalance { Available = false, ActivatedCoins = activatedCoins });

                return ApiResult<ApiChildAccountBalance>.Ok(new ApiChildAccountBalance
                {
                    Available = true,
                    Equity = summary.Equity,
                    WalletBalance = summary.WalletBalance,
                    AvailableMargin = summary.AvailableMargin,
                    UnrealizedPnl = summary.UnrealizedPnl,
                    ActivatedCoins = activatedCoins
                });
            }
            catch (Exception)
            {
                return ApiResult<ApiChildAccountBalance>.Ok(new ApiChildAccountBalance { Available = false });
            }
        }

        /// <summary>
        /// Live open positions for the Positionen tab - uses the same IChildTradingClient.GetPositionsAsync
        /// this controller already relies on elsewhere (GetBalanceAsync's ActivatedCoins count,
        /// GetTradePageAsync's open-positions merge), NOT BalancesController's older
        /// "futures/positions?apiKeyId=" endpoint. That older endpoint calls CryptoExchange.Net's generic
        /// shared GetPositionsAsync wrapper directly, which (confirmed live, see
        /// SdkChildTradingClient.GetBybitPositionsAsync's own doc comment) never follows Bybit's cursor
        /// pagination and silently caps at Bybit's default page size of 20 - real accounts with more open
        /// positions than that showed far fewer here than on the Copytrading Positions view, which already
        /// went through the fixed native bypass. Reuses BalancesController's exchange-agnostic
        /// SharedPosition field-extraction helpers rather than duplicating them.
        /// </summary>
        [HttpGet("apikeys/{id}/positions")]
        public async Task<ApiResult<IEnumerable<ApiFuturePosition>>> GetPositionsAsync(int id)
        {
            var (account, error) = await ResolveAccountAsync(id);
            if (error != null)
                return ApiResult<IEnumerable<ApiFuturePosition>>.Error(error);

            var ct = HttpContext.RequestAborted;
            var client = _clientFactory.Create(account!, Mode);

            IReadOnlyList<SharedPosition> positions;
            try
            {
                positions = await client.GetPositionsAsync(ct);
            }
            catch (Exception ex)
            {
                // Previously silently returned an empty list - indistinguishable from "genuinely no open
                // positions" both to the caller and in the UI (every FuturesService call swallows its own
                // onError callback the same way), which made a real live-exchange failure here look exactly
                // like "no positions" on the dashboard, with nothing in the log to tell them apart.
                _logger.LogWarning(ex, "FuturesController: GetPositionsAsync failed for account {AccountId} ({AccountName}, {Exchange}, {Environment})",
                    account!.Id, account.Name, account.Exchange, account.Environment);
                return ApiResult<IEnumerable<ApiFuturePosition>>.Ok(Array.Empty<ApiFuturePosition>());
            }

            var rows = positions.Where(x => x.PositionSize != 0).Select(x => new ApiFuturePosition
            {
                ApiKeyId = id,
                ApiKeyName = account!.Name,
                Exchange = account.Exchange,
                PositionId = BalancesController.GetPositionSymbol(x),
                TradingMode = Mode.ToString(),
                PositionSide = BalancesController.GetPositionSide(x),
                MarginMode = BalancesController.GetMarginMode(x),
                PositionSize = x.PositionSize,
                AverageOpenPrice = x.AverageOpenPrice,
                UnrealizedPnl = x.UnrealizedPnl,
                LiquidationPrice = BalancesController.GetLiquidationPrice(x),
                Leverage = x.Leverage,
                UpdateTime = x.UpdateTime
            });

            return ApiResult<IEnumerable<ApiFuturePosition>>.Ok(rows);
        }

        [HttpGet("apikeys/{id}/performance")]
        public async Task<ApiResult<ApiFuturesPerformance>> GetPerformanceAsync(int id)
        {
            var (account, error) = await ResolveAccountAsync(id);
            if (error != null)
                return ApiResult<ApiFuturesPerformance>.Error(error);

            var ct = HttpContext.RequestAborted;
            await _syncService.SyncAsync(account!, Mode, ct);

            var todayUtc = DateTime.UtcNow.Date;
            var firstTrade = await _dbContext.FuturesTrades.Where(x => x.UserApiKeyId == id).OrderBy(x => x.CloseTime).Select(x => (DateTime?)x.CloseTime).FirstOrDefaultAsync(ct);
            var ageDays = Math.Max(1, (todayUtc - (firstTrade ?? todayUtc).Date).Days);

            var closed = await _dbContext.FuturesTrades
                .Where(x => x.UserApiKeyId == id)
                .Select(x => new { x.RealizedPnl, x.EntryPrice, x.Qty, x.Leverage, x.CloseTime })
                .ToListAsync(ct);

            var sinceStartAbs = closed.Sum(x => ProfitFeeCalculator.Apply(x.RealizedPnl, account!.ForeignFeePct));
            var sinceStartMargin = closed.Sum(x => Margin(x.EntryPrice, x.Qty, x.Leverage));
            var sinceStartPct = sinceStartMargin > 0 ? sinceStartAbs / sinceStartMargin * 100m : (decimal?)null;

            var today = closed.Where(x => x.CloseTime >= todayUtc).ToList();
            var todayAbs = today.Sum(x => ProfitFeeCalculator.Apply(x.RealizedPnl, account!.ForeignFeePct));
            var todayMargin = today.Sum(x => Margin(x.EntryPrice, x.Qty, x.Leverage));
            var todayPct = todayMargin > 0 ? todayAbs / todayMargin * 100m : (decimal?)null;

            return ApiResult<ApiFuturesPerformance>.Ok(new ApiFuturesPerformance
            {
                ApiKeyId = id,
                SinceStartAbs = sinceStartAbs,
                SinceStartPct = sinceStartPct,
                TodayAbs = todayAbs,
                TodayPct = todayPct,
                AvgDailyProfit = sinceStartAbs / ageDays
            });
        }

        [HttpGet("apikeys/{id}/performance-chart")]
        public async Task<ApiResult<ApiFuturesPerformanceChart>> GetPerformanceChartAsync(int id, string period = "30d", int? year = null, int? month = null)
        {
            var (account, error) = await ResolveAccountAsync(id);
            if (error != null)
                return ApiResult<ApiFuturesPerformanceChart>.Error(error);

            var ct = HttpContext.RequestAborted;
            await _syncService.SyncAsync(account!, Mode, ct);

            // "Yesterday", not "today" - confirmed live against Bybit.com's own P&L dashboard: its 7D/30D/90D
            // totals cover the last N *completed* calendar days and exclude the still-in-progress current
            // day, so a rolling window ending at todayUtc (today's partial, still-accruing data included)
            // silently diverged from Bybit's own number by however much has already closed today - not a
            // rounding difference, tens of USDT on a real account. "month"/"all" are unaffected (a fixed
            // calendar month, or literally "everything to date").
            var todayUtc = DateTime.UtcNow.Date;
            var yesterdayUtc = todayUtc.AddDays(-1);
            DateTime startDate, endDate;
            switch (period)
            {
                case "7d":
                    endDate = yesterdayUtc;
                    startDate = endDate.AddDays(-6);
                    break;
                case "90d":
                    endDate = yesterdayUtc;
                    startDate = endDate.AddDays(-89);
                    break;
                case "month":
                    if (year == null || month == null)
                        return ApiResult<ApiFuturesPerformanceChart>.Error(ErrorType.InvalidParameter, null, "year and month are required for period=month");
                    startDate = new DateTime(year.Value, month.Value, 1, 0, 0, 0, DateTimeKind.Utc);
                    endDate = startDate.AddMonths(1).AddDays(-1);
                    break;
                case "all":
                    var firstTrade = await _dbContext.FuturesTrades.Where(x => x.UserApiKeyId == id).OrderBy(x => x.CloseTime).Select(x => (DateTime?)x.CloseTime).FirstOrDefaultAsync(ct);
                    startDate = (firstTrade ?? todayUtc).Date;
                    endDate = todayUtc;
                    break;
                case "30d":
                default:
                    endDate = yesterdayUtc;
                    startDate = endDate.AddDays(-29);
                    break;
            }

            var byDate = await GetDailyRealizedPnlAsync(id, startDate, endDate, account!.ForeignFeePct, ct);

            var dates = new List<DateTime>();
            var cumulative = new List<decimal>();
            var running = 0m;
            for (var day = startDate; day <= endDate; day = day.AddDays(1))
            {
                running += byDate.GetValueOrDefault(day, 0m);
                dates.Add(day);
                cumulative.Add(running);
            }

            return ApiResult<ApiFuturesPerformanceChart>.Ok(new ApiFuturesPerformanceChart
            {
                ApiKeyId = id,
                Dates = dates.ToArray(),
                CumulativeAbs = cumulative.ToArray()
            });
        }

        [HttpGet("apikeys/{id}/calendar")]
        public async Task<ApiResult<IEnumerable<ApiFuturesCalendarDay>>> GetCalendarAsync(int id, int year, int month)
        {
            var (account, error) = await ResolveAccountAsync(id);
            if (error != null)
                return ApiResult<IEnumerable<ApiFuturesCalendarDay>>.Error(error);

            var ct = HttpContext.RequestAborted;
            await _syncService.SyncAsync(account!, Mode, ct);

            var startDate = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
            var endDate = startDate.AddMonths(1).AddDays(-1);

            var byDate = await GetDailyRealizedPnlAsync(id, startDate, endDate, account!.ForeignFeePct, ct);

            return ApiResult<IEnumerable<ApiFuturesCalendarDay>>.Ok(byDate.Select(x => new ApiFuturesCalendarDay { Date = x.Key, RealizedPnl = x.Value }));
        }

        // ROI% is return-on-margin, not return-on-notional - a leveraged position's actual capital-at-risk is
        // Notional/Leverage, not the full Notional. Confirmed live (2026-08-08, Bitget NEARUSDT at 10x): our
        // ROI showed 0.51% (RealizedPnl/Notional) while Bitget's own dashboard showed 5.08%
        // (RealizedPnl/Margin) for the exact same trade - off by precisely the leverage factor. Falls back to
        // notional-only (today's pre-fix behavior) when Leverage is null/unknown/<=0, rather than showing no
        // % at all - see FuturesTrade.Leverage's own doc comment for which exchanges/branches populate it.
        private static decimal Margin(decimal entryPrice, decimal qty, decimal? leverage)
            => leverage is > 0 ? entryPrice * qty / leverage.Value : entryPrice * qty;

        // Single source of truth for "closed-trade PnL grouped by day" - both the Trading Calendar and the
        // Performance Chart's cumulative total (and the number displayed above it) are built from this exact
        // query, so the two views can never again disagree on what a given day's PnL was. Materializes the
        // raw rows first (rather than summing inside the EF query) so ProfitFeeCalculator.Apply can be
        // applied per-trade before grouping - matches GetPerformanceAsync's own established shape in this
        // same file, and per-trade-then-sum is the only correct order once a fee is in play (see
        // ProfitFeeCalculator's own doc comment).
        private async Task<Dictionary<DateTime, decimal>> GetDailyRealizedPnlAsync(int id, DateTime startDate, DateTime endDate, decimal? feePct, CancellationToken ct)
        {
            var rows = await _dbContext.FuturesTrades
                .Where(x => x.UserApiKeyId == id && x.CloseTime.Date >= startDate && x.CloseTime.Date <= endDate)
                .Select(x => new { x.CloseTime, x.RealizedPnl })
                .ToListAsync(ct);

            return rows
                .GroupBy(x => x.CloseTime.Date)
                .ToDictionary(g => g.Key, g => g.Sum(x => ProfitFeeCalculator.Apply(x.RealizedPnl, feePct)));
        }

        [HttpGet("apikeys/{id}/pnl-by-symbol")]
        public async Task<ApiResult<IEnumerable<ApiFuturesSymbolPnl>>> GetPnlBySymbolAsync(int id, string period = "7d")
        {
            var (account, error) = await ResolveAccountAsync(id);
            if (error != null)
                return ApiResult<IEnumerable<ApiFuturesSymbolPnl>>.Error(error);

            var ct = HttpContext.RequestAborted;
            await _syncService.SyncAsync(account!, Mode, ct);

            var todayUtc = DateTime.UtcNow.Date;
            DateTime? startDate = period switch
            {
                "1d" => todayUtc,
                "7d" => todayUtc.AddDays(-6),
                "30d" => todayUtc.AddDays(-29),
                _ => null // "all"
            };

            var query = _dbContext.FuturesTrades.Where(x => x.UserApiKeyId == id);
            if (startDate != null)
                query = query.Where(x => x.CloseTime.Date >= startDate.Value);

            // Materialized first, same reasoning as GetDailyRealizedPnlAsync - a fee has to be applied per
            // trade before grouping, not to the already-summed total.
            var rows = await query.Select(x => new { x.Symbol, x.RealizedPnl }).ToListAsync(ct);
            var bySymbol = rows
                .GroupBy(x => x.Symbol)
                .Select(g => new ApiFuturesSymbolPnl { Symbol = g.Key, RealizedPnl = g.Sum(x => ProfitFeeCalculator.Apply(x.RealizedPnl, account!.ForeignFeePct)) })
                .ToList();

            return ApiResult<IEnumerable<ApiFuturesSymbolPnl>>.Ok(bySymbol.OrderByDescending(x => Math.Abs(x.RealizedPnl)));
        }

        /// <summary>Closed trades only - the P&amp;L tab.</summary>
        [HttpGet("apikeys/{id}/pnl-history")]
        public async Task<ApiResult<ApiFuturesTradePage>> GetPnlHistoryAsync(int id, int page = 1, int pageSize = 50)
        {
            var (account, error) = await ResolveAccountAsync(id);
            if (error != null)
                return ApiResult<ApiFuturesTradePage>.Error(error);
            return await GetTradePageAsync([account!], includeOpen: false, page, pageSize);
        }

        /// <summary>Closed trades plus this account's currently-open positions (Status = Open) - the
        /// Orderhistory tab.</summary>
        [HttpGet("apikeys/{id}/order-history")]
        public async Task<ApiResult<ApiFuturesTradePage>> GetOrderHistoryAsync(int id, int page = 1, int pageSize = 50)
        {
            var (account, error) = await ResolveAccountAsync(id);
            if (error != null)
                return ApiResult<ApiFuturesTradePage>.Error(error);
            return await GetTradePageAsync([account!], includeOpen: true, page, pageSize);
        }

        /// <summary>Same as GetPnlHistoryAsync, combined (unioned, correctly re-paginated - not N
        /// independently-paginated pages merged client-side) across every account in the caller's Live or
        /// Demo group - the "Gesamt" P&amp;L tab.</summary>
        [HttpGet("apikeys/total/pnl-history")]
        public async Task<ApiResult<ApiFuturesTradePage>> GetTotalPnlHistoryAsync(string environment, int page = 1, int pageSize = 50)
        {
            var (accounts, error) = await ResolveAccountsByEnvironmentAsync(environment);
            if (error != null)
                return ApiResult<ApiFuturesTradePage>.Error(error);
            return await GetTradePageAsync(accounts, includeOpen: false, page, pageSize);
        }

        /// <summary>See GetOrderHistoryAsync/GetTotalPnlHistoryAsync - the "Gesamt" Orderhistory tab.</summary>
        [HttpGet("apikeys/total/order-history")]
        public async Task<ApiResult<ApiFuturesTradePage>> GetTotalOrderHistoryAsync(string environment, int page = 1, int pageSize = 50)
        {
            var (accounts, error) = await ResolveAccountsByEnvironmentAsync(environment);
            if (error != null)
                return ApiResult<ApiFuturesTradePage>.Error(error);
            return await GetTradePageAsync(accounts, includeOpen: true, page, pageSize);
        }

        /// <summary>Same Live/"everything else is Demo" bucketing UI already uses client-side
        /// (FuturesDashboardPage.razor's LiveAccounts/DemoAccounts) - kept as its own server-side copy rather
        /// than a shared helper, matching this app's existing tolerance for a small duplicated comparison
        /// (see e.g. Bitunix's BuildFuturesExchangeParameters/SplitBase/SplitQuote precedent).</summary>
        private async Task<(List<UserApiKey> Accounts, ApiError? Error)> ResolveAccountsByEnvironmentAsync(string environment)
        {
            var isLive = string.Equals(environment, "live", StringComparison.OrdinalIgnoreCase);
            // Unfiltered read first (not folded into the query below) purely so a Invalid-caused exclusion is
            // distinguishable in the log from "this user genuinely has no accounts at all" - see the
            // logging below. WebsocketManager.cs can flip Invalid=true on a websocket auth failure that's
            // unrelated to whether this account's REST calls (which is all this dashboard ever uses) still
            // work - reported live: an account's open positions/P&L silently disappearing from every
            // "Gesamt" (combined) view while its own single-account page - which never checks Invalid -
            // kept working fine.
            var allAccounts = await _dbContext.UserApiKeys
                .Where(x => x.UserId == UserId)
                .AsNoTracking()
                .ToListAsync();

            var accounts = allAccounts.Where(x => !x.Invalid).ToList();
            var invalidExcluded = allAccounts.Where(x => x.Invalid).ToList();

            var matching = accounts.Where(x => string.Equals(x.Environment, "live", StringComparison.OrdinalIgnoreCase) == isLive).ToList();
            var invalidExcludedMatching = invalidExcluded.Where(x => string.Equals(x.Environment, "live", StringComparison.OrdinalIgnoreCase) == isLive).ToList();

            if (invalidExcludedMatching.Count > 0)
            {
                _logger.LogWarning("FuturesController: ResolveAccountsByEnvironmentAsync excluded {Count} Invalid account(s) from the \"{Environment}\" Gesamt group for user {UserId}: {Accounts}",
                    invalidExcludedMatching.Count, environment, UserId, string.Join(", ", invalidExcludedMatching.Select(x => $"{x.Id}:{x.Name}({x.Exchange})")));
            }

            if (matching.Count == 0)
                return (matching, ApiErrors.NoApiKeyConfigured);

            return (matching, null);
        }

        private async Task<ApiResult<ApiFuturesTradePage>> GetTradePageAsync(List<UserApiKey> accounts, bool includeOpen, int page, int pageSize)
        {
            var ct = HttpContext.RequestAborted;
            foreach (var account in accounts)
                await _syncService.SyncAsync(account, Mode, ct);

            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 100);

            var ids = accounts.Select(x => x.Id).ToList();
            var namesById = accounts.ToDictionary(x => x.Id, x => x.Name);
            var feeByAccountId = accounts.ToDictionary(x => x.Id, x => x.ForeignFeePct);

            var closedQuery = _dbContext.FuturesTrades.Where(x => ids.Contains(x.UserApiKeyId));
            var totalClosed = await closedQuery.CountAsync(ct);
            var windowStart = (page - 1) * pageSize;

            var closedRows = await closedQuery
                .OrderByDescending(x => x.CloseTime)
                .Skip(windowStart)
                .Take(pageSize)
                .AsNoTracking()
                .ToListAsync(ct);

            var items = closedRows.Select(x => new ApiFuturesTradeRow
            {
                ApiKeyId = x.UserApiKeyId,
                ApiKeyName = namesById.GetValueOrDefault(x.UserApiKeyId, string.Empty),
                Symbol = x.Symbol,
                PositionSide = x.Side == SharedOrderSide.Sell ? SharedPositionSide.Short : SharedPositionSide.Long,
                Qty = x.Qty,
                Value = x.Qty * x.ExitPrice,
                ProfitAbs = ProfitFeeCalculator.Apply(x.RealizedPnl, feeByAccountId[x.UserApiKeyId]),
                ProfitPct = Margin(x.EntryPrice, x.Qty, x.Leverage) > 0 ? ProfitFeeCalculator.Apply(x.RealizedPnl, feeByAccountId[x.UserApiKeyId]) / Margin(x.EntryPrice, x.Qty, x.Leverage) * 100m : null,
                OpenFee = x.OpenFee,
                CloseFee = x.CloseFee,
                OpenTime = x.OpenTime,
                CloseTime = x.CloseTime,
                Status = ApiFuturesTradeStatus.Closed
            }).ToList();

            var hasMore = totalClosed > windowStart + pageSize;

            // Open positions are only shown on page 1 of the Orderhistory tab - they're "right now" state,
            // not part of the closed-history pagination window. One live positions call per account - not
            // batchable, each account is a different exchange client/credentials.
            if (includeOpen && page == 1)
            {
                foreach (var account in accounts)
                {
                    try
                    {
                        var client = _clientFactory.Create(account, Mode);
                        var positions = await client.GetPositionsAsync(ct);
                        var openRows = positions.Where(x => x.PositionSize != 0).Select(x => new ApiFuturesTradeRow
                        {
                            ApiKeyId = account.Id,
                            ApiKeyName = account.Name,
                            Symbol = x.Symbol,
                            PositionSide = x.PositionSide,
                            Qty = Math.Abs(x.PositionSize),
                            Value = x.AverageOpenPrice != null ? Math.Abs(x.PositionSize) * x.AverageOpenPrice.Value : null,
                            ProfitAbs = x.UnrealizedPnl,
                            Status = ApiFuturesTradeStatus.Open
                        });
                        items = openRows.Concat(items).ToList();
                    }
                    catch (Exception ex)
                    {
                        // Best-effort - closed history still renders even if one account's live positions call
                        // fails. Logged (previously silent) so a real per-account failure here - which makes
                        // that account's open positions vanish specifically from the "Gesamt" combined view
                        // while its own single-account page is unaffected - is distinguishable from "this
                        // account genuinely has no open positions" instead of looking identical in the UI.
                        _logger.LogWarning(ex, "FuturesController: GetTradePageAsync open-positions fetch failed for account {AccountId} ({AccountName}, {Exchange}, {Environment})",
                            account.Id, account.Name, account.Exchange, account.Environment);
                    }
                }
            }

            return ApiResult<ApiFuturesTradePage>.Ok(new ApiFuturesTradePage { Items = items, HasMore = hasMore });
        }
    }
}
