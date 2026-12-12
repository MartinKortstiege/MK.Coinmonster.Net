using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using Mko.CryptoSeeker.Contracts;
using Radzen;


namespace Mko.CryptoSeeker.Controls.Ticker.Pages
{
    /// <summary>
    /// Represents a Blazor component that displays and manages a user's cryptocurrency watchlist in a grid format.
    /// This control provides functionality to view, edit, add, and interact with watchlist entries,
    /// including navigating to detailed chart views.
    /// </summary>
    public partial class WatchlistGridControl
    {
        /// <summary>
        /// Gets or sets the <see cref="IJSRuntime"/> instance for JavaScript interop calls.
        /// This service is used to invoke JavaScript functions from .NET code.
        /// </summary>
        [Inject]
        protected IJSRuntime JSRuntime { get; set; }

        /// <summary>
        /// Gets or sets the <see cref="NavigationManager"/> instance for managing navigation within the Blazor application.
        /// This service allows programmatic navigation to different URLs.
        /// </summary>
        [Inject]
        protected NavigationManager NavigationManager { get; set; }

        /// <summary>
        /// Gets or sets the <see cref="DialogService"/> instance for opening and managing dialog windows.
        /// This service is used to display modal dialogs for user interaction.
        /// </summary>
        [Inject]
        protected DialogService DialogService { get; set; }

        /// <summary>
        /// Gets or sets the <see cref="TooltipService"/> instance for displaying tooltips.
        /// This service provides functionality to show contextual information on UI elements.
        /// </summary>
        [Inject]
        protected TooltipService TooltipService { get; set; }

        /// <summary>
        /// Gets or sets the <see cref="ContextMenuService"/> instance for displaying context menus.
        /// This service allows showing contextual menus on right-click or other triggers.
        /// </summary>
        [Inject]
        protected ContextMenuService ContextMenuService { get; set; }

        /// <summary>
        /// Gets or sets the <see cref="NotificationService"/> instance for displaying notifications to the user.
        /// This service is used to show transient messages like success, error, or info alerts.
        /// </summary>
        [Inject]
        protected NotificationService NotificationService { get; set; }

        /// <summary>
        /// Gets or sets the <see cref="ISpotDataService"/> instance for retrieving cryptocurrency spot data.
        /// This service provides access to real-time or near real-time market data.
        /// </summary>
        [Inject]
        protected ISpotDataService SpotData { get; set; }
        /// <summary>
        /// Gets or sets the <see cref="IWatchListService"/> instance for managing user watchlist entries.
        /// This service handles loading, saving, and manipulating the user's personalized watchlist.
        /// </summary>
        [Inject]
        protected IWatchListService WatchListService { get; set; }


        private SideBarControl sideBar;
        protected IEnumerable<DomainModel.WatchListEntry> watchList= null;


        /// <summary>
        /// Initializes the component asynchronously.
        /// This method is part of the Blazor lifecycle and is invoked when the component is initialized.
        /// It loads the user's watchlist from the <see cref="IWatchListService"/>.
        /// </summary>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation of initializing the component and loading the watchlist.</returns>
        protected override async Task OnInitializedAsync()
        {
            watchList = await WatchListService.LoadWatchlistAsync();
        }

        /// <summary>
        /// Opens a dialog to edit the configuration of an existing watchlist entry.
        /// Upon successful completion of the dialog, it updates the entry's grid bot configuration
        /// and triggers a save of the entire watchlist.
        /// </summary>
        /// <param name="entry">The <see cref="DomainModel.WatchListEntry"/> instance to be edited.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation of opening the dialog and saving changes.</returns>
        protected async Task EditEntry(DomainModel.WatchListEntry entry)
        {
            var dialogResult = await DialogService.OpenAsync<EditGridBot>("Edit Grid Bot", new Dictionary<string, object> { { "Symbol", entry.Symbol } });
            entry.GridBotConfig = dialogResult;
            WatchListService.SaveWatchlistAsync(watchList);
            // Logic to open the edit form/modal for the selected entry
            // This could involve setting a property to the selected entry and toggling a dialog's visibility
        }

        /// <summary>
        /// Handles the click event for the "Add Watchlist" button.
        /// Opens a dialog to create a new grid bot configuration, which can then be used to add a new entry to the watchlist.
        /// </summary>
        /// <param name="args">The <see cref="MouseEventArgs"/> associated with the click event, providing event-specific data.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous operation of opening the dialog.</returns>
        protected async Task btnAddWatchListClick(MouseEventArgs args)
        {
            var dialogResult = await DialogService.OpenAsync<EditGridBot>("Edit Grid Bot", null );
            //await grid0.Reload();

            //await InvokeAsync(() => { StateHasChanged(); });
        }

        /// <summary>
        /// Navigates the user to the detailed chart page for a specified cryptocurrency symbol associated with a watchlist entry.
        /// </summary>
        /// <param name="entry">The <see cref="DomainModel.WatchListEntry"/> for which to open the chart.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous navigation operation.</returns>
        protected async Task OpenChart(DomainModel.WatchListEntry entry)
        {
            NavigationManager.NavigateTo($"/chart/{entry.Symbol}");
        }
        /// <summary>
        /// Navigates the user to the detailed chart page based on data extracted from a mouse event,
        /// typically when a row in a data grid is clicked.
        /// </summary>
        /// <param name="args">The <see cref="MouseEventArgs"/> containing data about the selected watchlist entry,
        /// cast as <see cref="DataGridRowMouseEventArgs{TItem}"/>.</param>
        /// <returns>A <see cref="Task"/> that represents the asynchronous navigation operation.</returns>
        protected async Task OpenChart(MouseEventArgs args)
        {
            var argsentry = args as DataGridRowMouseEventArgs<DomainModel.WatchListEntry>;
            NavigationManager.NavigateTo($"/chart/{argsentry.Data.Symbol}");
        }
    }
}

