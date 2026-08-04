using MudBlazor;
using CryptoManager.Net.UI.Authorization;
using CryptoManager.Net.UI.Models.ApiModels.Response;
using CryptoManager.Net.UI.Models;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using CryptoExchange.Net.Objects.Errors;

namespace CryptoManager.Net.UI.Services.Rest
{
    public class SimulatorService : RestService
    {
        public SimulatorService(AuthStateProvider authStateProvider, HttpClient httpClient, ISnackbar snackbar) : base(authStateProvider, httpClient, snackbar)
        {
        }

        public async Task GetPlansAsync(
            Func<IEnumerable<ApiSimulatorPlanSummary>, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int apiKeyId)
        {
            await GetAsync($"simulator/apikeys/{apiKeyId}/plans", onSuccess, onError ?? (x => NotifyError("Get Simulator Plans", x)), true);
        }

        public async Task DeletePlanAsync(
            Func<Task> onSuccess,
            Func<ApiError, Task>? onError,
            int planId)
        {
            await DeleteAsync($"simulator/plans/{planId}", onSuccess, onError ?? (x => NotifyError("Delete Simulator Plan", x)), true);
        }

        /// <summary>Multipart upload - not built on RestService's JSON-body helpers (this is the only file
        /// upload anywhere in the app), so this constructs and sends the request directly rather than adding
        /// a generic multipart method to RestService for a single caller.</summary>
        public async Task ImportPlanAsync(
            Func<ApiSimulatorPlanImportResult, Task> onSuccess,
            Func<ApiError, Task>? onError,
            int apiKeyId,
            string fileName,
            byte[] fileContent)
        {
            var handleError = onError ?? (x => NotifyError("Import Ablaufplan", x));

            var authToken = await _authStateProvider.GetAccessTokenAsync();
            if (authToken == null)
            {
                await handleError(new ApiError { ErrorType = ErrorType.Unauthorized, Message = "Unauthorized" });
                return;
            }

            using var content = new MultipartFormDataContent();
            var filePart = new ByteArrayContent(fileContent);
            filePart.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
            content.Add(filePart, "file", fileName);

            var request = new HttpRequestMessage(HttpMethod.Post, $"simulator/apikeys/{apiKeyId}/plan") { Content = content };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authToken);

            try
            {
                var response = await _httpClient.SendAsync(request);
                var data = await response.Content.ReadFromJsonAsync<ApiResult<ApiSimulatorPlanImportResult>>(_jsonOptions);

                if (data?.Success == true && data.Data != null)
                    await onSuccess(data.Data);
                else
                    await handleError(data?.Errors.FirstOrDefault() ?? new ApiError { ErrorType = ErrorType.Unknown, Message = "Import failed" });
            }
            catch (HttpRequestException)
            {
                await handleError(new ApiError { ErrorType = ErrorType.NetworkError, Message = "Failed to get response" });
            }
            catch (Exception ex)
            {
                await handleError(new ApiError { ErrorType = ErrorType.Unknown, Message = "Unknown exception: " + ex.Message });
            }
        }
    }
}
