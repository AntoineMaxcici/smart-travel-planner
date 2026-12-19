using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Maui.Views;

/// <summary>Edit Trip, opened from the Trip page with the route "edittrip?id=5" (see AppRoutes).</summary>
public partial class EditTripPage : ContentPage, IQueryAttributable
{
    private readonly EditTripViewModel viewModel;
    private bool started;

    public EditTripPage(EditTripViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = this.viewModel = viewModel;
    }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("id", out var value) && int.TryParse(Convert.ToString(value), out var id)) viewModel.TripId = id;
    }

    // While saving and planning, Back is held so the result can return to the Trip page.
    protected override bool OnBackButtonPressed() => viewModel.IsBusy || base.OnBackButtonPressed();

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (started || viewModel.TripId <= 0) return;
        started = true;
        viewModel.LoadCommand.Execute(null);
        Body.Opacity = 0;
        Body.TranslationY = 32;
        await Task.WhenAll(Body.FadeTo(1, 450, Easing.CubicOut), Body.TranslateTo(0, 0, 450, Easing.CubicOut));
    }
}
