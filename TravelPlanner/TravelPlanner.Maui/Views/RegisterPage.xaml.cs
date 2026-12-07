using TravelPlanner.Core.ViewModels;
using TravelPlanner.Maui.Behaviors;

namespace TravelPlanner.Maui.Views;

public partial class RegisterPage : ContentPage
{
    public RegisterPage(RegisterViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }

    private void OnPasswordEntryToggleClicked(object? sender, EventArgs e) =>
        PasswordReveal.Toggle(PasswordEntry, PasswordEntryToggle);

    private void OnConfirmPasswordEntryToggleClicked(object? sender, EventArgs e) =>
        PasswordReveal.Toggle(ConfirmPasswordEntry, ConfirmPasswordEntryToggle);
}
