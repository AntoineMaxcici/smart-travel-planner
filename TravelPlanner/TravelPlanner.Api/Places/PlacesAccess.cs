namespace TravelPlanner.Api.Places;

/// <summary>Google refused the Places key (401 or 403): billing off, API not enabled or key restricted.</summary>
public sealed class PlacesAccessDeniedException() : Exception("Google Places refused the API key.");

/// <summary>
/// Remembers, for the whole API process, that Google refused the Places key, so later trips skip the lookups
/// instead of spending seconds of their generation deadline on requests that cannot succeed.
/// </summary>
public sealed class PlacesAccess(TimeProvider clock)
{
    // Long enough to save every trip in between from the wasted lookups, short enough that turning billing on
    // starts working again without restarting the API.
    public static readonly TimeSpan PauseAfterRefusal = TimeSpan.FromMinutes(15);

    private long refusedUntilTicks;

    public bool IsPaused => clock.GetUtcNow().UtcTicks < Interlocked.Read(ref refusedUntilTicks);

    /// <summary>Returns true the first time a refusal starts a pause, so it is logged once.</summary>
    public bool MarkRefused()
    {
        var wasPaused = IsPaused;
        Interlocked.Exchange(ref refusedUntilTicks, (clock.GetUtcNow() + PauseAfterRefusal).UtcTicks);
        return !wasPaused;
    }
}
