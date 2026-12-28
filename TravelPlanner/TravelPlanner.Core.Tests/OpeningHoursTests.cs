using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

public class OpeningHoursTests
{
    private static TimeOnly T(int hour, int minute = 0) => new(hour, minute);

    [Theory]
    // Google's own spaces and dash: narrow no-break space before AM/PM, en dash between.
    [InlineData("9:00\u202FAM\u2009–\u20096:00\u202FPM", "09:00-18:00")]
    [InlineData("9:00 AM – 6:00 PM", "09:00-18:00")]
    [InlineData("9:00 – 11:30 AM", "09:00-11:30")]
    [InlineData("11:00 – 2:00 PM", "11:00-14:00")]
    [InlineData("11:00 AM – 3:00 PM, 6:00 – 11:00 PM", "11:00-15:00 18:00-23:00")]
    [InlineData("6:00 PM – 2:00 AM", "18:00-")]
    [InlineData("Open 24 hours", "00:00-")]
    [InlineData("Closed", "")]
    public void GooglesHoursAreRead(string hours, string expected)
    {
        var periods = OpeningHours.Parse(hours)!;
        Assert.Equal(expected, string.Join(' ', periods.Select(p => $"{p.Open:HH\\:mm}-{p.Close:HH\\:mm}")));
    }

    [Theory]
    [InlineData("Hours vary")]
    [InlineData("")]
    public void TextThatIsNotHoursGivesNoPeriods(string hours) => Assert.Null(OpeningHours.Parse(hours));

    [Fact]
    public void AVisitBeforeOpeningIsMovedToTheOpening()
    {
        var check = OpeningHours.Check(OpeningHours.Parse("11:00 AM – 6:00 PM"), T(9), T(10, 30), null);
        Assert.Equal("Opens at 11:00, planned at 09:00", check.Warning);
        Assert.Equal(T(11), check.SuggestedStart);
    }

    [Fact]
    public void AVisitRunningPastClosingStartsEarlierWhenItCan()
    {
        var check = OpeningHours.Check(OpeningHours.Parse("9:00 AM – 6:00 PM"), T(17), T(19), null);
        Assert.Equal("Closes at 18:00, planned until 19:00", check.Warning);
        Assert.Equal(T(16), check.SuggestedStart);
    }

    [Fact]
    public void ALunchBreakIsRespected()
    {
        // Planned at 15:30 in a restaurant open 11-15 and 18-23: the evening opening is suggested.
        var check = OpeningHours.Check(OpeningHours.Parse("11:00 AM – 3:00 PM, 6:00 – 11:00 PM"), T(15, 30), null, 90);
        Assert.Equal("Opens at 18:00, planned at 15:30", check.Warning);
        Assert.Equal(T(18), check.SuggestedStart);
    }

    [Fact]
    public void AVisitAfterClosingIsMovedToTheLastSlotThatFits()
    {
        var check = OpeningHours.Check(OpeningHours.Parse("9:00 AM – 6:00 PM"), T(19), T(20), null);
        Assert.Equal("Closes at 18:00, planned at 19:00", check.Warning);
        Assert.Equal(T(17), check.SuggestedStart);
    }

    [Theory]
    [InlineData("9:00 AM – 6:00 PM", 10, 12)]
    [InlineData("Open 24 hours", 3, 4)]
    [InlineData("6:00 PM – 2:00 AM", 22, 23)]
    public void VisitsThatFitHaveNoWarning(string hours, int start, int end) =>
        Assert.Null(OpeningHours.Check(OpeningHours.Parse(hours), T(start), T(end), null).Warning);

    [Fact]
    public void WithoutTimesOrHoursThereIsNothingToCheck()
    {
        Assert.Null(OpeningHours.Check(OpeningHours.Parse("9:00 AM – 6:00 PM"), null, null, 60).Warning);
        Assert.Null(OpeningHours.Check(null, T(9), T(10), null).Warning);
    }

    [Fact]
    public void TheStopCardShowsTheWarningAndTheFix()
    {
        var tuesday = new DateOnly(2026, 12, 22);
        string[] hours = ["Monday: Closed", "Tuesday: 11:00 AM – 6:00 PM"];
        var card = new StopCardViewModel(new ItineraryStopDto
        {
            SortOrder = 1, TimeSlot = ItineraryTimeSlot.Morning, StartTimeLocal = T(9), EndTimeLocal = T(10, 30),
            DisplayName = "Museum", Category = null, ShortDescription = null, DisplayAddress = null,
            DisplayLatitude = null, DisplayLongitude = null, EstimatedCost = null, CurrencyCode = null,
            EstimatedVisitMinutes = 90, TravelMinutesFromPrevious = null, OpeningHours = hours
        }, tuesday);
        Assert.Equal("Opens at 11:00, planned at 09:00", card.HoursWarning);
        Assert.Equal("Move to 11:00", card.HoursFixText);

        // Closed all day already says "Closed on Monday"; no second warning.
        var monday = new StopCardViewModel(card.Stop, tuesday.AddDays(-1));
        Assert.True(monday.IsClosedOnTheDay);
        Assert.False(monday.HasHoursWarning);
    }
}
