using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Core.Services;

/// <summary>The photo on a trip's card in My Trips: a free photo of the destination, with its credit.</summary>
public interface IDestinationPhotos
{
    /// <returns>Null when there is none or it can't be fetched: the card keeps its stock picture.</returns>
    Task<DestinationPhotoDto?> FindAsync(string destination, string? countryCode, CancellationToken cancellationToken = default);
}

/// <summary>
/// GET /api/photos/destination through the signed-in client, kept on the device: a photo for 30 days, "no photo" for a
/// day, so opening My Trips again shows the photos straight away and doesn't ask the server. A failure isn't kept.
/// Several cards for the same destination share one request.
/// </summary>
public sealed class ApiDestinationPhotos(HttpClient client, IAppPreferences preferences, TimeProvider clock) : IDestinationPhotos
{
    public static readonly TimeSpan KeepFound = TimeSpan.FromDays(30);
    public static readonly TimeSpan KeepNone = TimeSpan.FromDays(1);
    private readonly ConcurrentDictionary<string, Task<DestinationPhotoDto?>> running = new();

    private sealed record Saved(string? PhotoUrl, string? Credit, string? SourceUrl, DateTimeOffset SavedAt);

    public static string Key(string destination, string? countryCode) =>
        "destination_photo_" + string.Join(' ', destination.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant()
        + "|" + (countryCode ?? "").Trim().ToUpperInvariant();

    public Task<DestinationPhotoDto?> FindAsync(string destination, string? countryCode, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(destination)) return Task.FromResult<DestinationPhotoDto?>(null);
        var key = Key(destination, countryCode);
        if (Read(key) is { } saved) return Task.FromResult(saved.Photo);
        var search = running.GetOrAdd(key, _ => FetchAsync(key, destination.Trim(), countryCode, cancellationToken));
        return search;
    }

    private async Task<DestinationPhotoDto?> FetchAsync(string key, string destination, string? countryCode, CancellationToken cancellationToken)
    {
        try
        {
            var url = "api/photos/destination?name=" + Uri.EscapeDataString(destination)
                      + (string.IsNullOrWhiteSpace(countryCode) ? "" : "&country=" + Uri.EscapeDataString(countryCode.Trim()));
            using var response = await client.GetAsync(url, cancellationToken);
            DestinationPhotoDto? photo = null;
            if (response.StatusCode == HttpStatusCode.NoContent) { }
            else if (response.IsSuccessStatusCode) photo = Usable(await response.Content.ReadFromJsonAsync<DestinationPhotoDto>(cancellationToken));
            // Signed out, rate limited, an older server without photos: no photo now, and nothing kept.
            else return null;
            Save(key, photo);
            return photo;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException or UnauthorizedSessionException
                                       || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally { running.TryRemove(key, out _); }
    }

    // What the device kept, while it's fresh: (Photo: null) means "no photo"; null means ask.
    private (DestinationPhotoDto? Photo, bool Fresh)? Read(string key)
    {
        if (preferences.Get(key) is not { Length: > 0 } json) return null;
        try
        {
            var saved = JsonSerializer.Deserialize<Saved>(json);
            if (saved is null) return null;
            var photo = saved.PhotoUrl is null ? null : Usable(new DestinationPhotoDto
                { PhotoUrl = saved.PhotoUrl, Credit = saved.Credit ?? "", SourceUrl = saved.SourceUrl ?? "" });
            var age = clock.GetUtcNow() - saved.SavedAt;
            if (age < TimeSpan.Zero || age > (photo is null ? KeepNone : KeepFound)) return null;
            return (photo, true);
        }
        catch (JsonException) { return null; }
    }

    private void Save(string key, DestinationPhotoDto? photo) =>
        preferences.Set(key, JsonSerializer.Serialize(new Saved(photo?.PhotoUrl, photo?.Credit, photo?.SourceUrl, clock.GetUtcNow())));

    // Only a Wikimedia photo, over https, and only with the credit its licence asks for.
    private static DestinationPhotoDto? Usable(DestinationPhotoDto? photo) =>
        photo is not null && Uri.TryCreate(photo.PhotoUrl, UriKind.Absolute, out var uri) && WikimediaPhotos.IsAllowed(uri)
        && !string.IsNullOrWhiteSpace(photo.Credit)
            ? photo : null;
}
