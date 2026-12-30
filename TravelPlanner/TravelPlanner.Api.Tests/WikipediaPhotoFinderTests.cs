using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Api.Photos;

namespace TravelPlanner.Api.Tests;

public class WikipediaPhotoFinderTests
{
    // Canned Wikipedia answers: a search answer per query word, and the credits answer.
    private sealed class FakeWikipedia(Func<string, string?> answer) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public List<string?> UserAgents { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = Uri.UnescapeDataString(request.RequestUri!.Query);
            lock (Requests)
            {
                Requests.Add(url);
                UserAgents.Add(request.Headers.UserAgent.ToString());
            }
            var json = answer(url);
            return Task.FromResult(json is null
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    private const string LouvreSearch = """
        {"query":{"pages":[
          {"title":"Louvre Abu Dhabi","index":2,"pageimage":"LouvreAD.jpg","thumbnail":{"source":"https://upload.wikimedia.org/ad.jpg"},"coordinates":[{"lat":24.53,"lon":54.40}]},
          {"title":"Louvre","index":1,"pageimage":"Louvre_Museum.jpg","thumbnail":{"source":"https://thumb.wikimedia.org/louvre.jpg"},"coordinates":[{"lat":48.8611,"lon":2.3358}]}
        ]}}
        """;

    private const string Credits = """
        {"query":{"pages":[
          {"title":"File:Louvre Museum.jpg","imageinfo":[{"extmetadata":{
            "Artist":{"value":"<a href=\"//commons.wikimedia.org/wiki/User:Jane\">Jane &amp; Co</a>"},
            "LicenseShortName":{"value":"CC BY-SA 4.0"}}}]}
        ]}}
        """;

    private static WikipediaPhotoFinder Finder(FakeWikipedia wikipedia, StopPhotoOptions? settings = null) =>
        new(new HttpClient(wikipedia), Options.Create(settings ?? new StopPhotoOptions()), TimeProvider.System,
            NullLogger<WikipediaPhotoFinder>.Instance);

    private static ItineraryStop Stop(string name, double? lat = null, double? lng = null) =>
        new() { DisplayName = name, DisplayLatitude = lat, DisplayLongitude = lng };

    [Fact]
    public async Task AStopWhoseCreditCouldNotBeReadIsTriedAgainLater()
    {
        // Seen on 30 Dec: Wikipedia answered the search but refused the credits request, and the stop was marked
        // "no photo" for good. It must stay unchecked so a later plan looks it up again.
        var wikipedia = new FakeWikipedia(url => url.Contains("generator=search") ? LouvreSearch : null);
        var stop = Stop("Louvre Museum", 48.8606, 2.3376);
        await Finder(wikipedia).FillAsync([stop], "Paris");
        Assert.Null(stop.PhotoUrl);
        Assert.Null(stop.PhotoCheckedAtUtc);
    }

    [Fact]
    public async Task TooManyRequestsIsTriedOnceMoreAfterAMoment()
    {
        var refused = false;
        var handler = new Throttled(() => { var first = !refused; refused = true; return first; },
            url => url.Contains("generator=search") ? LouvreSearch : Credits);
        var stop = Stop("Louvre Museum", 48.8606, 2.3376);
        await new WikipediaPhotoFinder(new HttpClient(handler), Options.Create(new StopPhotoOptions()), TimeProvider.System,
            NullLogger<WikipediaPhotoFinder>.Instance).FillAsync([stop], "Paris");
        Assert.NotNull(stop.PhotoUrl);
        Assert.Equal(3, handler.Count);
    }

    private sealed class Throttled(Func<bool> refuse, Func<string, string> answer) : HttpMessageHandler
    {
        public int Count;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Count);
            if (refuse()) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(answer(Uri.UnescapeDataString(request.RequestUri!.Query)), Encoding.UTF8, "application/json")
            });
        }
    }

    [Fact]
    public async Task ANearbyArticleNamedLikeTheStopGivesItsPhotoAndCredit()
    {
        var wikipedia = new FakeWikipedia(url => url.Contains("generator=search") ? LouvreSearch : Credits);
        var stop = Stop("Louvre Museum", 48.8606, 2.3376);
        await Finder(wikipedia).FillAsync([stop], "Paris");

        Assert.Equal("https://thumb.wikimedia.org/louvre.jpg", stop.PhotoUrl);
        Assert.Equal("Photo: Jane & Co, CC BY-SA 4.0", stop.PhotoCredit);
        Assert.Equal("https://en.wikipedia.org/wiki/File:Louvre_Museum.jpg", stop.PhotoSourceUrl);
        Assert.NotNull(stop.PhotoCheckedAtUtc);
        Assert.Contains(wikipedia.Requests, r => r.Contains("gsrsearch=Louvre Museum Paris") && r.Contains("pilicense=free"));
        Assert.All(wikipedia.UserAgents, ua => Assert.StartsWith("TravelPlanner/", ua));
    }

    [Fact]
    public async Task StopsAlreadyLookedUpAreNotLookedUpAgain()
    {
        var wikipedia = new FakeWikipedia(_ => throw new InvalidOperationException("no request expected"));
        var stop = Stop("Louvre Museum");
        stop.PhotoCheckedAtUtc = DateTime.UtcNow;
        await Finder(wikipedia).FillAsync([stop], "Paris");
        Assert.Empty(wikipedia.Requests);
    }

    [Fact]
    public async Task WhenWikipediaFailsTheStopHasNoPhotoAndCanBeTriedAgain()
    {
        var wikipedia = new FakeWikipedia(_ => null);
        var stop = Stop("Louvre Museum", 48.8606, 2.3376);
        await Finder(wikipedia).FillAsync([stop], "Paris");
        Assert.Null(stop.PhotoUrl);
        Assert.Null(stop.PhotoCheckedAtUtc);
    }

    [Fact]
    public async Task APhotoWithoutAReadableCreditIsLeftOut()
    {
        var wikipedia = new FakeWikipedia(url => url.Contains("generator=search") ? LouvreSearch : """{"query":{"pages":[]}}""");
        var stop = Stop("Louvre Museum", 48.8606, 2.3376);
        await Finder(wikipedia).FillAsync([stop], "Paris");
        Assert.Null(stop.PhotoUrl);
        Assert.NotNull(stop.PhotoCheckedAtUtc);
    }

    [Fact]
    public async Task SwitchedOffMeansNoRequests()
    {
        var wikipedia = new FakeWikipedia(_ => LouvreSearch);
        await Finder(wikipedia, new StopPhotoOptions { Enabled = false }).FillAsync([Stop("Louvre Museum")], "Paris");
        Assert.Empty(wikipedia.Requests);
    }

    [Fact]
    public void OnlyAnArticleThatIsClearlyTheStopIsPicked()
    {
        WikipediaPhotoFinder.WikiPage Page(string title, double? lat = null, double? lng = null) =>
            new(title, "https://upload.wikimedia.org/x.jpg", "x.jpg", lat, lng);

        // Real Beirut results for "Beirut Corniche": the city and a district are not the promenade.
        Assert.Null(WikipediaPhotoFinder.PickPage(Stop("Beirut Corniche", 33.901, 35.482), "Beirut",
            [Page("Beirut", 33.898, 35.506), Page("Ras Beirut", 33.9, 35.467), Page("West Beirut")], 2));
        // A nearby event is not the place either, however close it is.
        Assert.Null(WikipediaPhotoFinder.PickPage(Stop("Port of Beirut walk", 33.9014, 35.5192), "Beirut",
            [Page("2020 Beirut explosion", 33.9013, 35.5191)], 2));
        // A restaurant without an article: the people the search finds are never used.
        Assert.Null(WikipediaPhotoFinder.PickPage(Stop("Em Sherif"), "Beirut", [Page("Nicole Saba"), Page("Magdi Yacoub")], 2));
        // An article without coordinates is used when its name is the stop's.
        Assert.Equal("National Museum of Beirut", WikipediaPhotoFinder.PickPage(Stop("National Museum of Beirut", 33.878, 35.515), "Beirut",
            [Page("1983 Beirut barracks bombings", 33.829, 35.495), Page("National Museum of Beirut")], 2)?.Title);
        // A shorter name only counts nearby: "Louvre" in Paris, not in Abu Dhabi.
        Assert.Null(WikipediaPhotoFinder.PickPage(Stop("Louvre Museum", 48.86, 2.337), "Paris", [Page("Louvre Abu Dhabi", 24.53, 54.4)], 2));
        Assert.Null(WikipediaPhotoFinder.PickPage(Stop("Louvre Museum"), "Paris", [Page("Louvre")], 2));
    }

    // Real Lisbon results for "Pastéis de Belém Lisbon": the pastry shop has no article of its own.
    private const string PasteisSearch = """
        {"query":{"pages":[
          {"title":"Belém Tower","index":1,"pageimage":"Belem_Tower.jpg","thumbnail":{"source":"https://upload.wikimedia.org/belem-tower.jpg"},"coordinates":[{"lat":38.6916,"lon":-9.2160}]},
          {"title":"Belém (Lisbon)","index":2,"pageimage":"Torre_de_Belem.jpg","thumbnail":{"source":"https://upload.wikimedia.org/belem.jpg"},"coordinates":[{"lat":38.6975,"lon":-9.2161}]},
          {"title":"Pastel de nata","index":3,"pageimage":"Pastel_de_nata.jpg","thumbnail":{"source":"https://upload.wikimedia.org/nata.jpg"}}
        ]}}
        """;

    private const string BelemTowerCredits = """
        {"query":{"pages":[
          {"title":"File:Belem Tower.jpg","imageinfo":[{"extmetadata":{
            "Artist":{"value":"Alvesgaspar"},"LicenseShortName":{"value":"CC BY-SA 3.0"}}}]}
        ]}}
        """;

    private static WikipediaPhotoFinder.WikiPage Article(string title, double? lat = null, double? lng = null) =>
        new(title, "https://upload.wikimedia.org/x.jpg", "x.jpg", lat, lng);

    [Fact]
    public async Task APastryShopNamedAfterItsDistrictGetsNoPhotoOfTheDistrictsTower()
    {
        var wikipedia = new FakeWikipedia(url => url.Contains("generator=search") ? PasteisSearch : BelemTowerCredits);
        var stop = Stop("Pastéis de Belém", 38.6975, -9.2032);
        await Finder(wikipedia).FillAsync([stop], "Lisbon");

        Assert.Null(stop.PhotoUrl);
        Assert.Null(stop.PhotoCredit);
        // Looked up all the same, so it isn't searched again with every plan.
        Assert.NotNull(stop.PhotoCheckedAtUtc);
    }

    [Fact]
    public async Task TheTowerItselfStillGetsItsPhoto()
    {
        var wikipedia = new FakeWikipedia(url => url.Contains("generator=search") ? PasteisSearch : BelemTowerCredits);
        var stop = Stop("Belém Tower", 38.6915, -9.2159);
        await Finder(wikipedia).FillAsync([stop], "Lisbon");

        Assert.Equal("https://upload.wikimedia.org/belem-tower.jpg", stop.PhotoUrl);
        Assert.Equal("Photo: Alvesgaspar, CC BY-SA 3.0", stop.PhotoCredit);
    }

    [Fact]
    public void APartOfTheNameIsNotEnoughUnlessTheArticleIsRightThere()
    {
        var pasteis = Stop("Pastéis de Belém", 38.6975, -9.2032);
        Assert.Null(WikipediaPhotoFinder.PickPage(pasteis, "Lisbon",
            [Article("Belém Tower", 38.6916, -9.2160), Article("Belém (Lisbon)", 38.6975, -9.2161), Article("Belém")], 2));
        // Even a district article placed 400 m away is too far for a partial name.
        Assert.Null(WikipediaPhotoFinder.PickPage(pasteis, "Lisbon", [Article("Belém", 38.6975, -9.1986)], 2));

        // "Louvre" for "Louvre Museum": the article sits on the museum, about 150 m from the stop.
        var louvre = Stop("Louvre Museum", 48.8606, 2.3376);
        Assert.Equal("Louvre", WikipediaPhotoFinder.PickPage(louvre, "Paris", [Article("Louvre", 48.8611, 2.3358)], 2)?.Title);
        // The same title a kilometre away is not accepted.
        Assert.Null(WikipediaPhotoFinder.PickPage(louvre, "Paris", [Article("Louvre", 48.8606, 2.3513)], 2));
        // The limit is a setting.
        Assert.Equal("Louvre", WikipediaPhotoFinder.PickPage(louvre, "Paris", [Article("Louvre", 48.8606, 2.3513)], 2, partialNameMaxMeters: 1500)?.Title);
    }

    [Fact]
    public void TheWholeNameWinsOverAnEarlierPartialMatch()
    {
        var stop = Stop("Belém Tower", 38.6915, -9.2159);
        var picked = WikipediaPhotoFinder.PickPage(stop, "Lisbon",
            [Article("Belém", 38.6916, -9.2160), Article("Belém Tower", 38.6916, -9.2160)], 2);
        Assert.Equal("Belém Tower", picked?.Title);
    }

    [Fact]
    public void TheGooglePlacesNameCountsAsTheStopsName()
    {
        // The plan says "Belém Tower viewpoint"; Google Places knows it as "Torre de Belém".
        var stop = Stop("Belém Tower viewpoint", 38.6915, -9.2159);
        stop.Place = new Place { Name = "Torre de Belém" };
        Assert.Equal("Torre de Belém", WikipediaPhotoFinder.PickPage(stop, "Lisbon",
            [Article("Lisbon", 38.72, -9.14), Article("Torre de Belém", 38.6916, -9.2160)], 2)?.Title);
        // Without the Places name, nothing fits.
        stop.Place = null;
        Assert.Null(WikipediaPhotoFinder.PickPage(stop, "Lisbon", [Article("Torre de Belém", 38.6916, -9.2160)], 2));
    }

    [Fact]
    public void AWholeNameMatchFarAwayIsASameNamedPlaceElsewhere()
    {
        var stop = Stop("Belém Tower", 38.6915, -9.2159);
        Assert.Null(WikipediaPhotoFinder.PickPage(stop, "Lisbon", [Article("Belém Tower", 40.0, -8.0)], 2));
    }

    [Theory]
    [InlineData("Corniche Beirut", "Beirut Corniche", true)]
    [InlineData("Château de Versailles", "Chateau de Versailles", true)]
    [InlineData("Sagrada Família", "Sagrada Familia Basilica", true)]
    [InlineData("Museum", "Museum", true)]
    [InlineData("Museum of Fine Arts", "Museum", false)]
    [InlineData("Beirut", "Beirut Corniche", false)]
    public void NamesAreComparedWordByWord(string title, string stopName, bool expected) =>
        Assert.Equal(expected, WikipediaPhotoFinder.IsNamedLike(title, stopName, "Beirut"));
}
