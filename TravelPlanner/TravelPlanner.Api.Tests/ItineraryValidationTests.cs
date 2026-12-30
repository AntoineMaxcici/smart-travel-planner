using TravelPlanner.Api.Itineraries;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Tests;

public sealed class ItineraryValidationTests
{
    public static IEnumerable<object[]> InvalidDrafts()
    {
        var trip = ItineraryTestData.Trip();
        var day = ItineraryTestData.Days(trip)[0];
        var stop = day.Stops[0];
        yield return [new ItineraryDraftDto { Days = [] }];
        yield return [new ItineraryDraftDto { Days = [day with { DayNumber = 2 }, ItineraryTestData.Days(trip)[1]] }];
        yield return [new ItineraryDraftDto { Days = [day with { ItineraryDate = trip.EndDate }, ItineraryTestData.Days(trip)[1]] }];
        foreach (var broken in new[]
        {
            stop with { DisplayName = " " }, stop with { SortOrder = 3 },
            stop with { DisplayLatitude = 91, DisplayLongitude = 0 }, stop with { DisplayLatitude = 10 },
            stop with { EstimatedCost = -1 }, stop with { EstimatedCost = 10, CurrencyCode = null },
            stop with { CurrencyCode = "EURO" }, stop with { EndTimeLocal = new TimeOnly(8, 0) },
            stop with { EndTimeLocal = null }, stop with { EstimatedVisitMinutes = 0 },
            stop with { TravelMinutesFromPrevious = -1 }, stop with { TravelMinutesFromPrevious = 10 },
            stop with { TimeSlot = (ItineraryTimeSlot)99 }, stop with { DisplayName = new string('x', 201) }
        }) yield return [new ItineraryDraftDto { Days = [day with { Stops = [broken, day.Stops[1], day.Stops[2]] }, ItineraryTestData.Days(trip)[1]] }];
        yield return [new ItineraryDraftDto { Days = [day with { Stops = [stop] }, ItineraryTestData.Days(trip)[1]] }];
        yield return [new ItineraryDraftDto { Days = [day with { Stops = [stop, day.Stops[1] with { StartTimeLocal = new TimeOnly(9, 30) }, day.Stops[2]] }, ItineraryTestData.Days(trip)[1]] }];
    }

    [Theory, MemberData(nameof(InvalidDrafts))]
    public void RejectsSemanticallyInvalidDaysAndStops(ItineraryDraftDto draft)
    {
        var error = Assert.Throws<ItineraryGenerationException>(() => ItineraryValidation.ValidateDays(ItineraryTestData.Trip(), draft.Days));
        Assert.Equal(GenerationFailure.InvalidResponse, error.Failure);
    }

    [Fact]
    public void ArrivalAndDepartureDaysMayHaveASingleStop()
    {
        var trip = ItineraryTestData.Trip();
        var days = ItineraryTestData.Days(trip);
        IReadOnlyList<ItineraryDayDto> shortDays = [days[0] with { Stops = [days[0].Stops[0]] }, days[1] with { Stops = [days[1].Stops[0]] }];

        // Without flight times, a one-stop day is still rejected.
        Assert.Throws<ItineraryGenerationException>(() => ItineraryValidation.ValidateDays(trip, shortDays));
        // Arriving on day 1 and leaving on the last day: both may be light.
        ItineraryValidation.ValidateDays(trip with { ArrivalTimeLocal = new TimeOnly(15, 0), DepartureTimeLocal = new TimeOnly(12, 0) }, shortDays);
        // Only the day that is actually shortened.
        Assert.Throws<ItineraryGenerationException>(() =>
            ItineraryValidation.ValidateDays(trip with { ArrivalTimeLocal = new TimeOnly(15, 0) }, shortDays));
    }
}

public sealed class ItineraryRepairTests
{
    [Fact]
    public void SmallSlipsAreFixedInsteadOfThrowingThePlanAway()
    {
        var trip = ItineraryTestData.Trip();
        var day = ItineraryTestData.Days(trip)[0];
        // Out of order and misnumbered, the second overlapping the first, a lone latitude and a cost without a currency.
        var stops = day.Stops.ToArray();
        var broken = day with
        {
            Stops =
            [
                stops[1] with { SortOrder = 5, StartTimeLocal = new TimeOnly(9, 30), EndTimeLocal = new TimeOnly(10, 30), DisplayLatitude = 48.8 },
                stops[0] with { SortOrder = 5, TravelMinutesFromPrevious = 15 },
                stops[2] with { EstimatedCost = 12, CurrencyCode = null }
            ]
        };
        var fixedDays = ItineraryValidation.NormalizeTimeSlots([broken, ItineraryTestData.Days(trip)[1]]);
        ItineraryValidation.ValidateDays(trip, fixedDays);
        var fixedStops = fixedDays[0].Stops;
        Assert.Equal([1, 2, 3], fixedStops.Select(s => s.SortOrder));
        Assert.Equal(stops[0].DisplayName, fixedStops[0].DisplayName);
        Assert.Equal(0, fixedStops[0].TravelMinutesFromPrevious);
        Assert.Equal(new TimeOnly(10, 20), fixedStops[1].StartTimeLocal);
        Assert.Null(fixedStops[1].DisplayLatitude);
        Assert.Null(fixedStops[2].EstimatedCost);
    }
}
