using CommunityToolkit.Mvvm.Input;

namespace TravelPlanner.Core.ViewModels;

// Shared trips change while the page is open: a friend joins, leaves or adds a flight. The trip page asks again for
// the people and the flights every few seconds while it's open and the window is active (and the Friends card has a
// Refresh button). Only those two lists: the plan is never reloaded, so nothing being edited is interrupted.
public partial class TripViewModel
{
    /// <summary>How often the open trip page checks the people and the flights again.</summary>
    public static readonly TimeSpan PeopleRefreshInterval = TimeSpan.FromSeconds(20);

    private bool refreshingPeople;

    /// <summary>Quietly loads the people on the trip and everyone's flights again. Failures keep what is shown.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task RefreshPeopleAsync(CancellationToken cancellationToken)
    {
        if (refreshingPeople || TripId <= 0 || Header is null || IsLoading) return;
        refreshingPeople = true;
        try
        {
            var flights = IsEditingFlights || IsSavingFlights ? Task.CompletedTask : LoadFlightsAsync(cancellationToken);
            await Task.WhenAll(Friends.RefreshAsync(cancellationToken), flights);
        }
        finally { refreshingPeople = false; }
    }
}
