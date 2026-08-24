using MudBlazor;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.UI.Authorization;
using CryptoManager.Net.UI.Models;
using CryptoManager.Net.UI.Models.ApiModels.Response;
using CryptoManager.Net.UI.Models.ApiModels.Requests;

namespace CryptoManager.Net.UI.Services.Rest
{
    public class CopyService : RestService
    {
        /// <summary>
        /// Raised whenever a copy group is added/updated/deleted/paused/resumed, so components that show a
        /// standing summary of groups elsewhere on the page (e.g. NavMenu's Copytrading menu entries) can
        /// refresh without the user needing a full page reload.
        /// </summary>
        public event Action? GroupsChanged;

        public CopyService(AuthStateProvider authStateProvider, HttpClient httpClient, ISnackbar snackbar) : base(authStateProvider, httpClient, snackbar)
        {
        }

        public async Task GetCopyGroupsAsync(
            Func<Page<ApiCopyGroup>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int? page = null,
            int? pageSize = null)
        {
            var parameters = new Dictionary<string, string>();
            if (page != null)
                parameters.Add("page", page.ToString()!);
            if (pageSize != null)
                parameters.Add("pageSize", pageSize.ToString()!);

            await GetPageAsync("copy/groups", onSuccess, onError ?? (x => NotifyError("Get Copy Groups", x)), true, parameters);
        }

        public async Task GetCopyGroupAsync(
            Func<ApiCopyGroupDetails, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id)
        {
            await GetAsync($"copy/groups/{id}", onSuccess, onError ?? (x => NotifyError("Get Copy Group", x)), true);
        }

        public async Task GetGroupTradesTodayAsync(
            Func<ApiCopyGroupTradesToday, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id)
        {
            await GetAsync($"copy/groups/{id}/trades-today", onSuccess, onError ?? (x => NotifyError("Get Copy Group Trades Today", x)), true);
        }

        public async Task GetGroupPnlAsync(
            Func<ApiCopyGroupPnl, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id)
        {
            await GetAsync($"copy/groups/{id}/pnl", onSuccess, onError ?? (x => NotifyError("Get Copy Group Pnl", x)), true);
        }

        public async Task GetGroupPerformanceAsync(
            Func<ApiCopyGroupPerformance, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id,
            int? childAccountId = null)
        {
            var parameters = new Dictionary<string, string>();
            if (childAccountId != null)
                parameters["childAccountId"] = childAccountId.Value.ToString();

            await GetAsync($"copy/groups/{id}/performance", onSuccess, onError ?? (x => NotifyError("Get Copy Group Performance", x)), true, parameters);
        }

        public async Task GetGroupPerformanceChartAsync(
            Func<ApiCopyGroupPerformanceChart, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id,
            string period,
            int? year = null,
            int? month = null,
            int? childAccountId = null)
        {
            var parameters = new Dictionary<string, string> { ["period"] = period };
            if (year != null)
                parameters["year"] = year.Value.ToString();
            if (month != null)
                parameters["month"] = month.Value.ToString();
            if (childAccountId != null)
                parameters["childAccountId"] = childAccountId.Value.ToString();

            await GetAsync($"copy/groups/{id}/performance-chart", onSuccess, onError ?? (x => NotifyError("Get Copy Group Performance Chart", x)), true, parameters);
        }

        public async Task GetChildBalanceAsync(
            Func<ApiChildAccountBalance, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id,
            int childAccountId)
        {
            var parameters = new Dictionary<string, string> { ["childAccountId"] = childAccountId.ToString() };
            await GetAsync($"copy/groups/{id}/child-balance", onSuccess, onError ?? (x => NotifyError("Get Child Balance", x)), true, parameters);
        }

        public async Task GetChildCalendarAsync(
            Func<IEnumerable<ApiCopyChildCalendarDay>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id,
            int childAccountId,
            int year,
            int month)
        {
            var parameters = new Dictionary<string, string>
            {
                ["childAccountId"] = childAccountId.ToString(),
                ["year"] = year.ToString(),
                ["month"] = month.ToString()
            };
            await GetAsync($"copy/groups/{id}/child-calendar", onSuccess, onError ?? (x => NotifyError("Get Child Calendar", x)), true, parameters);
        }

        public async Task GetChildPnlBySymbolAsync(
            Func<IEnumerable<ApiCopyChildSymbolPnl>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id,
            int childAccountId,
            string period = "7d")
        {
            var parameters = new Dictionary<string, string> { ["childAccountId"] = childAccountId.ToString(), ["period"] = period };
            await GetAsync($"copy/groups/{id}/child-pnl-by-symbol", onSuccess, onError ?? (x => NotifyError("Get Child Pnl By Symbol", x)), true, parameters);
        }

        public async Task AddCopyGroupAsync(
            Func<int, Task> onSuccess,
            Func<ApiError, Task>? onError,
            AddCopyGroupRequest request)
        {
            await PostAsync("copy/groups", async (int id) =>
            {
                GroupsChanged?.Invoke();
                await onSuccess(id);
            }, onError ?? (x => NotifyError("Add Copy Group", x)), true, request);
        }

        public async Task UpdateCopyGroupAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id,
            UpdateCopyGroupRequest request)
        {
            await PutAsync($"copy/groups/{id}", async () =>
            {
                GroupsChanged?.Invoke();
                await onSuccess();
            }, onError ?? (x => NotifyError("Update Copy Group", x)), true, request);
        }

        public async Task DeleteCopyGroupAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id,
            bool force = false)
        {
            var path = force ? $"copy/groups/{id}?force=true" : $"copy/groups/{id}";
            await DeleteAsync(path, async () =>
            {
                GroupsChanged?.Invoke();
                await onSuccess();
            }, onError ?? (x => NotifyError("Delete Copy Group", x)), true);
        }

        public async Task PauseCopyGroupAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id)
        {
            await PostAsync($"copy/groups/{id}/pause", async () =>
            {
                GroupsChanged?.Invoke();
                await onSuccess();
            }, onError ?? (x => NotifyError("Pause Copy Group", x)), true);
        }

        public async Task ResumeCopyGroupAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id)
        {
            await PostAsync($"copy/groups/{id}/resume", async () =>
            {
                GroupsChanged?.Invoke();
                await onSuccess();
            }, onError ?? (x => NotifyError("Resume Copy Group", x)), true);
        }

        public async Task AddCopyLinkAsync(
            Func<int, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            AddCopyLinkRequest request)
        {
            await PostAsync($"copy/groups/{groupId}/links", onSuccess, onError ?? (x => NotifyError("Add Copy Link", x)), true, request);
        }

        public async Task UpdateCopyLinkAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int linkId,
            UpdateCopyLinkRequest request)
        {
            await PutAsync($"copy/groups/{groupId}/links/{linkId}", onSuccess, onError ?? (x => NotifyError("Update Copy Link", x)), true, request);
        }

        /// <summary>Clears CopyLink.CopyingStopped - the only way it's ever cleared once EquityGuardService (or the Phase 4 stop-copying toggle) sets it. Does not re-enable Equityguard/the stop-copying settings themselves.</summary>
        public async Task ReactivateCopyLinkAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int linkId)
        {
            await PostAsync($"copy/groups/{groupId}/links/{linkId}/reactivate", onSuccess, onError ?? (x => NotifyError("Reactivate Copy Link", x)), true);
        }

        public async Task SetHideNonTradableSymbolsAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int linkId,
            bool value)
        {
            await PutAsync($"copy/groups/{groupId}/links/{linkId}/hide-non-tradable?value={value}", onSuccess, onError ?? (x => NotifyError("Nicht handelbare Coins ausblenden", x)), true);
        }

        public async Task DeleteCopyLinkAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int linkId,
            bool force = false)
        {
            var path = force ? $"copy/groups/{groupId}/links/{linkId}?force=true" : $"copy/groups/{groupId}/links/{linkId}";
            await DeleteAsync(path, onSuccess, onError ?? (x => NotifyError("Delete Copy Link", x)), true);
        }

        public async Task GetCopyJournalAsync(
            Func<Page<ApiCopyJournalEntry>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int? groupId = null,
            DateTime? from = null,
            DateTime? to = null,
            CopyJournalEventType? eventType = null,
            int? page = null,
            int? pageSize = null)
        {
            var parameters = new Dictionary<string, string>();
            if (groupId != null)
                parameters.Add("groupId", groupId.ToString()!);
            if (from != null)
                parameters.Add("from", from.Value.ToString("O"));
            if (to != null)
                parameters.Add("to", to.Value.ToString("O"));
            if (eventType != null)
                parameters.Add("eventType", eventType.ToString()!);
            if (page != null)
                parameters.Add("page", page.ToString()!);
            if (pageSize != null)
                parameters.Add("pageSize", pageSize.ToString()!);

            await GetPageAsync("copy/journal", onSuccess, onError ?? (x => NotifyError("Get Copy Journal", x)), true, parameters);
        }

        public async Task GetCopySyncStatusAsync(
            Func<IEnumerable<ApiCopySyncStatus>, Task> onSuccess,
            Func<ApiError, Task>? onError)
        {
            await GetAsync("copy/sync-status", onSuccess, onError ?? (x => NotifyError("Get Copy Sync Status", x)), true);
        }

        public async Task GetCopyPositionsAsync(
            Func<IEnumerable<ApiCopyPosition>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int childAccountId)
        {
            var parameters = new Dictionary<string, string> { ["childAccountId"] = childAccountId.ToString() };
            await GetAsync($"copy/groups/{groupId}/positions", onSuccess, onError ?? (x => NotifyError("Get Copy Positions", x)), true, parameters);
        }

        public async Task GetCopyPnlHistoryAsync(
            Func<ApiCopyReconciliationPage, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int childAccountId,
            int page = 1,
            int pageSize = 50)
        {
            var parameters = new Dictionary<string, string> { ["childAccountId"] = childAccountId.ToString(), ["page"] = page.ToString(), ["pageSize"] = pageSize.ToString() };
            await GetAsync($"copy/groups/{groupId}/pnl-history", onSuccess, onError ?? (x => NotifyError("Get Copy PnL History", x)), true, parameters);
        }

        public async Task GetCopyOrderHistoryAsync(
            Func<ApiCopyReconciliationPage, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int childAccountId,
            int page = 1,
            int pageSize = 50)
        {
            var parameters = new Dictionary<string, string> { ["childAccountId"] = childAccountId.ToString(), ["page"] = page.ToString(), ["pageSize"] = pageSize.ToString() };
            await GetAsync($"copy/groups/{groupId}/order-history", onSuccess, onError ?? (x => NotifyError("Get Copy Order History", x)), true, parameters);
        }

        public async Task CloseCopyPositionAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            string symbol,
            int childAccountId,
            SharedPositionSide side)
        {
            await PostAsync($"copy/groups/{groupId}/positions/{symbol}/close?childAccountId={childAccountId}&side={side}", onSuccess, onError ?? (x => NotifyError("Close Copy Position", x)), true);
        }

        public async Task SyncCopyPositionAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            string symbol,
            int childAccountId,
            SharedPositionSide side,
            decimal? slippageTolerancePct = null)
        {
            var path = $"copy/groups/{groupId}/positions/{symbol}/sync?childAccountId={childAccountId}&side={side}";
            if (slippageTolerancePct != null)
                path += $"&slippageTolerancePct={slippageTolerancePct.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
            await PostAsync(path, onSuccess, onError ?? (x => NotifyError("Sync Copy Position", x)), true);
        }

        public async Task SetPositionTpSlAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            string symbol,
            int childAccountId,
            SharedPositionSide side,
            decimal? tpPrice,
            decimal? slPrice)
        {
            var path = $"copy/groups/{groupId}/positions/{symbol}/set-tpsl?childAccountId={childAccountId}&side={side}";
            if (tpPrice != null)
                path += $"&tpPrice={tpPrice.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
            if (slPrice != null)
                path += $"&slPrice={slPrice.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
            await PostAsync(path, onSuccess, onError ?? (x => NotifyError("Set Position TP/SL", x)), true);
        }

        public async Task GetChildSymbolCandidatesAsync(
            Func<ApiChildSymbolCandidates, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            string symbol,
            int childAccountId)
        {
            var parameters = new Dictionary<string, string> { ["childAccountId"] = childAccountId.ToString() };
            await GetAsync($"copy/groups/{groupId}/positions/{symbol}/child-symbol-candidates", onSuccess, onError ?? (x => NotifyError("Get Child Symbol Candidates", x)), true, parameters);
        }

        public async Task SetSymbolMappingAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            string symbol,
            int childAccountId,
            string childBaseAsset,
            string childQuoteAsset)
        {
            var path = $"copy/groups/{groupId}/positions/{symbol}/symbol-mapping?childAccountId={childAccountId}&childBaseAsset={Uri.EscapeDataString(childBaseAsset)}&childQuoteAsset={Uri.EscapeDataString(childQuoteAsset)}";
            await PostAsync(path, onSuccess, onError ?? (x => NotifyError("Set Symbol Mapping", x)), true);
        }

        public async Task StopCopyingPositionAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            string symbol,
            int childAccountId,
            SharedPositionSide side)
        {
            await PostAsync($"copy/groups/{groupId}/positions/{symbol}/stop-copying?childAccountId={childAccountId}&side={side}", onSuccess, onError ?? (x => NotifyError("Stop Copying Position", x)), true);
        }

        public async Task PauseCopyingPositionAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            string symbol,
            int childAccountId,
            SharedPositionSide side)
        {
            await PostAsync($"copy/groups/{groupId}/positions/{symbol}/pause-copying?childAccountId={childAccountId}&side={side}", onSuccess, onError ?? (x => NotifyError("Pause Copying Position", x)), true);
        }

        public async Task ResumeCopyingPositionAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            string symbol,
            int childAccountId,
            SharedPositionSide side)
        {
            await PostAsync($"copy/groups/{groupId}/positions/{symbol}/resume-copying?childAccountId={childAccountId}&side={side}", onSuccess, onError ?? (x => NotifyError("Resume Copying Position", x)), true);
        }

        /// <summary>Force-copies a specific entry previously rejected by one of the link's optional
        /// copy-rules (ApiCopyPosition.ForceCopyableTradeId) - see CopyController.ForceCopyAsync.</summary>
        public async Task ForceCopyPositionAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int copyTradeId)
        {
            await PostAsync($"copy/groups/{groupId}/copy-trades/{copyTradeId}/force-copy", onSuccess, onError ?? (x => NotifyError("Force Copy Position", x)), true);
        }

        /// <summary>Records a "no" answer to the "retry with larger price tolerance?" prompt (CopytradingPositionsPage) so the decision is visible in the position's Detail history, not just the original failure.</summary>
        public async Task LogSyncRetryDeclinedAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            string symbol,
            int childAccountId,
            SharedPositionSide side)
        {
            await PostAsync($"copy/groups/{groupId}/positions/{symbol}/sync-retry-declined?childAccountId={childAccountId}&side={side}", onSuccess, onError ?? (x => NotifyError("Log Sync Retry Declined", x)), true);
        }

        public async Task GetCopyPositionHistoryAsync(
            Func<IEnumerable<ApiCopyJournalEntry>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            string symbol,
            int childAccountId,
            SharedPositionSide side)
        {
            var parameters = new Dictionary<string, string> { ["childAccountId"] = childAccountId.ToString(), ["side"] = side.ToString() };
            await GetAsync($"copy/groups/{groupId}/positions/{symbol}/history", onSuccess, onError ?? (x => NotifyError("Get Copy Position History", x)), true, parameters);
        }
    }
}
