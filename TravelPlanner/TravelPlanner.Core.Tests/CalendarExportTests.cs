using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.Tests;

public class CalendarExportTests
{
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 8, 15, 0, TimeSpan.Zero);

    private static ItineraryStopDto Stop(int order, ItineraryTimeSlot slot, TimeOnly? start = null, TimeOnly? end = null,
        string name = "Jerónimos Monastery", int? minutes = 90) => new()
    {
        SortOrder = order, TimeSlot = slot, StartTimeLocal = start, EndTimeLocal = end, DisplayName = name,
        Category = "Monument", ShortDescription = "Manueline cloisters, by the river.", DisplayAddress = "Praça do Império, 1400-206 Lisboa",
        DisplayLatitude = 38.6979, DisplayLongitude = -9.2068, EstimatedCost = 12.5m, CurrencyCode = "EUR",
        EstimatedVisitMinutes = minutes, TravelMinutesFromPrevious = null
    };

    private static TripItineraryDto Plan(params ItineraryStopDto[] stops) => new(40, 3, true,
    [
        new ItineraryDayDto { DayNumber = 1, ItineraryDate = new DateOnly(2027, 3, 10), Theme = "Belém, by the river", Notes = null, Stops = stops }
    ]);

    // Unfolded lines, so long values can be checked as one line.
    private static string[] Lines(string file) => file.Replace("\r\n ", "").Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public void EachStopIsOneEventAtItsLocalTimes()
    {
        var file = CalendarExport.Build(7, "Lisbon", Plan(
            Stop(1, ItineraryTimeSlot.Morning, new(9, 30), new(11, 0)),
            Stop(2, ItineraryTimeSlot.Evening, new(23, 0), new(0, 30), name: "Fado, Alfama")), Now);
        var lines = Lines(file);
        Assert.Equal("BEGIN:VCALENDAR", lines[0]);
        Assert.Equal("END:VCALENDAR", lines[^1]);
        Assert.Equal(2, lines.Count(l => l == "BEGIN:VEVENT"));
        Assert.Contains("X-WR-CALNAME:Lisbon trip", lines);
        Assert.Contains("DTSTAMP:20270301T081500Z", lines);
        // Floating times: no Z and no time zone, so 09:30 means 09:30 in Lisbon.
        Assert.Contains("DTSTART:20270310T093000", lines);
        Assert.Contains("DTEND:20270310T110000", lines);
        // Past midnight ends the next day.
        Assert.Contains("DTSTART:20270310T230000", lines);
        Assert.Contains("DTEND:20270311T003000", lines);
        Assert.Contains("UID:triply-trip7-day1-stop1@triply.app", lines);
        Assert.Contains("SEQUENCE:3", lines);
        Assert.Contains(@"SUMMARY:Fado\, Alfama", lines);
        Assert.Contains(@"LOCATION:Praça do Império\, 1400-206 Lisboa", lines);
        Assert.Contains("GEO:38.6979;-9.2068", lines);
        var description = lines.First(l => l.StartsWith("DESCRIPTION:"));
        Assert.Contains(@"Monument\nManueline cloisters\, by the river.\nEstimated cost: 12.5 EUR", description);
        Assert.Contains(@"Day 1: Belém\, by the river", description);
    }

    [Fact]
    public void StopsWithoutTimesGetTheirPartOfTheDayOneAfterTheOther()
    {
        var lines = Lines(CalendarExport.Build(7, "Lisbon", Plan(
            Stop(1, ItineraryTimeSlot.Morning, minutes: 60),
            Stop(2, ItineraryTimeSlot.Morning, minutes: null),
            Stop(3, ItineraryTimeSlot.Afternoon, minutes: 45)), Now));
        Assert.Equal(["DTSTART:20270310T090000", "DTSTART:20270310T100000", "DTSTART:20270310T130000"],
            lines.Where(l => l.StartsWith("DTSTART:")));
        Assert.Equal(["DTEND:20270310T100000", "DTEND:20270310T113000", "DTEND:20270310T134500"],
            lines.Where(l => l.StartsWith("DTEND:")));
        Assert.Contains(lines, l => l.StartsWith("DESCRIPTION:") && l.Contains("No set time: planned for the morning."));
    }

    [Fact]
    public void LongLinesAreFoldedWithoutBreakingCharacters()
    {
        var name = string.Concat(Enumerable.Repeat("Pastéis de Belém ", 12)).Trim();
        var file = CalendarExport.Build(7, "Lisbon", Plan(Stop(1, ItineraryTimeSlot.Morning, new(9, 0), new(10, 0), name)), Now);
        Assert.All(file.Split("\r\n"), line => Assert.True(System.Text.Encoding.UTF8.GetByteCount(line) <= 75, line));
        Assert.DoesNotContain('\uFFFD', file);
        Assert.Contains("SUMMARY:" + name, Lines(file));
        Assert.EndsWith("\r\n", file);
        Assert.DoesNotContain("\n", file.Replace("\r\n", ""));
    }

    [Theory]
    [InlineData("Lisbon", "Lisbon trip.ics")]
    [InlineData("Paris: Île/de?France", "Paris Île de France trip.ics")]
    [InlineData("  ...  ", "Triply trip.ics")]
    public void TheFileIsNamedAfterTheDestination(string destination, string expected) =>
        Assert.Equal(expected, CalendarExport.FileName(destination));

    [Fact]
    public void TextValuesAreEscaped() =>
        Assert.Equal(@"a\\b\;c\,d\ne\nf", CalendarExport.Text("a\\b;c,d\r\ne\nf"));
}