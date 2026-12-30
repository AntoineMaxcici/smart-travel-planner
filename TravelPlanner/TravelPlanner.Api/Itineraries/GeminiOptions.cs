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
    /// <summary>
    /// How long a fallback model may take. When the main model is busy, the fallback often never answers in time; giving
    /// up early leaves room in the 45 s generation deadline for one more try of the (usually fast) main model.
    /// </summary>
    public int FallbackTimeoutSeconds { get; set; } = 15;
    public int MaxOutputTokens { get; set; } = 32768;
    /// <summary>
    /// How much Gemini thinks before answering ("minimal", "low", "medium", "high"). Gemini 3.5 Flash defaults to
    /// medium, which made the fallback model take 30 s or more; "low" is enough for a structured plan. Empty sends none.
    /// </summary>
    public string ThinkingLevel { get; set; } = "low";
}
