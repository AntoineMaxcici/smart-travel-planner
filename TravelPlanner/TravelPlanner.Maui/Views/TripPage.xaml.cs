using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Maui.Views;

/// <summary>The Trip page, opened with the route "trip?id=5" (see AppRoutes).</summary>
public partial class TripPage : ContentPage, IQueryAttributable
{
    private readonly TripViewModel viewModel;
    private bool loaded;

    public TripPage(TripViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = this.viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("id", out var value) && int.TryParse(Convert.ToString(value), out var id)) viewModel.TripId = id;
    }

    // Loads the first time, and reloads on the way back from Edit Trip so the edits and the new plan show.
    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (viewModel.TripId <= 0) return;
        if (loaded && viewModel.IsGenerating) return;
        loaded = true;
        viewModel.LoadCommand.Execute(null);
    }

    // Stop cards rise and fade in, like the trip cards on My Trips.
    private async void OnStopLoaded(object? sender, EventArgs e)
    {
        if (sender is not VisualElement card) return;
        card.Opacity = 0;
        card.TranslationY = 24;
        await Task.WhenAll(card.FadeTo(1, 380, Easing.CubicOut), card.TranslateTo(0, 0, 380, Easing.CubicOut));
    }
}
