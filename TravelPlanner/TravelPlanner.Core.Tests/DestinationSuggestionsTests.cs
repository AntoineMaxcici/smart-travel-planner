using System.Net;
using System.Text;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

public class DestinationSuggestionsTests
{
    private sealed class FakeSearch : IDestinationSearch
    {
        public List<string> Queries { get; } = [];
        public Task<IReadOnlyList<DestinationSuggestion>> SuggestAsync(string text, CancellationToken cancellationToken = default)
        {
            Queries.Add(text);
            IReadOnlyList<DestinationSuggestion> found = text.StartsWith("Par", StringComparison.OrdinalIgnoreCase)
                ? [new("Paris", "Île-de-France Region", "France", "FR"), new("Paris", "Texas", "United States", "US")]
                : text.StartsWith("Lis", StringComparison.OrdinalIgnoreCase)
                    ? [new("Lisbon", "Lisbon", "Portugal", "PT")] : [];
            return Task.FromResult(found);
        }
    }

    private readonly StubTripsApi api = new();
    private readonly StubNavigation navigation = new();
    private readonly FakeSearch search = new();
    private readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider clock = TripTestData.Clock();

    private async Task Type(TripFormViewModel vm, string text)
    {
        vm.Destination = text;
        clock.Advance(TripFormViewModel.SuggestionDelay);
        await vm.SuggestionsLoad;
    }

    [Fact]
    public async Task TypingShowsPlacesAndPickingOneFillsInItsCountry()
    {
        var vm = new NewTripViewModel(api, navigation, clock, search);
        await Type(vm, "P");
        Assert.False(vm.HasSuggestions);
        Assert.Empty(search.Queries);

        await Type(vm, "Par");
        Assert.True(vm.HasSuggestions);
        Assert.Equal(["Île-de-France Region · France", "Texas · United States"], vm.Suggestions.Select(s => s.DetailText));

        vm.PickSuggestionCommand.Execute(vm.Suggestions[1]);
        // The second Paris keeps its region, so the planner knows which one.
        Assert.Equal("Paris, Texas", vm.Destination);
        Assert.False(vm.HasSuggestions);
        Assert.Equal("US", Request(vm).DestinationCountryCode);
        // Picking doesn't search again.
        Assert.Single(search.Queries);

        // Typing something else drops the country.
        await Type(vm, "Lis");
        Assert.Null(Request(vm).DestinationCountryCode);
        Assert.True(vm.AcceptFirstSuggestion());
        Assert.Equal("Lisbon", vm.Destination);
        Assert.Equal("PT", Request(vm).DestinationCountryCode);
        Assert.False(vm.AcceptFirstSuggestion());
    }

    [Fact]
    public async Task OnlyTheLatestTextIsSearchedAndClosingHidesTheList()
    {
        var vm = new NewTripViewModel(api, navigation, clock, search);
        vm.Destination = "Pa";
        vm.Destination = "Par";
        clock.Advance(TripFormViewModel.SuggestionDelay);
        await vm.SuggestionsLoad;
        Assert.Equal(["Par"], search.Queries);
        vm.ClearSuggestionsCommand.Execute(null);
        Assert.False(vm.HasSuggestions);
        await Type(vm, "Xyz");
        Assert.False(vm.HasSuggestions);
    }

    [Fact]
    public async Task EditingATripKeepsItsCountryWithoutSuggestingOnLoad()
    {
        var trip = await api.Inner.CreateTripAsync(new TripRequest
        {
            DestinationName = "Lisbon", DestinationCountryCode = "PT", StartDate = TripTestData.Today.AddDays(10),
            EndDate = TripTestData.Today.AddDays(12), BudgetLevel = TripBudgetLevel.Medium, InterestIds = [1]
        });
        var vm = new EditTripViewModel(api, navigation, clock, search) { TripId = trip.Id };
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.SuggestionsLoad;
        Assert.Empty(search.Queries);
        Assert.False(vm.HasSuggestions);
        Assert.Equal("PT", Request(vm).DestinationCountryCode);
    }

    [Fact]
    public async Task WithoutASearchTypingStillWorks()
    {
        var vm = new NewTripViewModel(api, navigation, clock);
        await Type(vm, "Lisbon");
        Assert.False(vm.HasSuggestions);
        Assert.Equal("Lisbon", Request(vm).DestinationName);
    }

    [Fact]
    public async Task OpenMeteoAnswersBecomeSuggestionsWithoutDuplicates()
    {
        var asked = new List<Uri>();
        var json = """
            {"results":[
              {"name":"Lisbon","admin1":"Lisbon","country":"Portugal","country_code":"PT"},
              {"name":"Lisbon","admin1":"Lisbon","country":"Portugal","country_code":"PT"},
              {"name":"Lisbon","admin1":"Maine","country":"United States","country_code":"us"},
              {"name":"Nowhere","country":null}
            ]}
            """;
        var handler = new StubHttpHandler(request =>
        {
            asked.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        });
        var openMeteo = new OpenMeteoDestinationSearch(new HttpClient(handler));
        var found = await openMeteo.SuggestAsync("  Lis   bon ");
        Assert.Equal([("Lisbon", "PT"), ("Lisbon", "US")], found.Select(s => (s.Name, s.CountryCode)));
        Assert.Equal("Portugal", found[0].DetailText);
        Assert.Contains("name=Lis%20bon", asked[0].Query);
        // The same text again is answered from memory.
        await openMeteo.SuggestAsync("lis bon");
        Assert.Single(asked);
        Assert.Empty(await openMeteo.SuggestAsync("L"));
    }

    [Fact]
    public async Task AnUnreachableSearchSuggestsNothing()
    {
        var handler = new StubHttpHandler(_ => throw new HttpRequestException("offline"));
        Assert.Empty(await new OpenMeteoDestinationSearch(new HttpClient(handler)).SuggestAsync("Lisbon"));
    }

    private static TripRequest Request(TripFormViewModel vm) =>
        (TripRequest)typeof(TripFormViewModel).GetMethod("BuildRequest",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(vm, null)!;
}