using System.ComponentModel;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Maui.Views;

/// <summary>All of a trip's stops on one map, opened with the route "tripmap?id=5" (see AppRoutes).</summary>
public partial class TripMapPage : ContentPage, IQueryAttributable
{
    private readonly TripMapViewModel viewModel;
    private bool loaded;

    public TripMapPage(TripMapViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = this.viewModel = viewModel;
        viewModel.PropertyChanged += OnViewModelChanged;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("id", out var value) && int.TryParse(Convert.ToString(value), out var id)) viewModel.TripId = id;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (loaded || viewModel.TripId <= 0) return;
        loaded = true;
        viewModel.LoadCommand.Execute(null);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TripMapViewModel.MapUrl) && viewModel.MapUrl is { } url)
            Map.Source = new UrlWebViewSource { Url = url };
    }

    // Links on the map (a stop's "Open in Google Maps", Google's terms) open outside the app.
    private async void OnMapNavigating(object? sender, WebNavigatingEventArgs e)
    {
        if (viewModel.IsMapPage(e.Url) || !e.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
        e.Cancel = true;
        await viewModel.OpenLinkAsync(e.Url);
    }

    private void OnMapNavigated(object? sender, WebNavigatedEventArgs e)
    {
        // A cancelled navigation is one of the links above, not a problem with the map.
        if (e.Result is WebNavigationResult.Failure or WebNavigationResult.Timeout && viewModel.IsMapPage(e.Url))
            viewModel.ReportMapFailed();
    }

    private void OnDayDotLoaded(object? sender, EventArgs e)
    {
        if (sender is Border { BindingContext: MapDayViewModel { HasColor: true } day } dot)
            dot.BackgroundColor = Color.FromArgb(day.Color);
    }
}
