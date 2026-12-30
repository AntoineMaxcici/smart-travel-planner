using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TravelPlanner.Api.Photos;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Tests;

// The photo on a trip's card: Wikipedia's free lead image of the destination, with its credit.
public class DestinationPhotoFinderTests
{
    private sealed class FakeWikipedia(Func<string, string?> answer) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = Uri.UnescapeDataString(request.RequestUri!.Query);
            lock (Requests) Requests.Add(url);
            var json = answer(url);
            return Task.FromResult(json is null
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    private const string LisbonSearch = """
        {"query":{"pages":[
          {"title":"Lisbon Metro","index":2,"pageimage":"Metro.jpg","thumbnail":{"source":"https://upload.wikimedia.org/metro.jpg"}},
          {"title":"Lisbon","index":1,"pageimage":"Lisbon_skyline.jpg","thumbnail":{"source":"https://upload.wikimedia.org/lisbon.jpg"},"coordinates":[{"lat":38.72,"lon":-9.14}]}
        ]}}
        """;

    private const string LisbonCredits = """
        {"query":{"pages":[
          {"title":"File:Lisbon skyline.jpg","imageinfo":[{"extmetadata":{
            "Artist":{"value":"<a href=\"//commons.wikimedia.org/wiki/User:Ana\">Ana Silva</a> (talk)"},
            "LicenseShortName":{"value":"CC BY-SA 4.0"}}}]}
        ]}}
        """;

    private static WikipediaPhotoFinder Finder(FakeWikipedia wikipedia, StopPhotoOptions? settings = null) =>
        new(new HttpClient(wikipedia), Options.Create(settings ?? new StopPhotoOptions()), TimeProvider.System,
            NullLogger<WikipediaPhotoFinder>.Instance);

    [Fact]
    public async Task TheArticleAboutTheCityGivesItsPhotoAndCredit()
    {
        var wikipedia = new FakeWikipedia(url => url.Contains("generator=search") ? LisbonSearch : LisbonCredits);

        var photo = await Finder(wikipedia).FindAsync("Lisbon");

        Assert.Equal(new DestinationPhotoDto
        {
            PhotoUrl = "https://upload.wikimedia.org/lisbon.jpg", Credit = "Photo: Ana Silva, CC BY-SA 4.0",
            SourceUrl = "https://en.wikipedia.org/wiki/File:Lisbon_skyline.jpg"
        }, photo);
        Assert.Contains(wikipedia.Requests, r => r.Contains("gsrsearch=Lisbon") && r.Contains("pilicense=free"));
    }

    [Theory]
    [InlineData("Lisbon", "Lisbon", true)]
    [InlineData("Lisbon, Portugal", "Lisbon", true)]
    [InlineData("Paris, Texas", "Paris, Texas", true)]
    [InlineData("Paris", "Paris (France)", true)]
    [InlineData("São Paulo", "Sao Paulo", true)]
    [InlineData("Lisbon", "Lisbon Metro", false)]
    [InlineData("Lisbon", "Belém Tower", false)]
    [InlineData("New York", "York", false)]
    public void OnlyAnArticleNamedLikeThePlaceIsPicked(string destination, string title, bool picked)
    {
        var page = new WikipediaPhotoFinder.WikiPage(title, "https://upload.wikimedia.org/x.jpg", "X.jpg", null, null);
        Assert.Equal(picked, WikipediaPhotoFinder.PickDestinationPage(destination, [page]) is not null);
    }

    [Fact]
    public async Task NoArticleOrNoCreditMeansNoPhoto()
    {
        var onlyTheMetro = new FakeWikipedia(url => url.Contains("generator=search")
            ? """{"query":{"pages":[{"title":"Lisbon Metro","index":1,"pageimage":"M.jpg","thumbnail":{"source":"https://upload.wikimedia.org/m.jpg"}}]}}"""
            : LisbonCredits);
        Assert.Null(await Finder(onlyTheMetro).FindAsync("Lisbon"));

        var noCredit = new FakeWikipedia(url => url.Contains("generator=search") ? LisbonSearch : """{"query":{"pages":[]}}""");
        Assert.Null(await Finder(noCredit).FindAsync("Lisbon"));

        var nothing = new FakeWikipedia(_ => """{"batchcomplete":true}""");
        Assert.Null(await Finder(nothing).FindAsync("Atlantis"));
    }

    [Fact]
    public async Task SwitchedOffAsksNobody()
    {
        var wikipedia = new FakeWikipedia(_ => LisbonSearch);
        Assert.Null(await Finder(wikipedia, new StopPhotoOptions { Enabled = false }).FindAsync("Lisbon"));
        Assert.Empty(wikipedia.Requests);
    }
}

// GET /api/photos/destination?name=&country=: kept on the server per destination.
public sealed class DestinationPhotoEndpointTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private sealed class FakeFinder : IDestinationPhotoFinder
    {
        public List<string> Asked { get; } = [];
        public Func<string, DestinationPhotoDto?> Answer { get; set; } = name => name == "Lisbon"
            ? new DestinationPhotoDto { PhotoUrl = "https://upload.wikimedia.org/lisbon.jpg", Credit = "Photo: Ana, CC BY-SA 4.0",
                SourceUrl = "https://en.wikipedia.org/wiki/File:Lisbon.jpg" }
            : null;
        public Exception? Fail { get; set; }
        public Task<DestinationPhotoDto?> FindAsync(string destination, CancellationToken cancellationToken = default)
        {
            lock (Asked) Asked.Add(destination);
            return Fail is { } error ? Task.FromException<DestinationPhotoDto?>(error) : Task.FromResult(Answer(destination));
        }
    }

    private (WebApplicationFactory<Program> Host, FakeFinder Finder) Create()
    {
        var finder = new FakeFinder();
        var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Replace(ServiceDescriptor.Singleton<IDestinationPhotoFinder>(finder))));
        return (host, finder);
    }

    private static async Task<HttpClient> SignedIn(WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = AuthApiFactory.Email, Password = AuthApiFactory.Password });
        login.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await login.Content.ReadFromJsonAsync<LoginResponse>())!.AccessToken);
        return client;
    }

    [Fact]
    public async Task APhotoIsLookedUpOncePerDestination()
    {
        var (host, finder) = Create();
        var client = await SignedIn(host);

        using var first = await client.GetAsync("/api/photos/destination?name=Lisbon&country=PT");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var photo = (await first.Content.ReadFromJsonAsync<DestinationPhotoDto>())!;
        Assert.Equal("https://upload.wikimedia.org/lisbon.jpg", photo.PhotoUrl);
        Assert.Equal("Photo: Ana, CC BY-SA 4.0", photo.Credit);

        // Another letter case and spacing is the same destination, already looked up.
        using var again = await client.GetAsync("/api/photos/destination?name=%20lisbon%20&country=pt");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(["Lisbon"], finder.Asked);
    }

    [Fact]
    public async Task NoPhotoIs204AndIsKeptToo()
    {
        var (host, finder) = Create();
        var client = await SignedIn(host);
        using var none = await client.GetAsync("/api/photos/destination?name=Atlantis");
        Assert.Equal(HttpStatusCode.NoContent, none.StatusCode);
        using var again = await client.GetAsync("/api/photos/destination?name=Atlantis");
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Single(finder.Asked);
    }

    [Fact]
    public async Task AFailedLookupIsTriedAgainNextTime()
    {
        var (host, finder) = Create();
        var client = await SignedIn(host);
        finder.Fail = new HttpRequestException("Wikipedia is down");
        using var failed = await client.GetAsync("/api/photos/destination?name=Lisbon");
        Assert.Equal(HttpStatusCode.NoContent, failed.StatusCode);

        finder.Fail = null;
        using var later = await client.GetAsync("/api/photos/destination?name=Lisbon");
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
        Assert.Equal(2, finder.Asked.Count);
    }

    [Fact]
    public async Task NoNameOrATooLongNameAsksNobody()
    {
        var (host, finder) = Create();
        var client = await SignedIn(host);
        using var empty = await client.GetAsync("/api/photos/destination?name=%20");
        using var tooLong = await client.GetAsync("/api/photos/destination?name=" + new string('a', DestinationPhotos.MaximumNameLength + 1));
        Assert.Equal(HttpStatusCode.NoContent, empty.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, tooLong.StatusCode);
        Assert.Empty(finder.Asked);
    }

    [Fact]
    public async Task NeedsSignIn()
    {
        var (host, finder) = Create();
        using var response = await host.CreateClient().GetAsync("/api/photos/destination?name=Lisbon");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(finder.Asked);
    }
}
