using ApexCharts;
using Microsoft.AspNetCore.Components;
using Mko.CryptoSeeker.DomainModel;
using Radzen;
using Radzen.Blazor;
using Mko.CryptoSeeker.Extensions;
using Microsoft.JSInterop;
using System;
using static Mko.CryptoSeeker.DomainModel.GridBotConfig;
using System.Text;
using System.Drawing;

namespace Mko.CryptoSeeker.Controls.Ticker.Pages
{
 /// <summary>
/// Represents the welcome control page for the CryptoSeeker application.
/// This component typically serves as an entry point or a dashboard, providing an overview
/// or navigation options to other parts of the application.
/// </summary>
/// <remarks>
/// This is a partial class, and its full implementation, including public members
/// and UI logic, may reside in other partial files or associated Razor components.
/// </remarks>
    public partial class WelcomeControl
    {
        private SideBarControl sideBar;
        private bool sidebarExpanded = true;

        //private void ToggleSidebar()
        //{
        //    if (sideBar != null) 
        //    {
        //        sideBar.SetParametersAsync(false);
        //        sideBar.ToggleSidebar();
        //        this.ShouldRender();
        //    }
        //}
    }
}


