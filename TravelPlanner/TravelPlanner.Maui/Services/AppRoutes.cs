namespace TravelPlanner.Maui.Services;

/// <summary>Shell route names. My Trips is the root page after sign-in; New Trip and Trip are pushed on top of it.</summary>
public static class AppRoutes
{
    public const string MyTrips = "mytrips";
    public const string NewTrip = "newtrip";
    /// <summary>One trip's days and stops: "trip?id=5".</summary>
    public const string Trip = "trip";
}
