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

        public async Task GetSignalJournalAsync(
            Func<Page<ApiSignalJournalEntry>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int? groupId = null,
            int? page = null,
            int? pageSize = null)
        {
            var parameters = new Dictionary<string, string>();
            if (groupId != null)
                parameters.Add("groupId", groupId.ToString()!);
            if (page != null)
                parameters.Add("page", page.ToString()!);
            if (pageSize != null)
                parameters.Add("pageSize", pageSize.ToString()!);

            await GetPageAsync("signal/journal", onSuccess, onError ?? (x => NotifyError("Get Signal Journal", x)), true, parameters);
        }
    }
}
