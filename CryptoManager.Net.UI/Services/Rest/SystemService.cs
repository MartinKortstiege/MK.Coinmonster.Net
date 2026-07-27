using MudBlazor;
using CryptoManager.Net.UI.Authorization;
using CryptoManager.Net.UI.Models.ApiModels.Response;

namespace CryptoManager.Net.UI.Services.Rest
{
    public class SystemService : RestService
    {
        public SystemService(AuthStateProvider authStateProvider, HttpClient httpClient, ISnackbar snackbar) : base(authStateProvider, httpClient, snackbar)
        {
        }

        public async Task GetVersionAsync(
            Func<ApiVersionInfo, Task> onSuccess,
            Func<ApiError, Task>? onError)
        {
            await GetAsync("system/version", onSuccess, onError ?? (x => NotifyError("Get Version", x)), false);
        }
    }
}
