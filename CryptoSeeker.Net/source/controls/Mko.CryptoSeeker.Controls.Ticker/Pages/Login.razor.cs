namespace Mko.CryptoSeeker.Controls.Ticker.Pages
{
    public partial class Login
    {
        private readonly LoginModel model = new();
        private string? errorMessage;
        private bool isBusy;

        protected override async Task OnInitializedAsync()
        {
            // Silent-login path: a stored token (survives an app restart via SecureStorage) is enough to
            // skip straight past the form - MainLayout's route guard already got us here only because no
            // token was present when navigation started, so re-check in case one was just set (e.g. a
            // background refresh completed while this page was loading).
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
