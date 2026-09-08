//using System.Net.Http;
//using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
//using Microsoft.AspNetCore.Components.Authorization;
//using Microsoft.AspNetCore.Components.Forms;
//using Microsoft.AspNetCore.Components.Routing;
//using Microsoft.AspNetCore.Components.Web;
//using Microsoft.AspNetCore.Components.Web.Virtualization;
using Microsoft.JSInterop;
using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.Services.CryptoManagerClient.Auth;
using Radzen;
using Radzen.Blazor;

namespace Mko.CryptoSeeker.Apps.MauiClient.Components.Layout
{
    public partial class MainLayout
    {
        [Inject]
        protected IJSRuntime JSRuntime { get; set; } = null!;

        [Inject]
        protected NavigationManager NavigationManager { get; set; } = null!;

        [Inject]
        protected DialogService DialogService { get; set; } = null!;

        [Inject]
        protected TooltipService TooltipService { get; set; } = null!;

        [Inject]
        protected ContextMenuService ContextMenuService { get; set; } = null!;

        [Inject]
        protected NotificationService NotificationService { get; set; } = null!;

        [Inject]
        protected AppConfiguration AppConfig { get; set; } = null!;

        [Inject]
        protected ICryptoManagerAuthStore AuthStore { get; set; } = null!;

        private bool sidebarExpanded = true;

        void SidebarToggleClick()
        {
            sidebarExpanded = !sidebarExpanded;
        }

        // Simple route guard (SI-4): offline mode never needs a server login at all; otherwise every page
        // requires a stored JWT, since every server endpoint but Klines/Symbols is [Authorize]-protected.
        // Deliberately not a full Blazor CascadingAuthenticationState setup - this app has exactly one
        // "logged in or not" state, not roles/claims-based authorization, so that would be pure overhead.
        protected override async Task OnInitializedAsync()
        {
            if (AppConfig.IsOfflineMode)
                return;

            var relativePath = NavigationManager.ToBaseRelativePath(NavigationManager.Uri);
            if (relativePath.StartsWith("login", StringComparison.OrdinalIgnoreCase))
                return;

            var jwt = await AuthStore.GetJwtAsync();
            if (string.IsNullOrEmpty(jwt))
                NavigationManager.NavigateTo("/login", replace: true);
        }
    }
}
