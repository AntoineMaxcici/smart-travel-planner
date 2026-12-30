using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Maui.Views;

/// <summary>The Trip page, opened with the route "trip?id=5" (see AppRoutes).</summary>
public partial class TripPage : ContentPage, IQueryAttributable
{
    private readonly TripViewModel viewModel;
    private bool loaded;
    // Checks the people and the flights again while the page is open (TripViewModel.LiveRefresh.cs).
    private IDispatcherTimer? peopleTimer;
    private Window? watchedWindow;
    private bool windowActive = true;

    public TripPage(TripViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = this.viewModel = viewModel;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TripViewModel.SelectedDay)) Dispatcher.Dispatch(CenterSelectedDay);
        };
        // After a reload the buttons are laid out later than the selection is restored, so centre again then.
        DayScroller.SizeChanged += (_, _) => CenterSelectedDay(animate: false);
        DayButtons.SizeChanged += (_, _) => CenterSelectedDay(animate: false);
    }

    private void CenterSelectedDay() => CenterSelectedDay(animate: true);

    // Scrolls the day buttons so the chosen day sits in the middle, with its neighbours visible on both sides.
    // Works for taps on a day, for the Budget card's day lines, and when the trip first loads.
    private async void CenterSelectedDay(bool animate)
    {
        if (viewModel.SelectedDay is not { } day) return;
        var button = DayButtons.Children.OfType<VisualElement>().FirstOrDefault(b => b.BindingContext == day);
        if (button is null || button.Width <= 0 || DayScroller.Width <= 0) return;
        var maximum = Math.Max(0, DayButtons.Width - DayScroller.Width);
        var target = Math.Clamp(button.X + button.Width / 2 - DayScroller.Width / 2, 0, maximum);
        if (Math.Abs(target - DayScroller.ScrollX) < 1) return;
        await DayScroller.ScrollToAsync(target, 0, animate);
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
        StartPeopleRefresh();
    }

    protected override void OnDisappearing()
    {
        StopPeopleRefresh();
        base.OnDisappearing();
    }

    private void StartPeopleRefresh()
    {
        if (peopleTimer is null)
        {
            peopleTimer = Dispatcher.CreateTimer();
            peopleTimer.Interval = TripViewModel.PeopleRefreshInterval;
            peopleTimer.Tick += (_, _) => { if (windowActive) viewModel.RefreshPeopleCommand.Execute(null); };
        }
        peopleTimer.Start();
        if (Window is { } window && window != watchedWindow)
        {
            StopWatchingWindow();
            watchedWindow = window;
            window.Activated += OnWindowActivated;
            window.Deactivated += OnWindowDeactivated;
        }
    }

    private void StopPeopleRefresh()
    {
        peopleTimer?.Stop();
        StopWatchingWindow();
    }

    private void StopWatchingWindow()
    {
        if (watchedWindow is null) return;
        watchedWindow.Activated -= OnWindowActivated;
        watchedWindow.Deactivated -= OnWindowDeactivated;
        watchedWindow = null;
    }

    // Coming back to the app checks at once; while another window is in front, nothing is asked.
    private void OnWindowActivated(object? sender, EventArgs e)
    {
        windowActive = true;
        viewModel.RefreshPeopleCommand.Execute(null);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) => windowActive = false;

    // Stop cards rise and fade in, like the trip cards on My Trips.
    private async void OnStopLoaded(object? sender, EventArgs e)
    {
        if (sender is not VisualElement card) return;
        card.Opacity = 0;
        card.TranslationY = 24;
        await Task.WhenAll(card.FadeTo(1, 380, Easing.CubicOut), card.TranslateTo(0, 0, 380, Easing.CubicOut));
    }
}
