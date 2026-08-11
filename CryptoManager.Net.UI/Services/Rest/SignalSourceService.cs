using MudBlazor;
using CryptoManager.Net.UI.Authorization;
using CryptoManager.Net.UI.Models.ApiModels.Response;
using CryptoManager.Net.UI.Models.ApiModels.Requests;

namespace CryptoManager.Net.UI.Services.Rest
{
    public class SignalSourceService : RestService
    {
        public SignalSourceService(AuthStateProvider authStateProvider, HttpClient httpClient, ISnackbar snackbar) : base(authStateProvider, httpClient, snackbar)
        {
        }

        public async Task GetSignalSourcesAsync(
            Func<IEnumerable<ApiSignalSource>, Task> onSuccess,
            Func<ApiError, Task>? onError)
        {
            await GetAsync("signal-sources", onSuccess, onError ?? (x => NotifyError("Get Signal Sources", x)), true);
        }

        public async Task GetDescriptorsAsync(
            Func<List<ApiSignalSourceDescriptor>, Task> onSuccess,
            Func<ApiError, Task>? onError)
        {
            await GetAsync("signal-sources/descriptors", onSuccess, onError ?? (x => NotifyError("Get Signal Source Descriptors", x)), true);
        }

        public async Task AddSignalSourceAsync(
            Func<int, Task> onSuccess,
            Func<ApiError, Task>? onError,
            AddSignalSourceRequest request)
        {
            await PostAsync("signal-sources", onSuccess, onError ?? (x => NotifyError("Add Signal Source", x)), true, request);
        }

        public async Task UpdateSignalSourceAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id,
            UpdateSignalSourceRequest request)
        {
            await PutAsync($"signal-sources/{id}", onSuccess, onError ?? (x => NotifyError("Update Signal Source", x)), true, request);
        }

        public async Task RemoveSignalSourceAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id)
        {
            await DeleteAsync("signal-sources/" + id, onSuccess, onError ?? (x => NotifyError("Delete Signal Source", x)), true);
        }

        public async Task TestSignalSourceAsync(
            Func<bool, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int id)
        {
            await PostAsync($"signal-sources/{id}/test", onSuccess, onError ?? (x => NotifyError("Test Signal Source", x)), true);
        }

        /// <summary>TG-1 chat-setup assistant - one-shot poll, see TelegramChatSetupDialog for the repeated-
        /// call-while-open usage.</summary>
        public async Task DiscoverTelegramChatsAsync(
            Func<IEnumerable<ApiTelegramDiscoveredChat>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int sourceId)
        {
            await PostAsync($"signal-sources/{sourceId}/telegram/discover-chats", onSuccess, onError ?? (x => NotifyError("Discover Telegram Chats", x)), true);
        }

        public async Task PostManualSignalAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int sourceId,
            PostManualSignalRequest request)
        {
            await PostAsync($"signals/manual/{sourceId}", onSuccess, onError ?? (x => NotifyError("Post Manual Signal", x)), true, request);
        }

        // TG-3: parse template / regression test-case management for a Telegram source.

        public async Task GetTelegramTemplatesAsync(
            Func<IEnumerable<ApiTelegramParseTemplate>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int sourceId)
        {
            await GetAsync($"signal-sources/{sourceId}/telegram/templates", onSuccess, onError ?? (x => NotifyError("Get Telegram Templates", x)), true);
        }

        public async Task AddTelegramTemplateAsync(
            Func<int, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int sourceId,
            SaveTelegramParseTemplateRequest request)
        {
            await PostAsync($"signal-sources/{sourceId}/telegram/templates", onSuccess, onError ?? (x => NotifyError("Add Telegram Template", x)), true, request);
        }

        public async Task UpdateTelegramTemplateAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int sourceId,
            int templateId,
            SaveTelegramParseTemplateRequest request)
        {
            await PutAsync($"signal-sources/{sourceId}/telegram/templates/{templateId}", onSuccess, onError ?? (x => NotifyError("Update Telegram Template", x)), true, request);
        }

        public async Task RemoveTelegramTemplateAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int sourceId,
            int templateId)
        {
            await DeleteAsync($"signal-sources/{sourceId}/telegram/templates/{templateId}", onSuccess, onError ?? (x => NotifyError("Delete Telegram Template", x)), true);
        }

        public async Task PreviewTelegramTemplatesAsync(
            Func<List<ApiTelegramParseResult>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int sourceId,
            PreviewTelegramTemplatesRequest request)
        {
            await PostAsync($"signal-sources/{sourceId}/telegram/templates/preview", onSuccess, onError ?? (x => NotifyError("Preview Telegram Templates", x)), true, request);
        }

        public async Task GetTelegramRecentMessagesAsync(
            Func<IEnumerable<ApiTelegramRecentMessage>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int sourceId)
        {
            await GetAsync($"signal-sources/{sourceId}/telegram/recent-messages", onSuccess, onError ?? (x => NotifyError("Get Recent Telegram Messages", x)), true);
        }

        public async Task GetTelegramTestCasesAsync(
            Func<IEnumerable<ApiTelegramParserTestCase>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int sourceId)
        {
            await GetAsync($"signal-sources/{sourceId}/telegram/test-cases", onSuccess, onError ?? (x => NotifyError("Get Telegram Test Cases", x)), true);
        }

        public async Task AddTelegramTestCaseAsync(
            Func<int, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int sourceId,
            AddTelegramParserTestCaseRequest request)
        {
            await PostAsync($"signal-sources/{sourceId}/telegram/test-cases", onSuccess, onError ?? (x => NotifyError("Add Telegram Test Case", x)), true, request);
        }

        public async Task RemoveTelegramTestCaseAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int sourceId,
            int testCaseId)
        {
            await DeleteAsync($"signal-sources/{sourceId}/telegram/test-cases/{testCaseId}", onSuccess, onError ?? (x => NotifyError("Delete Telegram Test Case", x)), true);
        }

        public async Task RunTelegramTestCasesAsync(
            Func<List<ApiTelegramTestCaseResult>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int sourceId)
        {
            await PostAsync($"signal-sources/{sourceId}/telegram/test-cases/run", onSuccess, onError ?? (x => NotifyError("Run Telegram Test Cases", x)), true);
        }
    }
}
