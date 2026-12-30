using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TravelPlanner.Api.Places;

namespace TravelPlanner.Api.Tests;

public sealed class GoogleStayAutocompleteTests
{
    private const string TestKey = "fake-places-key-for-tests-only";

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
            return await send(request);
        }
    }

    private static (GoogleStayAutocomplete Search, Handler Handler) Create(Func<HttpRequestMessage, Task<HttpResponseMessage>> send, string key = TestKey)
    {
        var handler = new Handler(send);
        return (new GoogleStayAutocomplete(new HttpClient(handler), Options.Create(new GooglePlacesOptions { ApiKey = key })), handler);
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private const string Avenida = """
        {"suggestions":[
          {"placePrediction":{"placeId":"ChIJAvenida","text":{"text":"Avenida Palace, Rua 1º de Dezembro 123, Lisbon, Portugal"},
            "structuredFormat":{"mainText":{"text":"Avenida Palace"},"secondaryText":{"text":"Rua 1º de Dezembro 123, Lisbon, Portugal"}}}},
          {"placePrediction":{"placeId":"ChIJLiberdade","text":{"text":"Avenida da Liberdade Hotel"}}},
          {"queryPrediction":{"text":{"text":"avenida hotels"}}},
          {"placePrediction":{"placeId":"ChIJAvenida","structuredFormat":{"mainText":{"text":"Avenida Palace"}}}},
          {"placePrediction":{"placeId":"","structuredFormat":{"mainText":{"text":"No id"}}}},
          {"placePrediction":{"placeId":"ChIJBlank","structuredFormat":{"mainText":{"text":"  "}}}}
        ]}
        """;

    [Fact]
    public async Task SendsALodgingAutocompleteWithKeyFieldMaskAndLocationBias()
    {
        var (search, handler) = Create(_ => Task.FromResult(Json(Avenida)));

        await search.SuggestAsync("Avenida", 38.7223, -9.1393, 30_000);

        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(GoogleStayAutocomplete.Endpoint, request.RequestUri!.ToString());
        Assert.Equal(TestKey, request.Headers.GetValues("X-Goog-Api-Key").Single());
        Assert.Equal(GoogleStayAutocomplete.FieldMask, request.Headers.GetValues("X-Goog-FieldMask").Single());
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        Assert.Equal("Avenida", root.GetProperty("input").GetString());
        Assert.Equal(["lodging"], root.GetProperty("includedPrimaryTypes").EnumerateArray().Select(t => t.GetString()));
        Assert.Equal("en", root.GetProperty("languageCode").GetString());
        var circle = root.GetProperty("locationBias").GetProperty("circle");
        Assert.Equal(38.7223, circle.GetProperty("center").GetProperty("latitude").GetDouble());
        Assert.Equal(-9.1393, circle.GetProperty("center").GetProperty("longitude").GetDouble());
        Assert.Equal(30_000, circle.GetProperty("radius").GetDouble());
    }

    [Fact]
    public async Task ReadsNameAndAddressAndDropsUnusablePredictions()
    {
        var (search, _) = Create(_ => Task.FromResult(Json(Avenida)));

        var found = await search.SuggestAsync("Avenida", 38.7, -9.1, 30_000);

        Assert.Equal(
        [
            new StayPrediction("ChIJAvenida", "Avenida Palace", "Rua 1º de Dezembro 123, Lisbon, Portugal"),
            // No structured format: the whole line is the name.
            new StayPrediction("ChIJLiberdade", "Avenida da Liberdade Hotel", null)
        ], found);
    }

    [Fact]
    public async Task OmitsTheLocationBiasWithoutAPoint()
    {
        var (search, handler) = Create(_ => Task.FromResult(Json(Avenida)));
        await search.SuggestAsync("Avenida", null, null, 30_000);
        using var json = JsonDocument.Parse(Assert.Single(handler.Requests).Body);
        Assert.False(json.RootElement.TryGetProperty("locationBias", out _));
    }

    [Fact]
    public async Task KeepsAtMostFive()
    {
        var many = "{\"suggestions\":[" + string.Join(',', Enumerable.Range(1, 8).Select(i =>
            "{\"placePrediction\":{\"placeId\":\"id" + i + "\",\"structuredFormat\":{\"mainText\":{\"text\":\"Hotel " + i + "\"}}}}")) + "]}";
        var (search, _) = Create(_ => Task.FromResult(Json(many)));
        var found = await search.SuggestAsync("Hotel", null, null, 30_000);
        Assert.Equal(["id1", "id2", "id3", "id4", "id5"], found.Select(p => p.PlaceId));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"suggestions":[]}""")]
    [InlineData("not json")]
    public async Task ReturnsNothingForEmptyOrBrokenAnswers(string body)
    {
        var (search, _) = Create(_ => Task.FromResult(Json(body)));
        Assert.Empty(await search.SuggestAsync("Avenida", null, null, 30_000));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task ReturnsNothingForProviderErrors(HttpStatusCode status)
    {
        var (search, _) = Create(_ => Task.FromResult(Json("""{"error":{"message":"private"}}""", status)));
        Assert.Empty(await search.SuggestAsync("Avenida", null, null, 30_000));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task RefusedKeyThrowsSoTheCallerCanPause(HttpStatusCode status)
    {
        var (search, _) = Create(_ => Task.FromResult(Json("""{"error":{"message":"private"}}""", status)));
        await Assert.ThrowsAsync<PlacesAccessDeniedException>(() => search.SuggestAsync("Avenida", null, null, 30_000));
    }

    [Fact]
    public async Task DoesNotCallGoogleWithoutAKey()
    {
        var (search, handler) = Create(_ => Task.FromResult(Json(Avenida)), key: "");
        Assert.False(search.IsConfigured);
        Assert.Empty(await search.SuggestAsync("Avenida", null, null, 30_000));
        Assert.Empty(handler.Requests);
    }
}
