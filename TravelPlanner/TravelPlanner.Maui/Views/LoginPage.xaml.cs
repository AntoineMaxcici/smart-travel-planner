using TravelPlanner.Core.ViewModels;
using TravelPlanner.Maui.Behaviors;

namespace TravelPlanner.Maui.Views;

public partial class LoginPage : ContentPage
{
    public LoginPage(LoginViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }

    private void OnPasswordEntryToggleClicked(object? sender, EventArgs e) =>
        PasswordReveal.Toggle(PasswordEntry, PasswordEntryToggle);
}
