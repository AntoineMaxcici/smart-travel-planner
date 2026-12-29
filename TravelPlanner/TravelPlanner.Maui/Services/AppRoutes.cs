namespace TravelPlanner.Maui.Services;

/// <summary>Shell route names. My Trips is the root page after sign-in; New Trip and Trip are pushed on top of it.</summary>
public static class AppRoutes
{
    public const string MyTrips = "mytrips";
    public const string NewTrip = "newtrip";
    /// <summary>One trip's days and stops: "trip?id=5".</summary>
    public const string Trip = "trip";
    /// <summary>Edit one trip: "edittrip?id=5", pushed on top of its Trip page.</summary>
    public const string EditTrip = "edittrip";
    /// <summary>All stops of one trip on a map: "tripmap?id=5", pushed on top of its Trip page.</summary>
    public const string TripMap = "tripmap";
    /// <summary>The versions of one trip's plan: "tripversions?id=5", pushed on top of its Trip page.</summary>
    public const string TripVersions = "tripversions";
    /// <summary>Settings, pushed on top of My Trips.</summary>
    public const string Settings = "settings";
}
