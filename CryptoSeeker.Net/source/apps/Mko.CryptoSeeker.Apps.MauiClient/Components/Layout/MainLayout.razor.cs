//using System.Net.Http;
//using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
//using Microsoft.AspNetCore.Components.Authorization;
//using Microsoft.AspNetCore.Components.Forms;
//using Microsoft.AspNetCore.Components.Routing;
//using Microsoft.AspNetCore.Components.Web;
//using Microsoft.AspNetCore.Components.Web.Virtualization;
using Microsoft.JSInterop;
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

        private bool sidebarExpanded = true;

        void SidebarToggleClick()
        {
            sidebarExpanded = !sidebarExpanded;
        }
    }
}
