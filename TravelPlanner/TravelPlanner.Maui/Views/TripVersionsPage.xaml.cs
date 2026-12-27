using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Maui.Views;

/// <summary>The versions of a trip's plan, opened with the route "tripversions?id=5" (see AppRoutes).</summary>
public partial class TripVersionsPage : ContentPage, IQueryAttributable
{
    private readonly TripVersionsViewModel viewModel;
    private bool loaded;

    public TripVersionsPage(TripVersionsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = this.viewModel = viewModel;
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
}
