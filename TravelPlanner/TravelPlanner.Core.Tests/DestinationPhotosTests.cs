using System.Net;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

// The photo on each trip's card in My Trips: a free photo of the destination, kept on the device, stock photo otherwise.
public sealed class DestinationPhotosTests
{
    private const string LisbonJson = """
        {"photoUrl":"https://upload.wikimedia.org/lisbon.jpg","credit":"Photo: Ana Silva, CC BY-SA 4.0",
         "sourceUrl":"https://en.wikipedia.org/wiki/File:Lisbon_skyline.jpg"}
        """;

    private readonly MemoryPreferences preferences = new();
    private readonly FakeTimeProvider clock = TripTestData.Clock();
    private readonly List<Uri> asked = [];
    private Func<HttpRequestMessage, HttpResponseMessage> answer = request =>
        request.RequestUri!.Query.Contains("name=Lisbon")
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(LisbonJson, Encoding.UTF8, "application/json") }
            : new HttpResponseMessage(HttpStatusCode.NoContent);

    private ApiDestinationPhotos Photos() => new(new HttpClient(new StubHttpHandler(request =>
    {
        lock (asked) asked.Add(request.RequestUri!);
        return Task.FromResult(answer(request));
    })) { BaseAddress = new Uri("https://api.example/") }, preferences, clock);

    [Fact]
    public async Task APhotoIsFetchedOnceAndKeptOnTheDevice()
    {
        var photo = await Photos().FindAsync("Lisbon", "PT");

        Assert.Equal("https://upload.wikimedia.org/lisbon.jpg", photo!.PhotoUrl);
        Assert.Equal("Photo: Ana Silva, CC BY-SA 4.0", photo.Credit);
        var uri = Assert.Single(asked);
        Assert.Equal("/api/photos/destination", uri.AbsolutePath);
        Assert.Equal("?name=Lisbon&country=PT", uri.Query);

        // Another time, even after the app restarts (a new service, the same device storage): no request.
        Assert.Equal(photo, await Photos().FindAsync(" lisbon ", "pt"));
        clock.Advance(TimeSpan.FromDays(29));
        Assert.Equal(photo, await Photos().FindAsync("Lisbon", "PT"));
        Assert.Single(asked);

        // After 30 days it is asked again, in case Wikipedia has a better one.
        clock.Advance(TimeSpan.FromDays(2));
        await Photos().FindAsync("Lisbon", "PT");
        Assert.Equal(2, asked.Count);
    }

    [Fact]
    public async Task NoPhotoIsKeptForADay()
    {
        Assert.Null(await Photos().FindAsync("Atlantis", null));
        Assert.Null(await Photos().FindAsync("Atlantis", null));
        Assert.Single(asked);
        Assert.Equal("?name=Atlantis", asked[0].Query);

        clock.Advance(TimeSpan.FromDays(1) + TimeSpan.FromMinutes(1));
        await Photos().FindAsync("Atlantis", null);
        Assert.Equal(2, asked.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task AFailureIsNotKept(HttpStatusCode status)
    {
        answer = _ => new HttpResponseMessage(status);
        Assert.Null(await Photos().FindAsync("Lisbon", "PT"));
        Assert.Null(preferences.Get(ApiDestinationPhotos.Key("Lisbon", "PT")));

        answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(LisbonJson, Encoding.UTF8, "application/json") };
        Assert.NotNull(await Photos().FindAsync("Lisbon", "PT"));
    }

    [Fact]
    public async Task OfflineGivesNoPhoto()
    {
        var offline = new ApiDestinationPhotos(new HttpClient(new StubHttpHandler(_ => throw new HttpRequestException("offline")))
            { BaseAddress = new Uri("https://api.example/") }, preferences, clock);
        Assert.Null(await offline.FindAsync("Lisbon", "PT"));
        Assert.Null(preferences.Get(ApiDestinationPhotos.Key("Lisbon", "PT")));
    }

    [Theory]
    [InlineData("""{"photoUrl":"https://example.com/lisbon.jpg","credit":"Photo: Ana","sourceUrl":"https://en.wikipedia.org/x"}""")]
    [InlineData("""{"photoUrl":"http://upload.wikimedia.org/lisbon.jpg","credit":"Photo: Ana","sourceUrl":"https://en.wikipedia.org/x"}""")]
    [InlineData("""{"photoUrl":"https://upload.wikimedia.org/lisbon.jpg","credit":" ","sourceUrl":"https://en.wikipedia.org/x"}""")]
    public async Task OnlyAWikimediaPhotoWithItsCreditIsShown(string json)
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        Assert.Null(await Photos().FindAsync("Lisbon", "PT"));
    }

    [Fact]
    public async Task CardsGetTheirDestinationsPhotoAndKeepTheStockOneOtherwise()
    {
        var api = new StubTripsApi();
        api.Seed("Lisbon", 10);
        api.Seed("Atlantis", 20);
        api.Seed("Lisbon", 30);
        var launcher = new StubLauncher();
        var vm = new MyTripsViewModel(api, new StubSession { User = TestTokens.User, Token = "token" }, new StubNavigation(), new StubDialogs(),
            TripTestData.Clock(), photos: Photos(), launcher: launcher);

        await vm.LoadCommand.ExecuteAsync(null);
        await vm.PhotosLoad;

        var lisbon = vm.Trips.Where(t => t.Destination == "Lisbon").ToList();
        Assert.Equal(2, lisbon.Count);
        Assert.All(lisbon, card => Assert.True(card.HasPhoto));
        Assert.Equal("https://upload.wikimedia.org/lisbon.jpg", lisbon[0].PhotoUrl);
        Assert.Equal("Photo: Ana Silva, CC BY-SA 4.0", lisbon[0].PhotoCredit);
        // Two trips to Lisbon, one request.
        Assert.Equal(1, asked.Count(u => u.Query.Contains("Lisbon")));

        var atlantis = vm.Trips.Single(t => t.Destination == "Atlantis");
        Assert.False(atlantis.HasPhoto);
        Assert.Equal("", atlantis.PhotoCredit);
        Assert.Matches(@"^trip_photo_[1-4]\.jpg$", atlantis.PhotoFile);

        // The credit opens the photo's page, as its licence asks.
        await vm.OpenPhotoSourceCommand.ExecuteAsync(lisbon[0]);
        Assert.Equal(new Uri("https://en.wikipedia.org/wiki/File:Lisbon_skyline.jpg"), Assert.Single(launcher.Opened));
        await vm.OpenPhotoSourceCommand.ExecuteAsync(atlantis);
        Assert.Single(launcher.Opened);
    }

    [Fact]
    public async Task WithoutPhotosTheCardsKeepTheirStockPhotos()
    {
        var api = new StubTripsApi();
        api.Seed("Lisbon", 10);
        var vm = new MyTripsViewModel(api, new StubSession { User = TestTokens.User, Token = "token" }, new StubNavigation(), new StubDialogs(),
            TripTestData.Clock());
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.PhotosLoad;
        Assert.False(Assert.Single(vm.Trips).HasPhoto);
    }

    [Fact]
    public void ANewPhotoTellsTheCardToRedraw()
    {
        var card = new TripCardViewModel(TripTestData.Summary(1, "Lisbon", 5), TripTestData.Today);
        var changed = new List<string?>();
        card.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        card.Photo = new DestinationPhotoDto { PhotoUrl = "https://upload.wikimedia.org/l.jpg", Credit = "Photo: Ana", SourceUrl = "https://en.wikipedia.org/x" };
        Assert.Contains(nameof(TripCardViewModel.HasPhoto), changed);
        Assert.Contains(nameof(TripCardViewModel.PhotoUrl), changed);
        Assert.Contains(nameof(TripCardViewModel.PhotoCredit), changed);
    }
}
