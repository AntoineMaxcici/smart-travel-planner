namespace TravelPlanner.Api.Photos;

// Settings for the free stop photos from Wikipedia (WikipediaPhotoFinder). Nothing here is secret.
public sealed class StopPhotoOptions
{
    public const string SectionName = "StopPhotos";

    // Off means stops are planned without photos; cards then show no picture.
    public bool Enabled { get; set; } = true;

    // Wikimedia asks every client to name itself in its User-Agent.
    public string UserAgent { get; set; } = TravelPlanner.Core.Services.WikimediaPhotos.UserAgent;

    // Time limit for all photo lookups of one plan. Generation shares a 45-second deadline,
    // so stops still waiting when this runs out simply have no photo.
    public int LookupBudgetSeconds { get; set; } = 5;

    // How many Wikipedia searches run at the same time.
    public int MaxConcurrentLookups { get; set; } = 4;

    // A Wikipedia article further than this from the stop is a different place.
    public double MaxDistanceKm { get; set; } = 2;
}
