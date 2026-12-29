using TravelPlanner.Core.Services;

namespace TravelPlanner.Maui.Services;

public sealed class ShellNavigationService : INavigationService
{
    public Task GoToNewTripAsync() => Shell.Current.GoToAsync(AppRoutes.NewTrip);
    public Task GoBackAsync() => Shell.Current.GoToAsync("..");

    // "../trip?id=5" pops the current page and pushes Trip in one step, so Back from Trip returns to My Trips.
    public Task GoToTripAsync(int tripId, bool replaceCurrent = false) =>
        Shell.Current.GoToAsync($"{(replaceCurrent ? "../" : "")}{AppRoutes.Trip}?id={tripId}");

    public Task GoToEditTripAsync(int tripId) => Shell.Current.GoToAsync($"{AppRoutes.EditTrip}?id={tripId}");
    public Task GoToTripMapAsync(int tripId) => Shell.Current.GoToAsync($"{AppRoutes.TripMap}?id={tripId}");
    public Task GoToTripVersionsAsync(int tripId) => Shell.Current.GoToAsync($"{AppRoutes.TripVersions}?id={tripId}");
    public Task GoToSettingsAsync() => Shell.Current.GoToAsync(AppRoutes.Settings);
}
