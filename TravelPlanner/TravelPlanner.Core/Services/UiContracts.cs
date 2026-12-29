namespace TravelPlanner.Core.Services;

/// <summary>Page navigation inside the signed-in app. The MAUI project implements it with Shell routes.</summary>
public interface INavigationService
{
    Task GoToNewTripAsync();
    /// <summary>Opens the Trip page. <paramref name="replaceCurrent"/> removes the current page first (New Trip → Trip).</summary>
    Task GoToTripAsync(int tripId, bool replaceCurrent = false);
    Task GoToEditTripAsync(int tripId);
    /// <summary>Opens the map with all of the trip's stops.</summary>
    Task GoToTripMapAsync(int tripId);
    /// <summary>Opens the Plan history page: the versions of the trip's plan.</summary>
    Task GoToTripVersionsAsync(int tripId);
    Task GoBackAsync();
    /// <summary>Opens Settings (name, currency, password, delete account).</summary>
    Task GoToSettingsAsync() => Task.CompletedTask;
}

/// <summary>Opens links outside the app (Google Maps). The MAUI project implements it with Launcher.OpenAsync.</summary>
public interface IUrlLauncher
{
    /// <returns>False when the device has nothing that can open the link.</returns>
    Task<bool> OpenAsync(Uri uri);
}

/// <summary>The device's share sheet (email, messages, notes...). The MAUI project implements it with Share.</summary>
public interface IShareService
{
    /// <returns>False when sharing isn't available on this device.</returns>
    Task<bool> ShareTextAsync(string title, string text);

    /// <summary>
    /// Saves <paramref name="content"/> as a file and opens it with the app that handles its type (a .ics opens the
    /// calendar), or the share sheet where no app opens it.
    /// </summary>
    /// <returns>False when neither is available on this device.</returns>
    Task<bool> OpenFileAsync(string title, string fileName, string contentType, string content);
}

/// <summary>Native dialogs. The MAUI project implements it with Shell's alerts.</summary>
public interface IDialogService
{
    /// <returns>True when the user chose <paramref name="accept"/>.</returns>
    Task<bool> ConfirmAsync(string title, string message, string accept, string cancel);
}
