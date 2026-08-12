using System.Net.Http.Json;
using CryptoManager.Net.UI.Authorization;
using CryptoManager.Net.UI.Models.ApiModels.Requests;
using CryptoManager.Net.UI.Models.ApiModels.Response;
using MudBlazor;

namespace CryptoManager.Net.UI.Services.Rest
{
    public class LoginService : RestService
    {
        public LoginService(AuthStateProvider authProvider, HttpClient httpClient, ISnackbar snackbar) 
            : base(authProvider, httpClient, snackbar)
        {
        }

        public async Task<ApiResult<ApiUser>> LoginAsync(string email, string password)
        {
            var uri = "users/login";
            try
            {
                var request = new HttpRequestMessage();
                var result = await _httpClient.PostAsJsonAsync(uri, new Dictionary<string, string> { { "email", email }, { "password", password } });
                if (!result.IsSuccessStatusCode)
                    return new ApiResult<ApiUser> { Success = false, Errors = [new ApiError { Message = "Login failed" }] };

                var data = await result.Content.ReadFromJsonAsync<ApiResult<ApiUser>>(_jsonOptions);
                if (!data!.Success)
                    return new ApiResult<ApiUser> { Success = false, Errors = data.Errors };

                await _authStateProvider.LoginAsync(data.Data!);
                return new ApiResult<ApiUser> { Success = true, Data = data.Data };
            }
            catch (Exception ex)
            {
                return new ApiResult<ApiUser> { Success = false, Errors = [new ApiError { Message = ex.Message }] };
            }
        }

        public async Task<ApiResult<ApiUser>> RegisterAsync(string email, string password)
        {
            var uri = "users/register";
            try
            {
                var request = new HttpRequestMessage();
                var result = await _httpClient.PostAsJsonAsync(uri, new Dictionary<string, string> { { "email", email }, { "password", password } });
                if (!result.IsSuccessStatusCode)
                    return new ApiResult<ApiUser> { Success = false, Errors = [new ApiError { Message = "Registration failed" }] };

                var data = await result.Content.ReadFromJsonAsync<ApiResult<ApiUser>>(_jsonOptions);
                if (!data!.Success)
                    return new ApiResult<ApiUser> { Success = false, Errors = data.Errors };

                // No Jwt anymore - registration now requires confirming the email address first (see
                // ConfirmEmailAsync below), so there's nothing to log in with yet.
                if (!string.IsNullOrEmpty(data.Data!.Jwt))
                    await _authStateProvider.LoginAsync(data.Data);
                return new ApiResult<ApiUser> { Success = true, Data = data.Data };
            }
            catch (Exception ex)
            {
                return new ApiResult<ApiUser> { Success = false, Errors = [new ApiError { Message = ex.Message }] };
            }
        }

        public async Task<ApiResult<ApiUser>> ConfirmEmailAsync(string token)
        {
            var uri = "users/confirm-email";
            try
            {
                var result = await _httpClient.PostAsJsonAsync(uri, new ConfirmEmailRequest { Token = token });
                if (!result.IsSuccessStatusCode)
                    return new ApiResult<ApiUser> { Success = false, Errors = [new ApiError { Message = "Confirmation failed" }] };

                var data = await result.Content.ReadFromJsonAsync<ApiResult<ApiUser>>(_jsonOptions);
                if (!data!.Success)
                    return new ApiResult<ApiUser> { Success = false, Errors = data.Errors };

                await _authStateProvider.LoginAsync(data.Data!);
                return new ApiResult<ApiUser> { Success = true, Data = data.Data };
            }
            catch (Exception ex)
            {
                return new ApiResult<ApiUser> { Success = false, Errors = [new ApiError { Message = ex.Message }] };
            }
        }

        public async Task<ApiResult> ResendConfirmationAsync(string email)
        {
            var uri = "users/resend-confirmation";
            try
            {
                var result = await _httpClient.PostAsJsonAsync(uri, new ResendConfirmationRequest { Email = email });
                if (!result.IsSuccessStatusCode)
                    return new ApiResult { Success = false, Errors = [new ApiError { Message = "Request failed" }] };

                var data = await result.Content.ReadFromJsonAsync<ApiResult>(_jsonOptions);
                return new ApiResult { Success = data!.Success, Errors = data.Errors };
            }
            catch (Exception ex)
            {
                return new ApiResult { Success = false, Errors = [new ApiError { Message = ex.Message }] };
            }
        }

        public async Task<ApiResult> ForgotPasswordAsync(string email)
        {
            var uri = "users/forgot-password";
            try
            {
                var result = await _httpClient.PostAsJsonAsync(uri, new ForgotPasswordRequest { Email = email });
                if (!result.IsSuccessStatusCode)
                    return new ApiResult { Success = false, Errors = [new ApiError { Message = "Request failed" }] };

                var data = await result.Content.ReadFromJsonAsync<ApiResult>(_jsonOptions);
                return new ApiResult { Success = data!.Success, Errors = data.Errors };
            }
            catch (Exception ex)
            {
                return new ApiResult { Success = false, Errors = [new ApiError { Message = ex.Message }] };
            }
        }

        public async Task<ApiResult<ApiUser>> ResetPasswordAsync(string token, string newPassword)
        {
            var uri = "users/reset-password";
            try
            {
                var result = await _httpClient.PostAsJsonAsync(uri, new ResetPasswordRequest { Token = token, NewPassword = newPassword });
                if (!result.IsSuccessStatusCode)
                    return new ApiResult<ApiUser> { Success = false, Errors = [new ApiError { Message = "Reset failed" }] };

                var data = await result.Content.ReadFromJsonAsync<ApiResult<ApiUser>>(_jsonOptions);
                if (!data!.Success)
                    return new ApiResult<ApiUser> { Success = false, Errors = data.Errors };

                await _authStateProvider.LoginAsync(data.Data!);
                return new ApiResult<ApiUser> { Success = true, Data = data.Data };
            }
            catch (Exception ex)
            {
                return new ApiResult<ApiUser> { Success = false, Errors = [new ApiError { Message = ex.Message }] };
            }
        }

        public async Task<ApiResult> UpdateTelegramChatIdAsync(string chatId)
        {
            try
            {
                var authToken = await _authStateProvider.GetAccessTokenAsync();
                var request = new HttpRequestMessage(HttpMethod.Put, "users/telegram-chat-id")
                {
                    Content = JsonContent.Create(new UpdateTelegramChatIdRequest { ChatId = chatId })
                };
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", authToken);

                var result = await _httpClient.SendAsync(request);
                if (!result.IsSuccessStatusCode)
                    return new ApiResult { Success = false, Errors = [new ApiError { Message = "Update failed" }] };

                var data = await result.Content.ReadFromJsonAsync<ApiResult>(_jsonOptions);
                return new ApiResult { Success = data!.Success, Errors = data.Errors };
            }
            catch (Exception ex)
            {
                return new ApiResult { Success = false, Errors = [new ApiError { Message = ex.Message }] };
            }
        }

        public async Task<ApiResult> SendTelegramTestMessageAsync()
        {
            try
            {
                var authToken = await _authStateProvider.GetAccessTokenAsync();
                var request = new HttpRequestMessage(HttpMethod.Post, "users/telegram-test-message");
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", authToken);

                var result = await _httpClient.SendAsync(request);
                if (!result.IsSuccessStatusCode)
                    return new ApiResult { Success = false, Errors = [new ApiError { Message = "Send failed" }] };

                var data = await result.Content.ReadFromJsonAsync<ApiResult>(_jsonOptions);
                return new ApiResult { Success = data!.Success, Errors = data.Errors };
            }
            catch (Exception ex)
            {
                return new ApiResult { Success = false, Errors = [new ApiError { Message = ex.Message }] };
            }
        }

        public async Task<ApiResult> UpdateTelegramAlertsTopicIdAsync(string topicId)
        {
            try
            {
                var authToken = await _authStateProvider.GetAccessTokenAsync();
                var request = new HttpRequestMessage(HttpMethod.Put, "users/telegram-alerts-topic-id")
                {
                    Content = JsonContent.Create(new UpdateTelegramAlertsTopicRequest { TopicId = topicId })
                };
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", authToken);

                var result = await _httpClient.SendAsync(request);
                if (!result.IsSuccessStatusCode)
                    return new ApiResult { Success = false, Errors = [new ApiError { Message = "Update failed" }] };

                var data = await result.Content.ReadFromJsonAsync<ApiResult>(_jsonOptions);
                return new ApiResult { Success = data!.Success, Errors = data.Errors };
            }
            catch (Exception ex)
            {
                return new ApiResult { Success = false, Errors = [new ApiError { Message = ex.Message }] };
            }
        }

        /// <summary>Telegram-Themen discovery wizard - see UsersController.DiscoverTelegramTopicsAsync's own
        /// doc comment. Used both from the Profile page (Alerts topic) and CopyGroupDialog (per-group topic).</summary>
        public async Task<ApiResult<IEnumerable<ApiTelegramDiscoveredTopic>>> DiscoverTelegramTopicsAsync()
        {
            try
            {
                var authToken = await _authStateProvider.GetAccessTokenAsync();
                var request = new HttpRequestMessage(HttpMethod.Post, "users/telegram-discover-topics");
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", authToken);

                var result = await _httpClient.SendAsync(request);
                if (!result.IsSuccessStatusCode)
                    return new ApiResult<IEnumerable<ApiTelegramDiscoveredTopic>> { Success = false, Errors = [new ApiError { Message = "Discover failed" }] };

                var data = await result.Content.ReadFromJsonAsync<ApiResult<IEnumerable<ApiTelegramDiscoveredTopic>>>(_jsonOptions);
                return new ApiResult<IEnumerable<ApiTelegramDiscoveredTopic>> { Success = data!.Success, Errors = data.Errors, Data = data.Data };
            }
            catch (Exception ex)
            {
                return new ApiResult<IEnumerable<ApiTelegramDiscoveredTopic>> { Success = false, Errors = [new ApiError { Message = ex.Message }] };
            }
        }

        public async Task<ApiResult> UpdateProfileAsync(string? username, string? avatarUrl)
        {
            try
            {
                var authToken = await _authStateProvider.GetAccessTokenAsync();
                var request = new HttpRequestMessage(HttpMethod.Put, "users/profile")
                {
                    Content = JsonContent.Create(new UpdateProfileRequest { Username = username, AvatarUrl = avatarUrl })
                };
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", authToken);

                var result = await _httpClient.SendAsync(request);
                if (!result.IsSuccessStatusCode)
                    return new ApiResult { Success = false, Errors = [new ApiError { Message = "Update failed" }] };

                var data = await result.Content.ReadFromJsonAsync<ApiResult>(_jsonOptions);
                return new ApiResult { Success = data!.Success, Errors = data.Errors };
            }
            catch (Exception ex)
            {
                return new ApiResult { Success = false, Errors = [new ApiError { Message = ex.Message }] };
            }
        }

        public async Task<ApiResult> UpdateNotificationPreferencesAsync(bool notifyInfoEmail, bool notifyInfoTelegram, bool notifyAlertEmail, bool notifyAlertTelegram, bool notifyCloseEmail, bool notifyCloseTelegram)
        {
            try
            {
                var authToken = await _authStateProvider.GetAccessTokenAsync();
                var request = new HttpRequestMessage(HttpMethod.Put, "users/notification-preferences")
                {
                    Content = JsonContent.Create(new UpdateNotificationPreferencesRequest
                    {
                        NotifyInfoEmail = notifyInfoEmail,
                        NotifyInfoTelegram = notifyInfoTelegram,
                        NotifyAlertEmail = notifyAlertEmail,
                        NotifyAlertTelegram = notifyAlertTelegram,
                        NotifyCloseEmail = notifyCloseEmail,
                        NotifyCloseTelegram = notifyCloseTelegram
                    })
                };
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", authToken);

                var result = await _httpClient.SendAsync(request);
                if (!result.IsSuccessStatusCode)
                    return new ApiResult { Success = false, Errors = [new ApiError { Message = "Update failed" }] };

                var data = await result.Content.ReadFromJsonAsync<ApiResult>(_jsonOptions);
                return new ApiResult { Success = data!.Success, Errors = data.Errors };
            }
            catch (Exception ex)
            {
                return new ApiResult { Success = false, Errors = [new ApiError { Message = ex.Message }] };
            }
        }

        public async Task<ApiResult> RefreshUserAsync()
        {
            try
            {
                var userToken = await _authStateProvider.GetAccessTokenAsync();
                if (userToken == null)
                    return new ApiResult() { Success = true };

                var request = new HttpRequestMessage(HttpMethod.Get, "users");
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", userToken);

                var result = await _httpClient.SendAsync(request);

                ApiResult<ApiUser>? data = null;
                if (result.IsSuccessStatusCode)
                {
                    data = await result.Content.ReadFromJsonAsync<ApiResult<ApiUser>>(_jsonOptions);
                    if (data!.Success)
                        _authStateProvider.UpdateUser(data.Data!);
                }

                if (result.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    // Token might be expired
                    var user = await TryRefreshTokenAsync();
                    if (user != null)
                    {
                        request = new HttpRequestMessage(HttpMethod.Get, "users");
                        var authToken = await _authStateProvider.GetAccessTokenAsync();
                        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", authToken);

                        // Refreshed, try the request again
                        result = await _httpClient.SendAsync(request);
                        if (result.IsSuccessStatusCode)
                        {
                            data = await result.Content.ReadFromJsonAsync<ApiResult<ApiUser>>(_jsonOptions);
                            _authStateProvider.UpdateUser(data!.Data!);
                        }
                    }
                    else
                    {
                        await _authStateProvider.TokenInvalidAsync();
                    }
                }

                if (!result.IsSuccessStatusCode)
                    return new ApiResult { Success = false, Errors = [new ApiError { Message = "Unable to get user status" }] };

                if (!data!.Success)
                    return new ApiResult { Success = false, Errors = data.Errors };

                return new ApiResult { Success = true };
            }
            catch (Exception ex)
            {
                return new ApiResult { Success = false, Errors = [new ApiError { Message = ex.Message }] };
            }
        }

        public async Task LogoutAsync()
        {
            try
            {
                await _httpClient.PostAsync("users/logout", null);
            }
            catch (Exception)
            {
            }

            await _authStateProvider.LogoutAsync();
        }
    }
}
