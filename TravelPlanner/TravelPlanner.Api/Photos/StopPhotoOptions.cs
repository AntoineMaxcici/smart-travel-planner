namespace TravelPlanner.Api.Photos;

// Settings for the free stop photos from Wikipedia (WikipediaPhotoFinder). Nothing here is secret.
public sealed class StopPhotoOptions
{
    public const string SectionName = "StopPhotos";

    // Off means stops are planned without photos; cards then show no picture.
    public bool Enabled { get; set; } = true;

    // Wikimedia asks every client to name itself in its User-Agent.
    public string UserAgent { get; set; } = TravelPlanner.Core.Services.WikimediaPhotos.UserAgent;

    // Time limit for all photo lookups of one plan (planning runs in the background, so there is time).
    // Stops still waiting when this runs out simply have no photo yet, and are tried again on a later plan.
    public int LookupBudgetSeconds { get; set; } = 12;

    // How many Wikipedia searches run at the same time. Bursts made Wikipedia answer 429 (too many requests), so one.
    public int MaxConcurrentLookups { get; set; } = 1;

    // An article named like the whole stop but further than this away is a same-named place elsewhere.
    public double MaxDistanceKm { get; set; } = 2;

    public const double DefaultPartialNameMaxDistanceMeters = 300;

    // An article whose title is only part of the stop's name ("Louvre" for "Louvre Museum") must be this close: a
    // landmark's article sits on the landmark, while a district's sits at its centre ("Belém" is about 1 km from
    // "Pastéis de Belém", and its picture is the Belém Tower).
    public double PartialNameMaxDistanceMeters { get; set; } = DefaultPartialNameMaxDistanceMeters;
}
