using TravelPlanner.Maui.Services;
using TravelPlanner.Maui.Views;

namespace TravelPlanner.Maui;

public partial class AppShell : Shell
{
    // Pages pushed on top of My Trips. Shell creates them through dependency injection (see MauiProgram).
    static AppShell()
    {
        Routing.RegisterRoute(AppRoutes.NewTrip, typeof(NewTripPage));
        Routing.RegisterRoute(AppRoutes.Trip, typeof(TripPage));
        Routing.RegisterRoute(AppRoutes.EditTrip, typeof(EditTripPage));
        Routing.RegisterRoute(AppRoutes.TripMap, typeof(TripMapPage));
        Routing.RegisterRoute(AppRoutes.TripVersions, typeof(TripVersionsPage));
        Routing.RegisterRoute(AppRoutes.Settings, typeof(SettingsPage));
    }

    public AppShell(MyTripsPage myTripsPage)
    {
        InitializeComponent();
        MyTripsContent.Content = myTripsPage;
    }
}
