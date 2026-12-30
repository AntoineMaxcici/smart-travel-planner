using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Trips;

// Converts between the database entities and the shared DTOs in TravelPlanner.Core.
// The enums have the same names on both sides, so the JSON text ("Low", "Ready", ...) matches the database.
public static class TripMapping
{
    public static BudgetLevel ToEntity(this TripBudgetLevel budget) => budget switch
    {
        TripBudgetLevel.Low => BudgetLevel.Low,
        TripBudgetLevel.Medium => BudgetLevel.Medium,
        TripBudgetLevel.High => BudgetLevel.High,
        _ => throw new ArgumentOutOfRangeException(nameof(budget), budget, null)
    };

    public static TripBudgetLevel ToDto(this BudgetLevel budget) => budget switch
    {
        BudgetLevel.Low => TripBudgetLevel.Low,
        BudgetLevel.Medium => TripBudgetLevel.Medium,
        BudgetLevel.High => TripBudgetLevel.High,
        _ => throw new ArgumentOutOfRangeException(nameof(budget), budget, null)
    };

    public static TripStatusDto ToDto(this TripStatus status) => status switch
    {
        TripStatus.Draft => TripStatusDto.Draft,
        TripStatus.Generating => TripStatusDto.Generating,
        TripStatus.Ready => TripStatusDto.Ready,
        TripStatus.Failed => TripStatusDto.Failed,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    };

    public static InterestDto ToDto(this Interest interest) => new(interest.Id, interest.Name, interest.Description);

    // Expects TripInterests and their Interest to be loaded.
    public static TripDetailDto ToDetailDto(this Trip trip) => new()
    {
        Id = trip.Id,
        DestinationName = trip.DestinationName,
        DestinationCountryCode = trip.DestinationCountryCode,
        StartDate = trip.StartDate,
        EndDate = trip.EndDate,
        BudgetLevel = trip.BudgetLevel.ToDto(),
        Status = trip.Status.ToDto(),
        Interests = trip.TripInterests.Select(ti => ti.Interest).OrderBy(i => i.Id).Select(ToDto).ToArray(),
        Notes = trip.Notes,
        StayAddress = trip.StayAddress,
        ArrivalTimeLocal = trip.ArrivalTimeLocal,
        DepartureTimeLocal = trip.DepartureTimeLocal,
        OutboundFlight = TripFlights.Outbound(trip),
        ReturnFlight = TripFlights.Return(trip),
        MustSeePlaces = trip.MustSeePlaces.ToArray(),
        CreatedAtUtc = trip.CreatedAtUtc,
        UpdatedAtUtc = trip.UpdatedAtUtc
    };

    // Expects Days and their Stops to be loaded. Days and stops come back in order.
    public static TripItineraryDto ToDto(this Itinerary itinerary) => new(
        itinerary.Id, itinerary.RevisionNumber, itinerary.Status == ItineraryStatus.Saved,
        itinerary.Days.OrderBy(d => d.DayNumber).Select(d => new ItineraryDayDto
        {
            DayNumber = d.DayNumber, ItineraryDate = d.ItineraryDate, Theme = d.Theme, Notes = d.Notes,
            Stops = d.Stops.OrderBy(s => s.SortOrder).Select(s => new ItineraryStopDto
            {
                SortOrder = s.SortOrder, TimeSlot = Enum.Parse<ItineraryTimeSlot>(s.TimeSlot.ToString()),
                StartTimeLocal = s.StartTimeLocal, EndTimeLocal = s.EndTimeLocal, DisplayName = s.DisplayName,
                Category = s.Category, ShortDescription = s.ShortDescription, DisplayAddress = s.DisplayAddress,
                DisplayLatitude = s.DisplayLatitude, DisplayLongitude = s.DisplayLongitude,
                EstimatedCost = s.EstimatedCost, CurrencyCode = s.CurrencyCode,
                EstimatedVisitMinutes = s.EstimatedVisitMinutes, TravelMinutesFromPrevious = s.TravelMinutesFromPrevious,
                GoogleMapsUri = SafeMapsLink(s.Place?.GoogleMapsUri),
                OpeningHours = ReadOpeningHours(s.Place?.OpeningHours),
                UserNote = s.UserNote,
                PhotoUrl = s.PhotoUrl, PhotoCredit = s.PhotoCredit, PhotoSourceUrl = s.PhotoSourceUrl
            }).ToArray()
        }).ToArray(), itinerary.PlannedDestination, itinerary.PlannedCountryCode);

    // Places stores the hours as a JSON array of lines (PlacesEnricher). Anything else is left out rather than failing the itinerary.
    private static IReadOnlyList<string>? ReadOpeningHours(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var lines = System.Text.Json.JsonSerializer.Deserialize<string[]>(json)?
                .Where(line => !string.IsNullOrWhiteSpace(line)).Select(line => line.Trim()).Take(7).ToArray();
            return lines is { Length: > 0 } ? lines : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    // Only an absolute HTTPS link is passed to the app, which opens it in the browser or Maps.
    private static string? SafeMapsLink(string? link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri.AbsoluteUri : null;

    public static void Apply(this Trip trip, TripRequest request)
    {
        trip.DestinationName = request.DestinationName.Trim();
        trip.DestinationCountryCode = request.DestinationCountryCode;
        trip.StartDate = request.StartDate;
        trip.EndDate = request.EndDate;
        trip.BudgetLevel = request.BudgetLevel.ToEntity();
        trip.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        trip.StayAddress = string.IsNullOrWhiteSpace(request.StayAddress)
            ? null : string.Join(' ', request.StayAddress.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        trip.ArrivalTimeLocal = request.ArrivalTimeLocal;
        trip.DepartureTimeLocal = request.DepartureTimeLocal;
        // New dates can leave a flight outside the trip; it belonged to the old dates, so it goes.
        TripFlights.DropFlightsOutsideDates(trip);
        trip.MustSeePlaces = StayRules.CleanPlaces(request.MustSeePlaces).ToList();
    }
}
