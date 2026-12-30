using System.Net;
using System.Text;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

// "Where are you staying?" on New trip and Edit trip: hotels near the destination as the traveller types.
public class StaySuggestionsFormTests
{
    private sealed class FakeStays : IStaySearch
    {
        public List<(string Text, string Destination)> Queries { get; } = [];
        public Exception? Fail { get; set; }
        public Task<IReadOnlyList<StaySuggestion>> SuggestAsync(string text, string destination, CancellationToken cancellationToken = default)
        {
            Queries.Add((text, destination));
            if (Fail is { } error) return Task.FromException<IReadOnlyList<StaySuggestion>>(error);
            IReadOnlyList<StaySuggestion> found = text.StartsWith("Aven", StringComparison.OrdinalIgnoreCase)
                ? [new("Avenida Palace", "Rua 1º de Dezembro 123, Lisbon"), new("Avenida Hostel", null)]
                : [];
            return Task.FromResult(found);
        }
    }

    private readonly StubTripsApi api = new();
    private readonly StubNavigation navigation = new();
    private readonly FakeStays stays = new();
    private readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider clock = TripTestData.Clock();

    private NewTripViewModel NewTrip() => new(api, navigation, clock, staySearch: stays) { Destination = "Lisbon" };

    private async Task Type(TripFormViewModel vm, string text)
    {
        vm.StayAddress = text;
        clock.Advance(TripFormViewModel.StaySuggestionDelay);
        await vm.StaySuggestionsLoad;
    }

    [Fact]
    public async Task TypingShowsHotelsNearTheDestinationAndATapFillsNameAndAddress()
    {
        var vm = NewTrip();
        await Type(vm, "Avenida");

        Assert.True(vm.HasStaySuggestions);
        Assert.Equal([("Avenida", "Lisbon")], stays.Queries);
        Assert.Equal(["Avenida Palace", "Avenida Hostel"], vm.StaySuggestions.Select(s => s.Name));

        vm.PickStaySuggestionCommand.Execute(vm.StaySuggestions[0]);

        Assert.Equal("Avenida Palace, Rua 1º de Dezembro 123, Lisbon", vm.StayAddress);
        Assert.False(vm.HasStaySuggestions);
        Assert.Equal("Avenida Palace, Rua 1º de Dezembro 123, Lisbon", Request(vm).StayAddress);
        // Picking doesn't ask again.
        clock.Advance(TripFormViewModel.StaySuggestionDelay);
        await vm.StaySuggestionsLoad;
        Assert.Single(stays.Queries);
    }

    [Fact]
    public async Task AHotelWithoutAnAddressFillsItsName()
    {
        var vm = NewTrip();
        await Type(vm, "Avenida");
        vm.PickStaySuggestionCommand.Execute(vm.StaySuggestions[1]);
        Assert.Equal("Avenida Hostel", vm.StayAddress);
    }

    [Fact]
    public async Task NothingIsAskedUntilTypingPauses()
    {
        var vm = NewTrip();
        vm.StayAddress = "Ave";
        vm.StayAddress = "Aven";
        clock.Advance(TripFormViewModel.StaySuggestionDelay - TimeSpan.FromMilliseconds(1));
        Assert.Empty(stays.Queries);
        vm.StayAddress = "Avenida";
        clock.Advance(TripFormViewModel.StaySuggestionDelay);
        await vm.StaySuggestionsLoad;
        // Only the latest text is asked about.
        Assert.Equal(["Avenida"], stays.Queries.Select(q => q.Text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("A")]
    [InlineData("Av")]
    [InlineData("  A  ")]
    public async Task FewerThanThreeLettersAsksNothing(string text)
    {
        var vm = NewTrip();
        await Type(vm, "Avenida");
        await Type(vm, text);
        Assert.False(vm.HasStaySuggestions);
        Assert.Single(stays.Queries);
    }

    [Fact]
    public async Task OfflineTheListStaysEmptyAndTheTextIsKept()
    {
        var vm = NewTrip();
        stays.Fail = new HttpRequestException("offline");
        await Type(vm, "Avenida");
        Assert.False(vm.HasStaySuggestions);
        Assert.Equal("Avenida", Request(vm).StayAddress);
    }

    [Fact]
    public async Task ClosingTheListHidesItAndCancelsTheSearch()
    {
        var vm = NewTrip();
        await Type(vm, "Avenida");
        vm.ClearStaySuggestionsCommand.Execute(null);
        Assert.False(vm.HasStaySuggestions);

        vm.StayAddress = "Avenida P";
        vm.ClearStaySuggestionsCommand.Execute(null);
        clock.Advance(TripFormViewModel.StaySuggestionDelay);
        await vm.StaySuggestionsLoad;
        Assert.False(vm.HasStaySuggestions);
        Assert.Single(stays.Queries);
    }

    [Fact]
    public async Task EditingATripDoesNotSuggestItsSavedStay()
    {
        var trip = await api.Inner.CreateTripAsync(new TripRequest
        {
            DestinationName = "Lisbon", DestinationCountryCode = "PT", StartDate = TripTestData.Today.AddDays(10),
            EndDate = TripTestData.Today.AddDays(12), BudgetLevel = TripBudgetLevel.Medium, InterestIds = [1],
            StayAddress = "Avenida Palace, Lisbon"
        });
        var vm = new EditTripViewModel(api, navigation, clock, staySearch: stays) { TripId = trip.Id };
        await vm.LoadCommand.ExecuteAsync(null);
        clock.Advance(TripFormViewModel.StaySuggestionDelay);
        await vm.StaySuggestionsLoad;

        Assert.Equal("Avenida Palace, Lisbon", vm.StayAddress);
        Assert.Empty(stays.Queries);

        // Typing afterwards does suggest, near the trip's destination.
        await Type(vm, "Avenida");
        Assert.Equal([("Avenida", "Lisbon")], stays.Queries);
        Assert.True(vm.HasStaySuggestions);
    }

    [Fact]
    public async Task WithoutASearchTypingStillWorks()
    {
        var vm = new NewTripViewModel(api, navigation, clock) { Destination = "Lisbon" };
        await Type(vm, "Avenida Palace");
        Assert.False(vm.HasStaySuggestions);
        Assert.Equal("Avenida Palace", Request(vm).StayAddress);
    }

    [Fact]
    public async Task TheApiAnswerBecomesSuggestions()
    {
        var asked = new List<Uri>();
        var handler = new StubHttpHandler(request =>
        {
            asked.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    [{"name":" Avenida Palace ","address":"Rua 1º de Dezembro 123, Lisbon","placeId":"a"},
                     {"name":"Memmo Alfama","address":" ","placeId":"b"},
                     {"name":"","address":null,"placeId":"c"}]
                    """, Encoding.UTF8, "application/json")
            });
        });
        var search = new ApiStaySearch(new HttpClient(handler) { BaseAddress = new Uri("https://api.example/") });

        var found = await search.SuggestAsync("  Avenida   Pal ", " São Paulo ");

        Assert.Equal([new StaySuggestion("Avenida Palace", "Rua 1º de Dezembro 123, Lisbon"), new StaySuggestion("Memmo Alfama", null)], found);
        var uri = Assert.Single(asked);
        Assert.Equal("/api/places/stays", uri.AbsolutePath);
        Assert.Equal("?q=Avenida Pal&destination=São Paulo", Uri.UnescapeDataString(uri.Query));
        Assert.Empty(await search.SuggestAsync("Av", "Lisbon"));
        Assert.Single(asked);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task AFailedAnswerSuggestsNothing(HttpStatusCode status)
    {
        var handler = new StubHttpHandler(_ => Task.FromResult(new HttpResponseMessage(status)));
        var search = new ApiStaySearch(new HttpClient(handler) { BaseAddress = new Uri("https://api.example/") });
        Assert.Empty(await search.SuggestAsync("Avenida", "Lisbon"));
    }

    [Fact]
    public async Task AnUnreachableApiSuggestsNothing()
    {
        var offline = new ApiStaySearch(new HttpClient(new StubHttpHandler(_ => throw new HttpRequestException("offline")))
            { BaseAddress = new Uri("https://api.example/") });
        Assert.Empty(await offline.SuggestAsync("Avenida", "Lisbon"));
        var broken = new ApiStaySearch(new HttpClient(new StubHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent("not json", Encoding.UTF8, "application/json") }))) { BaseAddress = new Uri("https://api.example/") });
        Assert.Empty(await broken.SuggestAsync("Avenida", "Lisbon"));
    }

    [Fact]
    public void TheSavedTextIsNameAndAddressLikeTheHotelCards()
    {
        Assert.Equal("Avenida Palace, Lisbon", StayRules.StayText(" Avenida Palace ", " Lisbon "));
        Assert.Equal("Avenida Palace, Lisbon", StayRules.StayText("Avenida Palace", "Avenida Palace, Lisbon"));
        Assert.Equal("Avenida Palace", StayRules.StayText("Avenida Palace", "  "));
        Assert.Equal(StayRules.MaximumAddressLength, StayRules.StayText("Hotel", new string('x', 300)).Length);
    }

    private static TripRequest Request(TripFormViewModel vm) =>
        (TripRequest)typeof(TripFormViewModel).GetMethod("BuildRequest",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(vm, null)!;
}
