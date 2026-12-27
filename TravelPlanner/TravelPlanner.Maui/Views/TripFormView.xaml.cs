using System.ComponentModel;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Maui.Views;

/// <summary>The trip form shared by New Trip and Edit Trip; see TripFormView.xaml.</summary>
public partial class TripFormView : ContentView
{
    private TripFormViewModel? form;

    public TripFormView() => InitializeComponent();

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
}