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

/// <summary>
/// Represents a customizable sidebar control for navigation or additional content within an application.
/// This component inherits from <see cref="ComponentBase"/> and provides properties to manage its state and content.
/// </summary>
namespace Mko.CryptoSeeker.Controls.Ticker.Pages
{
    public partial class SideBarControl: ComponentBase
    {
        /// <summary>
        /// Gets or sets a value indicating whether the sidebar is currently expanded.
        /// </summary>
        /// <value>
        /// <c>true</c> if the sidebar should be expanded; otherwise, <c>false</c> if it should be collapsed.
        /// The default value is <c>true</c>.
        /// </value>
        [Parameter]
        public bool SidebarExpanded { get; set; } = true;

        /// <summary>
        /// Gets or sets a list of additional menu items to be displayed within the sidebar.
        /// </summary>
        /// <value>
        /// A <see cref="List{T}"/> of <see cref="RadzenMenuItem"/> objects that represent
        /// supplementary navigation or action items for the sidebar.
        /// </value>
        public List<RadzenMenuItem> AddtionalSidebarItems { get; set; } = new List<RadzenMenuItem>();

    }
}

