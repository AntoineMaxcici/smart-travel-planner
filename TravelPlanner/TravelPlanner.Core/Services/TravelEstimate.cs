using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Core.Services;

/// <summary>How to get from one stop to the next.</summary>
public enum TravelMode { Walk, PublicTransport, Taxi }

/// <summary>A leg between two stops, estimated from their real coordinates.</summary>
public sealed record TravelLeg(TravelMode Mode, double Kilometres, int Minutes)
{
    public string Label => Mode switch
    {
        TravelMode.Walk => $"{Minutes} min walk · {Kilometres:0.0} km",
        TravelMode.PublicTransport => $"About {Minutes} min by public transport · {Kilometres:0.0} km",
        _ => $"About {Minutes} min by taxi · {Kilometres:0} km"
    };
}

/// <summary>
/// Realistic days: travel times between stops from their coordinates, without a paid routing API. Streets are not
/// straight lines, so the distance is stretched by a detour factor; short legs are walked, longer ones use public
/// transport (with time to walk to the station and wait), and very long ones a taxi.
/// </summary>
public static class TravelEstimate
{
    public const double DetourFactor = 1.3;
    public const double WalkingKmPerHour = 4.5;
    public const double TransitKmPerHour = 22;
    public const double TaxiKmPerHour = 30;
    /// <summary>Walking to the stop or station, and waiting.</summary>
    public const int TransitOverheadMinutes = 10;
    /// <summary>Legs up to this many minutes on foot are walked.</summary>
    public const int MaximumWalkMinutes = 20;
    /// <summary>Beyond this distance public transport stops making sense for one leg.</summary>
    public const double MaximumTransitKm = 40;

    /// <summary>After this much sightseeing in a row, the day gets a break.</summary>
    public static readonly TimeSpan RestAfter = TimeSpan.FromHours(3);
    public static readonly TimeSpan RestBreak = TimeSpan.FromMinutes(20);

    public static double DistanceKm(double latitude1, double longitude1, double latitude2, double longitude2)
    {
        const double earthRadiusKm = 6371;
        double Radians(double degrees) => degrees * Math.PI / 180;
        var dLat = Radians(latitude2 - latitude1);
        var dLon = Radians(longitude2 - longitude1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
            + Math.Cos(Radians(latitude1)) * Math.Cos(Radians(latitude2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return earthRadiusKm * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    public static TravelLeg Estimate(double latitude1, double longitude1, double latitude2, double longitude2)
    {
        var km = DistanceKm(latitude1, longitude1, latitude2, longitude2) * DetourFactor;
        var walk = (int)Math.Ceiling(km / WalkingKmPerHour * 60);
        if (walk <= MaximumWalkMinutes) return new(TravelMode.Walk, km, Math.Max(walk, 1));
        if (km <= MaximumTransitKm)
        {
            var transit = (int)Math.Ceiling(TransitOverheadMinutes + km / TransitKmPerHour * 60);
            return new(TravelMode.PublicTransport, km, Math.Min(transit, walk));
        }
        return new(TravelMode.Taxi, km, (int)Math.Ceiling(5 + km / TaxiKmPerHour * 60));
    }

    /// <summary>The leg from <paramref name="previous"/> to <paramref name="next"/>, or null when either has no position.</summary>
    public static TravelLeg? Between(ItineraryStopDto? previous, ItineraryStopDto next) =>
        previous?.DisplayLatitude is double lat1 && previous.DisplayLongitude is double lon1
        && next.DisplayLatitude is double lat2 && next.DisplayLongitude is double lon2
            ? Estimate(lat1, lon1, lat2, lon2) : null;
}
