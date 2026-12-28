using System.Collections.Concurrent;
using System.Globalization;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Maui.Controls;

/// <summary>
/// Turns a stop's photo address into an image the app downloads itself, naming the app as Wikimedia asks
/// (a plain image request without a User-Agent gets 403 Forbidden). Downloads are kept in memory, so
/// switching days or scrolling back doesn't fetch a photo again.
/// </summary>
public sealed class WikimediaImageConverter : IValueConverter
{
    private const int MaximumKept = 120;
    private static readonly HttpClient Http = CreateClient();
    private static readonly ConcurrentDictionary<string, Task<byte[]>> Downloads = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string address || !Uri.TryCreate(address, UriKind.Absolute, out var photo) || !WikimediaPhotos.IsAllowed(photo))
            return null;
        if (Downloads.Count > MaximumKept) Downloads.Clear();
        var download = Downloads.GetOrAdd(photo.AbsoluteUri, url => Http.GetByteArrayAsync(url));
        return ImageSource.FromStream(async _ =>
        {
            try { return new MemoryStream(await download); }
            catch (Exception)
            {
                // A failed download is tried again next time, and the card just shows no picture now.
                Downloads.TryRemove(photo.AbsoluteUri, out var _);
                return Stream.Null;
            }
        });
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", WikimediaPhotos.UserAgent);
        return client;
    }
}
