namespace TravelPlanner.Api.Itineraries;

/// <summary>
/// A second AI, asked only when every Gemini model is busy or rate-limited. Any OpenAI-compatible chat API works;
/// the default is Groq, which has a free plan (no card). Off until <see cref="ApiKey"/> is set (user-secrets or
/// the BackupAi__ApiKey environment variable).
/// </summary>
public sealed class BackupAiOptions
{
    public const string SectionName = "BackupAi";
    public string ApiKey { get; set; } = "";
    public string BaseUrl { get; set; } = "https://api.groq.com/openai/v1/";
    public string Model { get; set; } = "openai/gpt-oss-120b";
    public int TimeoutSeconds { get; set; } = 40;
    public int MaxOutputTokens { get; set; } = 5000;
    /// <summary>For reasoning models such as gpt-oss ("low", "medium", "high"). Empty sends none (for other models).</summary>
    public string ReasoningEffort { get; set; } = "low";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey) && !ApiKey.Any(char.IsControl);
}
