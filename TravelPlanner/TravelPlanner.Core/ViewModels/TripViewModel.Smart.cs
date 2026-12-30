using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.ViewModels;

/// <summary>One person's wishes in the group panel.</summary>
public sealed class GroupPreferenceViewModel(GroupPreferenceDto preference)
{
    public GroupPreferenceDto Preference { get; } = preference;
    public string Name => Preference.IsYou ? $"{Preference.Name} (you)" : Preference.Name;
    public string WishesText => string.Join(" · ", new[]
    {
        string.IsNullOrWhiteSpace(Preference.Interests) ? null : Preference.Interests.Trim(),
        Preference.BudgetLevel is { } budget ? $"{budget} budget" : null
    }.Where(part => part is not null)) is { Length: > 0 } text ? text : "No wishes yet";
}

// The smarter planning features of the trip page:
// - Live replanning: "It's raining", "A place is full" and "Running late" plan the rest of today again from now.
// - Group preferences: everyone sets their interests and budget and votes on stops; planning reads them.
// - Practical travel help: visa, packing, customs, safety and accessibility advice for the trip.
// (Realistic travel times are on each stop card: StopCardViewModel.TravelText.)
public partial class TripViewModel
{
    // ---------- Live replanning ----------

    /// <summary>Why the rest of the day is planned again; null plans the whole day like before.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsLiveReplan), nameof(LiveReplanTitle), nameof(IsPlaceFullReason))]
    private ReplanReason? liveReason;

    /// <summary>The full or closed stop to replace, for "A place is full".</summary>
    [ObservableProperty]
    private StopCardViewModel? skipStop;

    public bool IsLiveReplan => LiveReason is not null;
    public bool IsPlaceFullReason => LiveReason == ReplanReason.PlaceFull;
    /// <summary>The live buttons only make sense on the day you are living: today.</summary>
    public bool IsSelectedDayToday => SelectedDay?.Day.ItineraryDate == Today;
    public bool CanLiveReplan => CanReplanSelectedDay && IsSelectedDayToday;
    /// <summary>The "It's raining", "A place is full" and "Running late" buttons, beside Replan this day.</summary>
    public bool ShowLiveReplanButtons => CanLiveReplan && ShowReplanButton;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(ShowReplanButton) or nameof(CanLiveReplan)) base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(ShowLiveReplanButtons)));
    }
    public string LiveReplanTitle => LiveReason switch
    {
        ReplanReason.Rain => "It's raining: plan the rest of today indoors",
        ReplanReason.PlaceFull => "A place is full or closed: find something similar nearby",
        ReplanReason.RunningLate => "Running late: fit the best of the rest of today",
        _ => "Plan the rest of today again"
    };

    /// <summary>"It's raining", "A place is full", "Running late": opens the replan box for the rest of today.</summary>
    [RelayCommand]
    private void StartLiveReplan(string? reason)
    {
        if (!CanLiveReplan || !Enum.TryParse<ReplanReason>(reason, out var parsed)) return;
        OpenReplan();
        LiveReason = parsed;
        // The next stop is the one most likely to be full.
        SkipStop = parsed == ReplanReason.PlaceFull ? NextStop() : null;
    }

    [RelayCommand]
    private void ClearLiveReplan() => ResetLiveReplan();

    private void ResetLiveReplan()
    {
        LiveReason = null;
        SkipStop = null;
    }

    // The first stop of today that hasn't ended yet.
    private StopCardViewModel? NextStop()
    {
        var now = Now();
        return SelectedDay?.Stops.FirstOrDefault(s => s.Stop.EndTimeLocal is not TimeOnly end || end > now) ?? SelectedDay?.Stops.LastOrDefault();
    }

    // The local time, rounded up to the next quarter hour so the new plan starts a little after "now".
    private TimeOnly Now()
    {
        var time = TimeOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var minutes = (int)Math.Ceiling(time.ToTimeSpan().TotalMinutes / 15) * 15;
        return minutes >= 24 * 60 ? new TimeOnly(23, 45) : TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(minutes));
    }

    private ReplanDayRequest LiveReplanRequest(TripDayViewModel day, string? note)
    {
        if (LiveReason is not { } reason || day.Day.ItineraryDate != Today) return new ReplanDayRequest { Note = note };
        // A full place that hasn't started yet is skipped; the stops before "now" stay as they are.
        var skip = reason == ReplanReason.PlaceFull ? SkipStop?.Order : null;
        var from = Now();
        if (skip is int order && day.Stops.FirstOrDefault(s => s.Order == order)?.Stop.StartTimeLocal is TimeOnly start && start < from)
            from = start;
        return new ReplanDayRequest { Note = note, Reason = reason, FromTimeLocal = from, SkipStopSortOrder = skip };
    }

    // ---------- Group preferences and votes ----------

    public ObservableCollection<GroupPreferenceViewModel> GroupPreferences { get; } = [];
    /// <summary>The group's votes by stop name.</summary>
    private Dictionary<string, StopVoteSummaryDto> votes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The server supports group planning (older servers answer without it).</summary>
    [ObservableProperty]
    private bool hasGroupPlanning;

    [ObservableProperty]
    private string myInterests = "";

    /// <summary>"Any", "Low", "Medium" or "High".</summary>
    [ObservableProperty]
    private string myBudgetChoice = "Any";
    public IReadOnlyList<string> BudgetChoices { get; } = ["Any", nameof(TripBudgetLevel.Low), nameof(TripBudgetLevel.Medium), nameof(TripBudgetLevel.High)];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasGroupMessage))]
    private string? groupMessage;
    public bool HasGroupMessage => !string.IsNullOrWhiteSpace(GroupMessage);

    [ObservableProperty]
    private bool isSavingGroup;

    /// <summary>Loading the group's wishes in the background (tests wait for it).</summary>
    public Task GroupLoad { get; private set; } = Task.CompletedTask;

    private async Task LoadGroupAsync(CancellationToken cancellationToken)
    {
        try
        {
            ShowGroup(await api.GetGroupAsync(TripId, cancellationToken));
        }
        catch (UnauthorizedSessionException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (IsExpected(ex)) { GroupMessage = Describe(ex, "Loading the group's wishes"); }
    }

    private void ShowGroup(TripGroupDto? group)
    {
        HasGroupPlanning = group is not null;
        GroupPreferences.Clear();
        if (group is null) return;
        foreach (var person in group.Preferences) GroupPreferences.Add(new GroupPreferenceViewModel(person));
        if (group.Preferences.FirstOrDefault(p => p.IsYou) is { } me)
        {
            MyInterests = me.Interests ?? "";
            MyBudgetChoice = me.BudgetLevel?.ToString() ?? "Any";
        }
        votes = group.Votes.ToDictionary(v => v.StopName, StringComparer.OrdinalIgnoreCase);
        ShowVotes();
    }

    private void ShowVotes()
    {
        foreach (var card in Days.SelectMany(d => d.Stops))
        {
            var vote = votes.GetValueOrDefault(card.Name.Trim());
            card.VotesUp = vote?.Up ?? 0;
            card.VotesDown = vote?.Down ?? 0;
            card.MyVote = vote?.MyVote ?? 0;
        }
    }

    [RelayCommand]
    private async Task SaveMyPreferencesAsync(CancellationToken cancellationToken)
    {
        if (IsSavingGroup) return;
        IsSavingGroup = true;
        GroupMessage = null;
        try
        {
            var interests = MyInterests.Trim();
            if (interests.Length > TripGroupRules.MaximumInterestsLength) interests = interests[..TripGroupRules.MaximumInterestsLength];
            var budget = Enum.TryParse<TripBudgetLevel>(MyBudgetChoice, out var level) ? level : (TripBudgetLevel?)null;
            ShowGroup(await api.SaveGroupPreferenceAsync(TripId,
                new SaveGroupPreferenceRequest { Interests = interests.Length > 0 ? interests : null, BudgetLevel = budget }, cancellationToken));
            GroupMessage = "Saved. The next plan or replan will take everyone's wishes into account.";
        }
        catch (UnauthorizedSessionException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (IsExpected(ex)) { GroupMessage = Describe(ex, "Saving your wishes"); }
        finally { IsSavingGroup = false; }
    }

    /// <summary>👍 on a stop; tapping it again takes the vote back.</summary>
    [RelayCommand]
    private Task VoteUpAsync(StopCardViewModel? card) => VoteAsync(card, 1);

    /// <summary>👎 on a stop; tapping it again takes the vote back.</summary>
    [RelayCommand]
    private Task VoteDownAsync(StopCardViewModel? card) => VoteAsync(card, -1);

    private async Task VoteAsync(StopCardViewModel? card, int vote)
    {
        if (card is null || !HasGroupPlanning) return;
        var wanted = card.MyVote == vote ? 0 : vote;
        try
        {
            ShowGroup(await api.VoteStopAsync(TripId, card.Name.Trim(), wanted));
        }
        catch (UnauthorizedSessionException) { }
        catch (Exception ex) when (IsExpected(ex)) { PlanChangeError = Describe(ex, "Voting"); }
    }

    // ---------- Practical travel help ----------

    /// <summary>The traveller's passport country, two letters ("LB"), for the visa section.</summary>
    [ObservableProperty]
    private string passportCountry = "";

    [ObservableProperty]
    private string accessibilityNeeds = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasTravelHelp), nameof(TravelHelpPacking), nameof(TravelHelpCustoms),
        nameof(TravelHelpSafety), nameof(TravelHelpAccessibility), nameof(TravelHelpVisa), nameof(TravelHelpEmergency),
        nameof(HasTravelHelpEmergency), nameof(TravelHelpDisclaimer))]
    private TravelHelpDto? travelHelp;
    public bool HasTravelHelp => TravelHelp is not null;
    public string TravelHelpVisa => TravelHelp?.VisaSummary ?? "";
    public IReadOnlyList<string> TravelHelpPacking => TravelHelp?.Packing ?? [];
    public IReadOnlyList<string> TravelHelpCustoms => TravelHelp?.Customs ?? [];
    public IReadOnlyList<string> TravelHelpSafety => TravelHelp?.Safety ?? [];
    public IReadOnlyList<string> TravelHelpAccessibility => TravelHelp?.Accessibility ?? [];
    public string TravelHelpEmergency => TravelHelp?.EmergencyNumber is { } number ? $"Emergency number: {number}" : "";
    public bool HasTravelHelpEmergency => TravelHelpEmergency.Length > 0;
    public string TravelHelpDisclaimer => TravelHelp?.Disclaimer ?? "";

    [ObservableProperty]
    private bool isLoadingTravelHelp;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasTravelHelpError))]
    private string? travelHelpError;
    public bool HasTravelHelpError => !string.IsNullOrWhiteSpace(TravelHelpError);

    [RelayCommand]
    private async Task LoadTravelHelpAsync(CancellationToken cancellationToken)
    {
        if (IsLoadingTravelHelp) return;
        TravelHelpError = null;
        var passport = PassportCountry.Trim().ToUpperInvariant();
        if (passport.Length > 0 && (passport.Length != 2 || !passport.All(char.IsAsciiLetterUpper)))
        {
            TravelHelpError = "Enter your passport country as two letters, such as LB or FR.";
            return;
        }
        IsLoadingTravelHelp = true;
        try
        {
            var needs = AccessibilityNeeds.Trim();
            TravelHelp = await api.GetTravelHelpAsync(TripId, new TravelHelpRequest
            {
                PassportCountryCode = passport.Length > 0 ? passport : null,
                AccessibilityNeeds = needs.Length > 0 ? needs[..Math.Min(needs.Length, 300)] : null
            }, cancellationToken);
        }
        catch (UnauthorizedSessionException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (IsExpected(ex)) { TravelHelpError = Describe(ex, "Loading travel help"); }
        finally { IsLoadingTravelHelp = false; }
    }
}
