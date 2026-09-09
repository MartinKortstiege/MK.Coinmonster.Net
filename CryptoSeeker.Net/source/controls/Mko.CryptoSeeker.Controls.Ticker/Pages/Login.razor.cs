namespace Mko.CryptoSeeker.Controls.Ticker.Pages
{
    public partial class Login
    {
        private readonly LoginModel model = new();
        private string? errorMessage;
        private bool isBusy;

        protected override async Task OnInitializedAsync()
        {
            var jwt = await AuthStore.GetJwtAsync();
            if (!string.IsNullOrEmpty(jwt))
            {
                NavigationManager.NavigateTo("/", replace: true);
            }
        }

        private async Task OnSubmitAsync()
        {
            isBusy = true;
            errorMessage = null;
            try
            {
                var result = await ApiClient.LoginAsync(model.Email, model.Password);
                if (!result.Success)
                {
                    errorMessage = result.Errors.FirstOrDefault()?.Message ?? "Login failed.";
                    return;
                }

                NavigationManager.NavigateTo("/", replace: true);
            }
            catch (HttpRequestException ex)
            {
                errorMessage = $"Server not reachable: {ex.Message}";
            }
            catch (TaskCanceledException)
            {
                errorMessage = "Login timeout. Please try again.";
            }
            catch (Exception ex)
            {
                errorMessage = $"Login failed: {ex.Message}";
            }
            finally
            {
                isBusy = false;
            }
        }

        private class LoginModel
        {
            public string Email { get; set; } = string.Empty;
            public string Password { get; set; } = string.Empty;
        }
    }
}
