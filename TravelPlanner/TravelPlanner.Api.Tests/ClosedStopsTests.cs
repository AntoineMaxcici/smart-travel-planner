using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Api.Places;

namespace TravelPlanner.Api.Tests;

// Stops Google says are closed all day on their date are taken out of the plan (ClosedStops, run by PlacesEnricher).
public class ClosedStopsTests
{
    // 30 Dec 2026 is a Wednesday.
    private static readonly DateOnly Wednesday = new(2026, 12, 30);
    private static readonly string[] ClosedWednesdays =
        ["Monday: 10:00 AM – 5:00 PM", "Tuesday: 10:00 AM – 5:00 PM", "Wednesday: Closed", "Thursday: 10:00 AM – 5:00 PM"];
    private static readonly string[] OpenWednesdays = ["Wednesday: 9:00 AM – 6:00 PM"];

    private static ItineraryStop Stop(string name, int order) => new() { DisplayName = name, SortOrder = order };

    private static (Itinerary Plan, ItineraryDay Day) Plan(params ItineraryStop[] stops)
    {
        var day = new ItineraryDay { DayNumber = 1, ItineraryDate = Wednesday, Notes = "Check opening hours.", Stops = [.. stops] };
        return (new Itinerary { Days = [day] }, day);
    }

    [Fact]
    public void AStopClosedOnItsDayIsTakenOutWithANote()
    {
        var house = Stop("Old Stone House", 1);
        var (plan, day) = Plan(house, Stop("Georgetown Waterfront", 2));
        var hours = new Dictionary<string, string[]> { ["Old Stone House"] = ClosedWednesdays, ["Georgetown Waterfront"] = OpenWednesdays };

        var removed = ClosedStops.Remove(plan, s => hours[s.DisplayName]);

        Assert.Same(house, Assert.Single(removed));
        Assert.Equal("Georgetown Waterfront", Assert.Single(day.Stops).DisplayName);
        Assert.Equal("Check opening hours. Left out Old Stone House: closed on Wednesdays.", day.Notes);
    }

    [Fact]
    public void StopsOpenOrWithoutHoursStay()
    {
        var (plan, day) = Plan(Stop("Museum", 1), Stop("Park", 2), Stop("Café", 3));
        var hours = new Dictionary<string, IReadOnlyList<string>?>
        {
            ["Museum"] = OpenWednesdays, ["Park"] = null, ["Café"] = ["Wednesday: Open 24 hours"]
        };

        Assert.Empty(ClosedStops.Remove(plan, s => hours[s.DisplayName]));
        Assert.Equal(3, day.Stops.Count);
        Assert.Equal("Check opening hours.", day.Notes);
    }

    [Fact]
    public void ADayKeepsAtLeastOneStop()
    {
        var (plan, day) = Plan(Stop("A", 1), Stop("B", 2));
        var removed = ClosedStops.Remove(plan, _ => ClosedWednesdays);
        Assert.Equal("A", Assert.Single(removed).DisplayName);
        Assert.Equal("B", Assert.Single(day.Stops).DisplayName);
    }

    [Theory]
    [InlineData("Wednesday: Closed", true)]
    [InlineData("Wednesday: 9:00 AM – 1:00 PM", false)]
    [InlineData("Thursday: Closed", false)]
    [InlineData("Wednesday: something odd", false)]
    public void ReadsGooglesWeekdayLines(string line, bool closed) => Assert.Equal(closed, ClosedStops.IsClosedOn([line], Wednesday));
}
