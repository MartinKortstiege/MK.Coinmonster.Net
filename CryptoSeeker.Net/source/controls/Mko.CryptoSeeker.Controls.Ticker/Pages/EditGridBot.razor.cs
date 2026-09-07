using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Radzen;
using Radzen.Blazor;
using Microsoft.AspNetCore.Components;
using CryptoExchange.Net.CommonObjects;


namespace Mko.CryptoSeeker.Controls.Ticker.Pages
{
    /// <summary>
    /// Represents a Blazor component for editing or configuring a grid trading bot.
    /// This component allows users to manage grid bot settings, typically involving a trading symbol and a unique identifier.
    /// </summary>
    public partial class EditGridBotComponent
    {
        /// <summary>
        /// Gets or sets the trading symbol associated with the grid bot configuration.
        /// This parameter is typically passed from a parent component and is used to initialize the bot's settings.
        /// </summary>
        [Parameter]
        public string Symbol { get; set; }

        /// <summary>
        /// Gets or sets the unique identifier of the grid bot configuration to be edited.
        /// If this parameter is null, it might indicate that a new grid bot configuration is being created.
        /// This parameter is typically passed from a parent component.
        /// </summary>
        [Parameter]
        public int? Id { get; set; }

        protected DomainModel.GridBotConfig gridBotConfig;

        /// <summary>
        /// Lifecycle method that is invoked when the component is initialized.
        /// It performs asynchronous operations required for the component's initial state,
        /// such as loading data and triggering a UI reload.
        /// </summary>
        /// <returns>A <see cref="System.Threading.Tasks.Task"/> that represents the asynchronous operation.</returns>
        protected override async System.Threading.Tasks.Task OnInitializedAsync()
        {
            //    await Security.InitializeAsync(AuthenticationStateProvider);
            //    if (!Security.IsAuthenticated())
            //    {
            //        UriHelper.NavigateTo("Login", true);
            //    }
            //    else
            //    {
            await Load();
            Reload();
            //    }
        }

        /// <summary>
        /// Loads the initial data for the grid bot configuration.
        /// This method initializes the <see cref="gridBotConfig"/> with the provided <see cref="Symbol"/>.
        /// It is intended to fetch existing configuration data, though parts of this logic may be commented out.
        /// </summary>
        /// <returns>A <see cref="System.Threading.Tasks.Task"/> that represents the asynchronous operation.</returns>
        protected async System.Threading.Tasks.Task Load()
        {
            gridBotConfig = new DomainModel.GridBotConfig { Symbol = Symbol };
            //var asbestFreiDbGetCheckByCheckIdResult = await AsbestFreiDb.GetCheckByCheckId(CheckId);
            //check = asbestFreiDbGetCheckByCheckIdResult;

            //var asbestFreiDbGetCompaniesResult = await AsbestFreiDb.GetCompanies();
            //getCompaniesForCompanyIdResult = asbestFreiDbGetCompaniesResult;
        }

    }
}

