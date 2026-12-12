using MudBlazor;
using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.UI.Authorization;
using CryptoManager.Net.UI.Models;
using CryptoManager.Net.UI.Models.ApiModels.Response;
using CryptoManager.Net.UI.Models.ApiModels.Requests;

namespace CryptoManager.Net.UI.Services.Rest
{
    /// <summary>REST client for Signal-Trading group/link management (ST-3) - mirrors CopyService's own
    /// shape/conventions one-to-one.</summary>
    public class SignalService : RestService
    {
        /// <summary>Mirrors CopyService.GroupsChanged - lets NavMenu's Signal-Trading menu entries refresh
        /// without a full page reload.</summary>
        public event Action? GroupsChanged;

        public SignalService(AuthStateProvider authStateProvider, HttpClient httpClient, ISnackbar snackbar) : base(authStateProvider, httpClient, snackbar)
        {
        }

        public async Task GetSignalGroupsAsync(
            Func<Page<ApiSignalGroup>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int? page = null,
            int? pageSize = null)
        {
            var parameters = new Dictionary<string, string>();
            if (page != null)
                parameters.Add("page", page.ToString()!);
            if (pageSize != null)
                parameters.Add("pageSize", pageSize.ToString()!);

            await GetPageAsync("signal/groups", onSuccess, onError ?? (x => NotifyError("Get Signal Groups", x)), true, parameters);
        }

        public async Task GetSignalGroupAsync(
            Func<ApiSignalGroupDetails, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id)
        {
            await GetAsync($"signal/groups/{id}", onSuccess, onError ?? (x => NotifyError("Get Signal Group", x)), true);
        }

        public async Task AddSignalGroupAsync(
            Func<int, Task> onSuccess,
            Func<ApiError, Task>? onError,
            AddSignalGroupRequest request)
        {
            await PostAsync("signal/groups", async (int id) =>
            {
                GroupsChanged?.Invoke();
                await onSuccess(id);
            }, onError ?? (x => NotifyError("Add Signal Group", x)), true, request);
        }

        public async Task UpdateSignalGroupAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id,
            UpdateSignalGroupRequest request)
        {
            await PutAsync($"signal/groups/{id}", async () =>
            {
                GroupsChanged?.Invoke();
                await onSuccess();
            }, onError ?? (x => NotifyError("Update Signal Group", x)), true, request);
        }

        public async Task DeleteSignalGroupAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id)
        {
            await DeleteAsync($"signal/groups/{id}", async () =>
            {
                GroupsChanged?.Invoke();
                await onSuccess();
            }, onError ?? (x => NotifyError("Delete Signal Group", x)), true);
        }

        public async Task PauseSignalGroupAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id)
        {
            await PostAsync($"signal/groups/{id}/pause", async () =>
            {
                GroupsChanged?.Invoke();
                await onSuccess();
            }, onError ?? (x => NotifyError("Pause Signal Group", x)), true);
        }

        public async Task ResumeSignalGroupAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id)
        {
            await PostAsync($"signal/groups/{id}/resume", async () =>
            {
                GroupsChanged?.Invoke();
                await onSuccess();
            }, onError ?? (x => NotifyError("Resume Signal Group", x)), true);
        }

        public async Task AddSignalLinkAsync(
            Func<int, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            AddSignalLinkRequest request)
        {
            await PostAsync($"signal/groups/{groupId}/links", onSuccess, onError ?? (x => NotifyError("Add Signal Link", x)), true, request);
        }

        public async Task UpdateSignalLinkAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int linkId,
            UpdateSignalLinkRequest request)
        {
            await PutAsync($"signal/groups/{groupId}/links/{linkId}", onSuccess, onError ?? (x => NotifyError("Update Signal Link", x)), true, request);
        }

        public async Task DeleteSignalLinkAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int linkId)
        {
            await DeleteAsync($"signal/groups/{groupId}/links/{linkId}", onSuccess, onError ?? (x => NotifyError("Delete Signal Link", x)), true);
        }

        public async Task AddSymbolBlockAsync(
            Func<int, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int linkId,
            string symbol,
            SharedPositionSide side)
        {
            await PostAsync($"signal/groups/{groupId}/links/{linkId}/symbol-blocks", onSuccess, onError ?? (x => NotifyError("Add Symbol Block", x)), true,
                new AddSignalLinkSymbolBlockRequest { Symbol = symbol, PositionSide = side });
        }

        public async Task RemoveSymbolBlockAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int linkId,
            int blockId)
        {
            await DeleteAsync($"signal/groups/{groupId}/links/{linkId}/symbol-blocks/{blockId}", onSuccess, onError ?? (x => NotifyError("Remove Symbol Block", x)), true);
        }

        /// <summary>ST-5 kill-switch - closes every open SignalTrade in the group, pauses the group and every
        /// link. GroupsChanged fires so NavMenu/the group page pick up the new Paused status.</summary>
        public async Task PanicAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId)
        {
            await PostAsync($"signal/groups/{groupId}/panic", async () =>
            {
                GroupsChanged?.Invoke();
                await onSuccess();
            }, onError ?? (x => NotifyError("Panic", x)), true);
        }

        public async Task GetPendingApprovalsAsync(
            Func<IEnumerable<ApiSignalPendingApproval>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId)
        {
            await GetAsync($"signal/groups/{groupId}/approvals", onSuccess, onError ?? (x => NotifyError("Get Pending Approvals", x)), true);
        }

        public async Task ApprovePendingApprovalAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int approvalId)
        {
            await PostAsync($"signal/groups/{groupId}/approvals/{approvalId}/approve", onSuccess, onError ?? (x => NotifyError("Approve", x)), true);
        }

        public async Task RejectPendingApprovalAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int approvalId)
        {
            await PostAsync($"signal/groups/{groupId}/approvals/{approvalId}/reject", onSuccess, onError ?? (x => NotifyError("Reject", x)), true);
        }

        // TG-4: ambiguous-correlation candidate-selection approvals.

        public async Task GetCorrelationApprovalsAsync(
            Func<IEnumerable<ApiSignalCorrelationPendingApproval>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId)
        {
            await GetAsync($"signal/groups/{groupId}/correlation-approvals", onSuccess, onError ?? (x => NotifyError("Get Correlation Approvals", x)), true);
        }

        public async Task ResolveCorrelationApprovalAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int approvalId,
            ResolveSignalCorrelationApprovalRequest request)
        {
            await PostAsync($"signal/groups/{groupId}/correlation-approvals/{approvalId}/resolve", onSuccess, onError ?? (x => NotifyError("Resolve Correlation Approval", x)), true, request);
        }

        public async Task RejectCorrelationApprovalAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int approvalId)
        {
            await PostAsync($"signal/groups/{groupId}/correlation-approvals/{approvalId}/reject", onSuccess, onError ?? (x => NotifyError("Reject Correlation Approval", x)), true);
        }

        public async Task GetSignalJournalAsync(
            Func<Page<ApiSignalJournalEntry>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int? groupId = null,
            string? symbol = null,
            DateTime? from = null,
            DateTime? to = null,
            SignalJournalLevel? level = null,
            int? page = null,
            int? pageSize = null)
        {
            var parameters = new Dictionary<string, string>();
            if (groupId != null)
                parameters.Add("groupId", groupId.ToString()!);
            if (!string.IsNullOrWhiteSpace(symbol))
                parameters.Add("symbol", symbol);
            if (from != null)
                parameters.Add("from", from.Value.ToString("O"));
            if (to != null)
                parameters.Add("to", to.Value.ToString("O"));
            if (level != null)
                parameters.Add("level", level.Value.ToString());
            if (page != null)
                parameters.Add("page", page.ToString()!);
            if (pageSize != null)
                parameters.Add("pageSize", pageSize.ToString()!);

            await GetPageAsync("signal/journal", onSuccess, onError ?? (x => NotifyError("Get Signal Journal", x)), true, parameters);
        }

        public async Task GetSignalPositionsAsync(
            Func<IEnumerable<ApiSignalPosition>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int childApiKeyId)
        {
            var parameters = new Dictionary<string, string> { ["childApiKeyId"] = childApiKeyId.ToString() };
            await GetAsync($"signal/groups/{groupId}/positions", onSuccess, onError ?? (x => NotifyError("Get Signal Positions", x)), true, parameters);
        }

        public async Task CloseSignalPositionAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            string symbol,
            int childApiKeyId,
            SharedPositionSide side)
        {
            await PostAsync($"signal/groups/{groupId}/positions/{symbol}/close?childApiKeyId={childApiKeyId}&side={side}", onSuccess, onError ?? (x => NotifyError("Close Signal Position", x)), true);
        }

        public async Task GetSignalPnlHistoryAsync(
            Func<ApiSignalTradeHistoryPage, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int childApiKeyId,
            int page = 1,
            int pageSize = 50)
        {
            var parameters = new Dictionary<string, string> { ["childApiKeyId"] = childApiKeyId.ToString(), ["page"] = page.ToString(), ["pageSize"] = pageSize.ToString() };
            await GetAsync($"signal/groups/{groupId}/pnl-history", onSuccess, onError ?? (x => NotifyError("Get Signal PnL History", x)), true, parameters);
        }

        public async Task GetSignalOrderHistoryAsync(
            Func<ApiSignalTradeHistoryPage, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int childApiKeyId,
            int page = 1,
            int pageSize = 50)
        {
            var parameters = new Dictionary<string, string> { ["childApiKeyId"] = childApiKeyId.ToString(), ["page"] = page.ToString(), ["pageSize"] = pageSize.ToString() };
            await GetAsync($"signal/groups/{groupId}/order-history", onSuccess, onError ?? (x => NotifyError("Get Signal Order History", x)), true, parameters);
        }

        public async Task GetSignalGroupPerformanceAsync(
            Func<ApiSignalGroupPerformance, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int childApiKeyId)
        {
            var parameters = new Dictionary<string, string> { ["childApiKeyId"] = childApiKeyId.ToString() };
            await GetAsync($"signal/groups/{groupId}/performance", onSuccess, onError ?? (x => NotifyError("Get Signal Group Performance", x)), true, parameters);
        }

        public async Task GetSignalGroupPerformanceChartAsync(
            Func<ApiSignalGroupPerformanceChart, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int childApiKeyId,
            string period = "30d",
            int? year = null,
            int? month = null)
        {
            var parameters = new Dictionary<string, string> { ["childApiKeyId"] = childApiKeyId.ToString(), ["period"] = period };
            if (year != null)
                parameters["year"] = year.Value.ToString();
            if (month != null)
                parameters["month"] = month.Value.ToString();

            await GetAsync($"signal/groups/{groupId}/performance-chart", onSuccess, onError ?? (x => NotifyError("Get Signal Group Performance Chart", x)), true, parameters);
        }

        public async Task GetSignalChildBalanceAsync(
            Func<ApiChildAccountBalance, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int childApiKeyId)
        {
            var parameters = new Dictionary<string, string> { ["childApiKeyId"] = childApiKeyId.ToString() };
            await GetAsync($"signal/groups/{groupId}/child-balance", onSuccess, onError ?? (x => NotifyError("Get Signal Child Balance", x)), true, parameters);
        }

        public async Task GetSignalChildCalendarAsync(
            Func<IEnumerable<ApiCopyChildCalendarDay>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int childApiKeyId,
            int year,
            int month)
        {
            var parameters = new Dictionary<string, string> { ["childApiKeyId"] = childApiKeyId.ToString(), ["year"] = year.ToString(), ["month"] = month.ToString() };
            await GetAsync($"signal/groups/{groupId}/child-calendar", onSuccess, onError ?? (x => NotifyError("Get Signal Child Calendar", x)), true, parameters);
        }

        public async Task GetSignalChildPnlBySymbolAsync(
            Func<IEnumerable<ApiCopyChildSymbolPnl>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int childApiKeyId,
            string period = "7d")
        {
            var parameters = new Dictionary<string, string> { ["childApiKeyId"] = childApiKeyId.ToString(), ["period"] = period };
            await GetAsync($"signal/groups/{groupId}/child-pnl-by-symbol", onSuccess, onError ?? (x => NotifyError("Get Signal Child Pnl By Symbol", x)), true, parameters);
        }

        public async Task GetSignalStatsAsync(
            Func<ApiSignalStats, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int groupId,
            int? signalLinkId = null)
        {
            var parameters = new Dictionary<string, string>();
            if (signalLinkId != null)
                parameters["signalLinkId"] = signalLinkId.Value.ToString();

            await GetAsync($"signal/groups/{groupId}/stats", onSuccess, onError ?? (x => NotifyError("Get Signal Stats", x)), true, parameters);
        }
    }
}
