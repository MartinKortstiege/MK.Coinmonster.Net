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

        public async Task PostManualSignalAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int sourceId,
            PostManualSignalRequest request)
        {
            await PostAsync($"signals/manual/{sourceId}", onSuccess, onError ?? (x => NotifyError("Post Manual Signal", x)), true, request);
        }
    }
}
