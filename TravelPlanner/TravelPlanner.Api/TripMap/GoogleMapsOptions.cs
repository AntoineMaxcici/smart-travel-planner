namespace TravelPlanner.Api.TripMap;

/// <summary>Settings for the trip map page (see TRIPS_UI.md).</summary>
public sealed class GoogleMapsOptions
{
    public const string SectionName = "GoogleMaps";

    /// <summary>
    /// A Maps JavaScript API key. Browsers can read it, so it must be a separate key from GooglePlaces:ApiKey, restricted
    /// to the Maps JavaScript API and to this API's own address. Empty means the page says the map isn't set up.
    /// </summary>
    public string BrowserKey { get; set; } = "";
}
