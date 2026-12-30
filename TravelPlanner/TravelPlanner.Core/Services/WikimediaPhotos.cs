namespace TravelPlanner.Core.Services;

/// <summary>
/// Where stop photos may come from: Wikimedia's own image servers, over https. Wikipedia's API gives
/// thumbnails on thumb.wikimedia.org (since 2026) or upload.wikimedia.org (before). Wikimedia refuses
/// image downloads from clients that don't name themselves, so the app sends <see cref="UserAgent"/>.
/// </summary>
public static class WikimediaPhotos
{
    // Wikimedia asks for a way to reach the app's maker; clients without one are refused (429) much sooner.
    public const string UserAgent = "TravelPlanner/1.0 (Triply travel planner app; https://github.com/AntoineMaxcici/smart-travel-planner)";

    private static readonly string[] Hosts = ["upload.wikimedia.org", "thumb.wikimedia.org"];

    public static bool IsAllowed(Uri? photo) =>
        photo is { IsAbsoluteUri: true } && photo.Scheme == Uri.UriSchemeHttps
        && Hosts.Contains(photo.Host, StringComparer.OrdinalIgnoreCase);
}
