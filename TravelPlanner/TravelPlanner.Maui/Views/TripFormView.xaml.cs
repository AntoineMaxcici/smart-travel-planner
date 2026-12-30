using System.ComponentModel;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Maui.Views;

/// <summary>The trip form shared by New Trip and Edit Trip; see TripFormView.xaml.</summary>
public partial class TripFormView : ContentView
{
    private TripFormViewModel? form;

    public TripFormView()
    {
        InitializeComponent();
        DestinationEntry.HandlerChanged += OnDestinationHandlerChanged;
    }

    // The + chip opens a box: put the cursor in it so the user can type straight away.
    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (form is not null) form.PropertyChanged -= OnFormChanged;
        form = BindingContext as TripFormViewModel;
        if (form is not null) form.PropertyChanged += OnFormChanged;
    }

    private void OnFormChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TripFormViewModel.IsAddingInterest) && form?.IsAddingInterest == true)
            Dispatcher.Dispatch(() => NewInterestEntry.Focus());
    }

    // Enter in "Where to?" takes the first suggestion.
    private void OnDestinationCompleted(object? sender, EventArgs e) => form?.AcceptFirstSuggestion();

    // Leaving the box closes the list, a moment later so a tap on a suggestion still lands.
    private async void OnDestinationUnfocused(object? sender, FocusEventArgs e)
    {
        await Task.Delay(250);
        if (!DestinationEntry.IsFocused) form?.ClearSuggestionsCommand.Execute(null);
    }

    // The same for "Where are you staying?".
    private async void OnStayUnfocused(object? sender, FocusEventArgs e)
    {
        await Task.Delay(250);
        if (!StayEntry.IsFocused) form?.ClearStaySuggestionsCommand.Execute(null);
    }

    // Tab in "Where to?" takes the first suggestion instead of moving on (Windows; phones have no Tab key).
    private void OnDestinationHandlerChanged(object? sender, EventArgs e)
    {
#if WINDOWS
        if (DestinationEntry.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.TextBox box)
        {
            box.PreviewKeyDown -= OnDestinationKeyDown;
            box.PreviewKeyDown += OnDestinationKeyDown;
        }
#endif
    }

#if WINDOWS
    private void OnDestinationKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Tab && form?.AcceptFirstSuggestion() == true) e.Handled = true;
        else if (e.Key == Windows.System.VirtualKey.Escape) form?.ClearSuggestionsCommand.Execute(null);
    }
#endif
}