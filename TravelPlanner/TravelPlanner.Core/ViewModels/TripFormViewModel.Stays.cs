using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.ViewModels;

// "Where are you staying?" suggestions: hotels near the destination as the traveller types, from GET /api/places/stays.
// Typing pauses for a moment before asking, newer text replaces an older search, and with no connection the list just
// stays empty: any address typed by hand still works.
public abstract partial class TripFormViewModel
{
    public ObservableCollection<StaySuggestion> StaySuggestions { get; } = [];
    public bool HasStaySuggestions => StaySuggestions.Count > 0;
    /// <summary>The search running for the latest text, so tests can wait for it.</summary>
    public Task StaySuggestionsLoad { get; private set; } = Task.CompletedTask;
    /// <summary>How long typing has to pause before asking, so each key press doesn't send a request.</summary>
    public static readonly TimeSpan StaySuggestionDelay = TimeSpan.FromMilliseconds(300);
    private CancellationTokenSource? staySearchRun;
    private bool isSettingStay;

    partial void OnStayAddressChanged(string value)
    {
        if (isSettingStay) return;
        StaySuggestionsLoad = SuggestStaysAsync(value);
    }

    private async Task SuggestStaysAsync(string text)
    {
        staySearchRun?.Cancel();
        staySearchRun?.Dispose();
        staySearchRun = null;
        var query = string.Join(' ', (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (staySearch is null || query.Length < IStaySearch.MinimumLength || !CanEdit)
        {
            ClearStaySuggestions();
            return;
        }
        var run = staySearchRun = new CancellationTokenSource();
        try
        {
            await Task.Delay(StaySuggestionDelay, Clock, run.Token);
            var found = await staySearch.SuggestAsync(query, Destination.Trim(), run.Token);
            if (run.IsCancellationRequested || Clean(StayAddress) != query) return;
            StaySuggestions.Clear();
            // A hotel that is exactly what the field already says has nothing to add.
            foreach (var stay in found.Where(s => !s.StayText.Equals(query, StringComparison.OrdinalIgnoreCase)))
                StaySuggestions.Add(stay);
            OnPropertyChanged(nameof(HasStaySuggestions));
        }
        catch (OperationCanceledException) { /* Newer text replaced this search. */ }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException) { ClearStaySuggestions(); }
    }

    /// <summary>A tap on a suggestion: the hotel's name and address go in the field, and the list closes.</summary>
    [RelayCommand]
    private void PickStaySuggestion(StaySuggestion? stay)
    {
        if (stay is null || !CanEdit) return;
        ShowStay(stay.StayText);
        ClearStaySuggestions();
    }

    [RelayCommand]
    private void ClearStaySuggestions()
    {
        staySearchRun?.Cancel();
        if (StaySuggestions.Count == 0) return;
        StaySuggestions.Clear();
        OnPropertyChanged(nameof(HasStaySuggestions));
    }

    /// <summary>Sets the place to stay without asking for suggestions: a picked hotel, or the trip being edited.</summary>
    protected void ShowStay(string text)
    {
        isSettingStay = true;
        try { StayAddress = text; }
        finally { isSettingStay = false; }
    }

    private static string Clean(string? text) => string.Join(' ', (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
