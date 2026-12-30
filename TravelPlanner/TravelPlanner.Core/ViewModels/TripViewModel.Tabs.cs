using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace TravelPlanner.Core.ViewModels;

/// <summary>The trip page's tabs, one per job, the itinerary first.</summary>
public enum TripTab { Plan, Travel, Budget, Friends }

// The tab bar under the trip header: Plan (days, stops, map), Travel (flights and where you stay), Budget (budget and
// expenses) and Friends (members, invites and reminders). The tab is remembered on this device for each trip, so
// coming back to a trip opens the tab it was left on.
public partial class TripViewModel
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsPlanTab), nameof(IsTravelTab), nameof(IsBudgetTab), nameof(IsFriendsTab))]
    private TripTab selectedTab = TripTab.Plan;

    public bool IsPlanTab => SelectedTab == TripTab.Plan;
    public bool IsTravelTab => SelectedTab == TripTab.Travel;
    public bool IsBudgetTab => SelectedTab == TripTab.Budget;
    public bool IsFriendsTab => SelectedTab == TripTab.Friends;

    [RelayCommand]
    private void SelectTab(TripTab tab) => SelectedTab = tab;

    /// <summary>A day tapped outside the Plan tab (the budget card): opens that day's plan.</summary>
    [RelayCommand]
    private void OpenDay(TripDayViewModel? day)
    {
        if (day is null) return;
        SelectDay(day);
        SelectedTab = TripTab.Plan;
    }

    // Saved for this trip whenever it changes, once the page knows which trip it shows.
    partial void OnSelectedTabChanged(TripTab value)
    {
        if (TripId > 0) settings.Set(TabKey(TripId), value == TripTab.Plan ? null : value.ToString());
    }

    // Called as the trip loads: the tab it was left on, or Plan.
    private void RestoreTab()
    {
        if (TripId <= 0) return;
        var saved = settings.Get(TabKey(TripId));
        var tab = Enum.TryParse<TripTab>(saved, ignoreCase: false, out var parsed) && Enum.IsDefined(parsed) ? parsed : TripTab.Plan;
        if (tab != SelectedTab) SelectedTab = tab;
    }

    private static string TabKey(int tripId) => $"trip_{tripId}_tab";
}
