using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Api.Photos;

/// <summary>Finds a photo for the stops of a new plan. Each stop is looked up once; copies keep what it found.</summary>
public interface IStopPhotoFinder
{
    Task FillAsync(IReadOnlyList<ItineraryStop> stops, string destination, CancellationToken cancellationToken = default);
}

/// <summary>A free photo of a destination itself (Lisbon, Paris), for the trip's card on My Trips.</summary>
public interface IDestinationPhotoFinder
{
    /// <returns>Null when Wikipedia has no article that is clearly the place, or no freely licensed lead image.</returns>
    Task<DestinationPhotoDto?> FindAsync(string destination, CancellationToken cancellationToken = default);
}

/// <summary>
/// Free photos from Wikipedia: the lead image of the article about the stop, when that article is clearly the
/// same place: its title is the stop's whole name, or part of it with the article right next to the stop. Anything
/// less gets no photo, because no photo is better than a wrong one. Only freely licensed images are used,
/// and each keeps its author and licence for the credit the card shows. Landmarks and museums usually have one;
/// most restaurants and shops have none and keep a card without a picture.
/// Wikipedia's results are kept on the stop, so a plan is never looked up twice. A failure just means no photo.
/// </summary>
public sealed partial class WikipediaPhotoFinder(HttpClient http, IOptions<StopPhotoOptions> options, TimeProvider clock,
    ILogger<WikipediaPhotoFinder> logger) : IStopPhotoFinder, IDestinationPhotoFinder
{
    private const string Api = "https://en.wikipedia.org/w/api.php";
    private const int ThumbnailWidth = 640;

    public async Task FillAsync(IReadOnlyList<ItineraryStop> stops, string destination, CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        var waiting = stops.Where(s => s.PhotoCheckedAtUtc is null).ToList();
        if (!settings.Enabled || waiting.Count == 0) return;

        using var timer = new CancellationTokenSource(TimeSpan.FromSeconds(settings.LookupBudgetSeconds), clock);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(timer.Token, cancellationToken);
        using var gate = new SemaphoreSlim(settings.MaxConcurrentLookups);
        var found = new Dictionary<ItineraryStop, WikiPage>();
        var checkedStops = new List<ItineraryStop>();

        async Task FindAsync(ItineraryStop stop)
        {
            try
            {
                await gate.WaitAsync(budget.Token);
                try
                {
                    var pages = await SearchAsync($"{stop.DisplayName} {destination}", budget.Token);
                    lock (found)
                    {
                        if (PickPage(stop, destination, pages, settings.MaxDistanceKm, settings.PartialNameMaxDistanceMeters) is { } page)
                            found[stop] = page;
                        checkedStops.Add(stop);
                    }
                }
                finally { gate.Release(); }
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException
                                       && !cancellationToken.IsCancellationRequested)
            {
                // No photo this time; the stop stays unchecked so a later plan can try again.
                logger.LogDebug(ex, "Photo lookup failed for a stop.");
            }
        }

        // The same place twice in a plan (a stop kept on another day) is looked up once.
        await Task.WhenAll(waiting.Select(FindAsync));

        var credits = new Dictionary<string, string>();
        var creditsFailed = false;
        if (found.Count > 0)
        {
            try { credits = await CreditsAsync(found.Values.Select(p => p.ImageName).Distinct().ToList(), budget.Token); }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException
                                       && !cancellationToken.IsCancellationRequested)
            {
                creditsFailed = true;
                logger.LogDebug(ex, "Photo credits could not be read.");
            }
        }

        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var stop in checkedStops)
        {
            // A photo was found but its credit couldn't be read this time (Wikipedia busy): try again on a later plan,
            // instead of marking the stop as having no photo for good.
            if (creditsFailed && found.ContainsKey(stop)) continue;
            // A licence-bound photo is only shown with its credit, so a photo whose credit could not be read is left out.
            if (found.TryGetValue(stop, out var page) && credits.TryGetValue(Normalize(page.ImageName), out var credit))
            {
                stop.PhotoUrl = page.ThumbnailUrl;
                stop.PhotoCredit = credit;
                stop.PhotoSourceUrl = "https://en.wikipedia.org/wiki/File:" + Uri.EscapeDataString(page.ImageName.Replace(' ', '_'));
            }
            stop.PhotoCheckedAtUtc = now;
        }
        logger.LogInformation("Stop photos found for {Found} of {Total} stops.", checkedStops.Count(s => s.PhotoUrl is not null), waiting.Count);
    }

    /// <summary>
    /// The lead image of the article about the destination: the first search result named like it ("Lisbon", or
    /// "Paris, Texas" for that Paris). Same licence and credit rules as the stop photos: without a readable credit, no photo.
    /// </summary>
    public async Task<DestinationPhotoDto?> FindAsync(string destination, CancellationToken cancellationToken = default)
    {
        if (!options.Value.Enabled || string.IsNullOrWhiteSpace(destination)) return null;
        var pages = await SearchAsync(destination.Trim(), cancellationToken);
        if (PickDestinationPage(destination, pages) is not { } page) return null;
        var credits = await CreditsAsync([page.ImageName], cancellationToken);
        if (!credits.TryGetValue(Normalize(page.ImageName), out var credit)) return null;
        return new DestinationPhotoDto
        {
            PhotoUrl = page.ThumbnailUrl, Credit = credit,
            SourceUrl = "https://en.wikipedia.org/wiki/File:" + Uri.EscapeDataString(page.ImageName.Replace(' ', '_'))
        };
    }

    /// <summary>
    /// The result that is the destination: its title (without a bracketed note, "Paris (France)") has the same words as
    /// the destination, or as its first part ("Lisbon" for "Lisbon, Portugal"). A district or a landmark is never picked.
    /// </summary>
    public static WikiPage? PickDestinationPage(string destination, IEnumerable<WikiPage> pages)
    {
        var whole = Words(destination);
        var first = Words(destination.Split(',')[0]);
        if (whole.Count == 0) return null;
        return pages.FirstOrDefault(page =>
        {
            var title = Words(ParenthesesPattern().Replace(page.Title, " "));
            return title.SetEquals(whole) || title.SetEquals(first);
        });
    }

    public sealed record WikiPage(string Title, string ThumbnailUrl, string ImageName, double? Latitude, double? Longitude);

    /// <summary>
    /// The result that is clearly the stop, or null. First choice: an article named like the stop's whole name (or its
    /// Google Places name) that is not a same-named place more than <paramref name="maxDistanceKm"/> away. Otherwise an
    /// article whose title is part of the name ("Louvre" for "Louvre Museum"), only when it is within
    /// <paramref name="partialNameMaxMeters"/> of the stop: a district or a city ("Belém" for "Pastéis de Belém") has
    /// its coordinates at its centre, so it never passes. Nearby articles about something else never match.
    /// </summary>
    public static WikiPage? PickPage(ItineraryStop stop, string destination, IEnumerable<WikiPage> pages, double maxDistanceKm,
        double partialNameMaxMeters = StopPhotoOptions.DefaultPartialNameMaxDistanceMeters)
    {
        var results = pages.ToList();
        var names = new[] { stop.DisplayName, stop.Place?.Name }
            .Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name!).Distinct().ToList();

        double? Km(WikiPage page) =>
            stop.DisplayLatitude is { } stopLat && stop.DisplayLongitude is { } stopLng && page.Latitude is { } lat && page.Longitude is { } lng
                ? DistanceKm(stopLat, stopLng, lat, lng) : null;

        foreach (var page in results)
            if (names.Any(name => IsNamedLike(page.Title, name, destination)) && (Km(page) is not { } km || km <= maxDistanceKm))
                return page;
        foreach (var page in results)
            if (Km(page) is { } km && km * 1000 <= partialNameMaxMeters && names.Any(name => IsPartOfName(page.Title, name, destination)))
                return page;
        return null;
    }

    // "Louvre" is part of "Louvre Museum": every word of the title, apart from the city's, is in the stop's name.
    public static bool IsPartOfName(string title, string stopName, string destination)
    {
        var placeWords = Words(destination);
        var titleWords = Words(ParenthesesPattern().Replace(title, " ")).Except(placeWords).ToHashSet();
        return titleWords.Count > 0 && titleWords.IsSubsetOf(Words(stopName));
    }

    // "Corniche Beirut" is named like "Beirut Corniche"; "National Museum of Beirut" like "National Museum".
    // A one-word stop name ("Museum") must match the title exactly, so generic words never pick an article.
    public static bool IsNamedLike(string title, string stopName, string destination)
    {
        var titleWords = Words(ParenthesesPattern().Replace(title, " "));
        var stopWords = Words(stopName);
        if (titleWords.Count == 0 || stopWords.Count == 0) return false;
        if (titleWords.SetEquals(stopWords)) return true;
        var placeWords = Words(destination);
        var significant = stopWords.Except(placeWords).ToHashSet();
        if (significant.Count < 2 && stopWords.Count < 2) return false;
        return stopWords.IsSubsetOf(titleWords.Union(placeWords))
               || (titleWords.IsSubsetOf(stopWords.Union(placeWords)) && titleWords.Except(placeWords).Count() >= 2);
    }

    private async Task<IReadOnlyList<WikiPage>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        var url = $"{Api}?action=query&format=json&formatversion=2&redirects=1&generator=search&gsrnamespace=0&gsrlimit=3" +
                  $"&gsrsearch={Uri.EscapeDataString(query)}&prop=pageimages|coordinates&piprop=thumbnail|name" +
                  $"&pithumbsize={ThumbnailWidth}&pilicense=free";
        using var document = await GetJsonAsync(url, cancellationToken);
        if (!document.RootElement.TryGetProperty("query", out var result) || !result.TryGetProperty("pages", out var pages))
            return [];
        return pages.EnumerateArray()
            .OrderBy(p => p.TryGetProperty("index", out var index) ? index.GetInt32() : int.MaxValue)
            .Select(ReadPage).OfType<WikiPage>().ToList();
    }

    private static WikiPage? ReadPage(JsonElement page)
    {
        if (!page.TryGetProperty("thumbnail", out var thumbnail) || !thumbnail.TryGetProperty("source", out var source)
            || !page.TryGetProperty("pageimage", out var image) || !page.TryGetProperty("title", out var title))
            return null;
        // Only Wikimedia's own image server, over https.
        if (!Uri.TryCreate(source.GetString(), UriKind.Absolute, out var uri) || !WikimediaPhotos.IsAllowed(uri)
            || uri.AbsoluteUri.Length > 500)
            return null;
        double? lat = null, lng = null;
        if (page.TryGetProperty("coordinates", out var coordinates) && coordinates.GetArrayLength() > 0)
        {
            lat = coordinates[0].GetProperty("lat").GetDouble();
            lng = coordinates[0].GetProperty("lon").GetDouble();
        }
        return new(title.GetString()!, uri.AbsoluteUri, image.GetString()!, lat, lng);
    }

    // "Photo: Jane Doe, CC BY-SA 4.0", keyed by the image's name with spaces.
    private async Task<Dictionary<string, string>> CreditsAsync(IReadOnlyList<string> imageNames, CancellationToken cancellationToken)
    {
        var credits = new Dictionary<string, string>();
        foreach (var chunk in imageNames.Chunk(40))
        {
            var titles = string.Join('|', chunk.Select(n => "File:" + n));
            var url = $"{Api}?action=query&format=json&formatversion=2&prop=imageinfo&iiprop=extmetadata" +
                      $"&iiextmetadatafilter=Artist|LicenseShortName&titles={Uri.EscapeDataString(titles)}";
            using var document = await GetJsonAsync(url, cancellationToken);
            if (!document.RootElement.TryGetProperty("query", out var result) || !result.TryGetProperty("pages", out var pages))
                continue;
            foreach (var page in pages.EnumerateArray())
            {
                if (!page.TryGetProperty("title", out var title) || !page.TryGetProperty("imageinfo", out var info)
                    || info.GetArrayLength() == 0 || !info[0].TryGetProperty("extmetadata", out var meta))
                    continue;
                var licence = Text(meta, "LicenseShortName");
                if (licence is null) continue;
                // "Benh LIEU SONG (Flickr)", "Elie plus (talk)": the part in brackets is a link label, not the name.
                var artist = Text(meta, "Artist") is { } name ? TrailingParenthesesPattern().Replace(name, "").Trim() : null;
                if (artist?.Length == 0) artist = null;
                var credit = artist is null ? $"Photo: Wikimedia Commons, {licence}" : $"Photo: {artist}, {licence}";
                credits[Normalize(title.GetString()!["File:".Length..])] = credit.Length <= 300 ? credit : credit[..297] + "...";
            }
        }
        return credits;
    }

    private static string? Text(JsonElement meta, string name)
    {
        if (!meta.TryGetProperty(name, out var field) || !field.TryGetProperty("value", out var value)) return null;
        var text = WebUtility.HtmlDecode(TagPattern().Replace(value.GetString() ?? "", " "));
        text = SpacePattern().Replace(text, " ").Trim();
        if (text.Length == 0) return null;
        return text.Length <= 120 ? text : text[..117] + "...";
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken cancellationToken)
    {
        HttpRequestMessage Request()
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", options.Value.UserAgent);
            return request;
        }
        using var first = Request();
        var response = await http.SendAsync(first, cancellationToken);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            // Wikipedia asks to slow down: wait a moment (as long as it says, up to 2 s) and try once more.
            var wait = response.Headers.RetryAfter?.Delta is { } delta && delta <= TimeSpan.FromSeconds(2) ? delta : TimeSpan.FromMilliseconds(800);
            response.Dispose();
            await Task.Delay(wait, clock, cancellationToken);
            using var again = Request();
            response = await http.SendAsync(again, cancellationToken);
        }
        using var answer = response;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    private static string Normalize(string imageName) => imageName.Replace('_', ' ').Trim();

    private static HashSet<string> Words(string text)
    {
        var plain = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            plain.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }
        return plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w is not ("the" or "of" or "and" or "de" or "la" or "le" or "el" or "al")).ToHashSet();
    }

    private static double DistanceKm(double lat1, double lng1, double lat2, double lng2)
    {
        const double earthKm = 6371;
        double Rad(double degrees) => degrees * Math.PI / 180;
        var dLat = Rad(lat2 - lat1);
        var dLng = Rad(lng2 - lng1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
        return earthKm * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    [GeneratedRegex(@"\(.*?\)")]
    private static partial Regex ParenthesesPattern();
    [GeneratedRegex(@"\s*\([^()]*\)\s*$")]
    private static partial Regex TrailingParenthesesPattern();
    [GeneratedRegex("<.*?>", RegexOptions.Singleline)]
    private static partial Regex TagPattern();
    [GeneratedRegex(@"\s+")]
    private static partial Regex SpacePattern();
}

/// <summary>Used when photos are switched off, and by tests.</summary>
public sealed class NoStopPhotos : IStopPhotoFinder, IDestinationPhotoFinder
{
    public Task FillAsync(IReadOnlyList<ItineraryStop> stops, string destination, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task<DestinationPhotoDto?> FindAsync(string destination, CancellationToken cancellationToken = default) =>
        Task.FromResult<DestinationPhotoDto?>(null);
}
