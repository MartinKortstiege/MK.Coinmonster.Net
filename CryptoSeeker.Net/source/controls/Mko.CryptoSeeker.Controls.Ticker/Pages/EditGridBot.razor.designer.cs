using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.JSInterop;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Radzen;
using Radzen.Blazor;
using System.ComponentModel;
using Mko.CryptoSeeker.DomainModel;

namespace Mko.CryptoSeeker.Controls.Ticker.Pages
{
    /// <summary>
    /// Represents a Blazor component for editing an existing Grid Bot configuration.
    /// This component provides a user interface to modify the parameters of a crypto trading grid bot
    /// and interacts with various Radzen services for UI feedback and dialog management.
    /// </summary>
    public partial class EditGridBotComponent : ComponentBase
    {
        /// <summary>
        /// Gets or sets a dictionary of unmatched HTML attributes passed to the component.
        /// These attributes are typically inherited from the parent component or defined directly on the component tag.
        /// </summary>
        /// <value>A read-only dictionary containing the unmatched HTML attributes.</value>
        [Parameter(CaptureUnmatchedValues = true)]
        public IReadOnlyDictionary<string, dynamic> Attributes { get; set; }

        /// <summary>
        /// Triggers a re-render of the component.
        /// This method asynchronously forces the UI to update based on the current state of the component.
        /// </summary>
        public void Reload()
        {
            InvokeAsync(StateHasChanged);
        }

        //public void OnPropertyChanged(PropertyChangedEventArgs args)
        //{
        //}

        /// <summary>
        /// Gets or sets the JavaScript runtime service.
        /// This service allows the component to invoke JavaScript functions from .NET code, enabling client-side interop.
        /// </summary>
        /// <value>An instance of <see cref="IJSRuntime"/> for JavaScript interoperation.</value>
        [Inject]
        protected IJSRuntime JSRuntime { get; set; }

        /// <summary>
        /// Gets or sets the navigation manager service.
        /// This service allows the component to programmatically navigate to different URLs within the application.
        /// </summary>
        /// <value>An instance of <see cref="NavigationManager"/> for managing application navigation.</value>
        [Inject]
        protected NavigationManager UriHelper { get; set; }

        /// <summary>
        /// Gets or sets the Radzen dialog service.
        /// This service provides methods for opening, closing, and managing UI dialogs within the application.
        /// </summary>
        /// <value>An instance of <see cref="DialogService"/> for UI dialog operations.</value>
        [Inject]
        protected DialogService DialogService { get; set; }

        /// <summary>
        /// Gets or sets the Radzen tooltip service.
        /// This service provides methods for showing and hiding tooltips for various UI elements.
        /// </summary>
        /// <value>An instance of <see cref="TooltipService"/> for managing UI tooltips.</value>
        [Inject]
        protected TooltipService TooltipService { get; set; }

        /// <summary>
        /// Gets or sets the Radzen context menu service.
        /// This service provides methods for opening and managing context menus for UI elements.
        /// </summary>
        /// <value>An instance of <see cref="ContextMenuService"/> for managing UI context menus.</value>
        [Inject]
        protected ContextMenuService ContextMenuService { get; set; }

        /// <summary>
        /// Gets or sets the Radzen notification service.
        /// This service provides methods for displaying various types of notifications (e.g., success, error, info) to the user.
        /// </summary>
        /// <value>An instance of <see cref="NotificationService"/> for displaying user notifications.</value>
        [Inject]
        protected NotificationService NotificationService { get; set; }





        //DomainModel.GridBotConfig _check;
        //protected DomainModel.GridBotConfig check
        //{
        //    get
        //    {
        //        return _check;
        //    }
        //    set
        //    {
        //        if (!object.Equals(_check, value))
        //        {
        //            var args = new PropertyChangedEventArgs() { Name = "check", NewValue = value, OldValue = _check };
        //            _check = value;
        //            OnPropertyChanged(args);
        //            Reload();
        //        }
        //    }
        //}






        /// <summary>
        /// Handles the submission of the Grid Bot configuration form.
        /// Attempts to close the dialog, passing the current Grid Bot configuration object (gridBotConfig).
        /// If an error occurs during the submission process, a notification is displayed to the user.
        /// </summary>
        /// <param name="args">The <see cref="GridBotConfig"/> object representing the updated configuration data from the form.</param>
        /// <returns>A <see cref="System.Threading.Tasks.Task"/> that represents the asynchronous operation.</returns>
        /// <exception cref="System.Exception">Catches and handles any exceptions that occur during the update or closing process, displaying an error notification.</exception>
        protected async System.Threading.Tasks.Task Form0Submit(GridBotConfig args)
        {
            try
            {
                //var asbestFreiDbUpdateCheckResult = await AsbestFreiDb.UpdateCheck(CheckId, check);
                DialogService.Close(gridBotConfig);
            }
            catch (System.Exception asbestFreiDbUpdateCheckException)
            {
                NotificationService.Notify(new NotificationMessage() { Severity = NotificationSeverity.Error, Summary = $"Error", Detail = $"Unable to update Check" });
            }
        }

        /// <summary>
        /// Handles the click event for a button, typically used as a "Cancel" action.
        /// Closes the current dialog without returning any data to the caller.
        /// </summary>
        /// <param name="args">The <see cref="MouseEventArgs"/> associated with the click event, providing details such as mouse position and button state.</param>
        /// <returns>A <see cref="System.Threading.Tasks.Task"/> that represents the asynchronous operation.</returns>
        protected async System.Threading.Tasks.Task Button2Click(MouseEventArgs args)
        {
            DialogService.Close(null);
        }
    }
}

