using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Maui.Views;

/// <summary>Settings (route "settings"), opened from the gear on My Trips.</summary>
public partial class SettingsPage : ContentPage
{
    private readonly SettingsViewModel viewModel;
    private bool started;

    public SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = this.viewModel = viewModel;
    }

    // Saving, changing the password or deleting holds Back until it finishes.
    protected override bool OnBackButtonPressed() =>
        viewModel.IsSavingProfile || viewModel.IsChangingPassword || viewModel.IsDeleting || base.OnBackButtonPressed();

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (started) return;
        started = true;
        viewModel.LoadCommand.Execute(null);
        Body.Opacity = 0;
        Body.TranslationY = 32;
        await Task.WhenAll(Body.FadeTo(1, 450, Easing.CubicOut), Body.TranslateTo(0, 0, 450, Easing.CubicOut));
    }
}
