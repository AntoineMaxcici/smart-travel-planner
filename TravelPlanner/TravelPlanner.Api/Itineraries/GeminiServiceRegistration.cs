using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Api.Itineraries;

public static class GeminiServiceRegistration
{
    public static IServiceCollection AddGeminiItineraryGeneration(this IServiceCollection services)
    {
        // A missing key disables generation without preventing login or other API features from starting.
        services.AddOptions<GeminiOptions>().BindConfiguration(GeminiOptions.SectionName)
            .Validate(options => Regex.IsMatch(options.Model ?? "", "^gemini-[a-z0-9.-]{1,90}$"), "Gemini:Model must be a Gemini model ID.")
            .Validate(options => options.TimeoutSeconds is >= 5 and <= 120, "Gemini:TimeoutSeconds must be between 5 and 120.")
            .Validate(options => options.FallbackTimeoutSeconds is >= 1 and <= 120, "Gemini:FallbackTimeoutSeconds must be between 1 and 120.")
            .Validate(options => string.IsNullOrWhiteSpace(options.ThinkingLevel) || options.ThinkingLevel.Trim() is "minimal" or "low" or "medium" or "high",
                "Gemini:ThinkingLevel must be minimal, low, medium, high or empty.")
            .Validate(options => options.MaxOutputTokens is >= 1024 and <= 65536, "Gemini:MaxOutputTokens must be between 1024 and 65536.")
            .ValidateOnStart();
        services.AddOptions<BackupAiOptions>().BindConfiguration(BackupAiOptions.SectionName)
            .Validate(options => Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps,
                "BackupAi:BaseUrl must be an https address.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.Model), "BackupAi:Model is required.")
            .Validate(options => options.TimeoutSeconds is >= 5 and <= 120, "BackupAi:TimeoutSeconds must be between 5 and 120.")
            .Validate(options => options.MaxOutputTokens is >= 1024 and <= 65536, "BackupAi:MaxOutputTokens must be between 1024 and 65536.")
            .ValidateOnStart();
        services.AddHttpClient<IItineraryGenerator, GeminiItineraryGenerator>((provider, client) =>
            client.Timeout = TimeSpan.FromSeconds(provider.GetRequiredService<IOptions<GeminiOptions>>().Value.TimeoutSeconds))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RedactLoggedHeaders(["x-goog-api-key", "Authorization"]);
        services.AddMemoryCache();
        services.AddHttpClient<TravelHelpService>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RedactLoggedHeaders(["x-goog-api-key"]);
        return services;
    }
}
