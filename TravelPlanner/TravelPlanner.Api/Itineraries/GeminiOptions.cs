namespace TravelPlanner.Api.Itineraries;

public sealed class GeminiOptions
{
    public const string SectionName = "Gemini";
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "gemini-3.5-flash-lite";
    /// <summary>
    /// Tried once, in order, when <see cref="Model"/> answers that it is overloaded (503) or rate-limited (429).
    /// Google's busy errors are per model, so a sibling model usually still answers. Empty turns this off.
    /// </summary>
    public string[] FallbackModels { get; set; } = ["gemini-3.5-flash"];
    public int TimeoutSeconds { get; set; } = 90;
    public int MaxOutputTokens { get; set; } = 32768;
}
