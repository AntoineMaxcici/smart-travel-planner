using TravelPlanner.Api.Photos;
using Microsoft.Extensions.Options;
using TravelPlanner.Api.Itineraries;

namespace TravelPlanner.Api.Places;

public static class PlacesServiceRegistration
{
    public static IServiceCollection AddPlacesEnrichment(this IServiceCollection services)
    {
        // A missing key is allowed: stops keep the AI's text and are still re-ordered.
        services.AddOptions<GooglePlacesOptions>().BindConfiguration(GooglePlacesOptions.SectionName)
            .Validate(o => o.RequestTimeoutSeconds is >= 1 and <= 30, "GooglePlaces:RequestTimeoutSeconds must be between 1 and 30.")
            .Validate(o => o.LookupBudgetSeconds is >= 1 and <= 15, "GooglePlaces:LookupBudgetSeconds must be between 1 and 15.")
            .Validate(o => o.MaxConcurrentLookups is >= 1 and <= 10, "GooglePlaces:MaxConcurrentLookups must be between 1 and 10.")
            .Validate(o => o.MaxDistanceFromSuggestionKm is > 0 and <= 500, "GooglePlaces:MaxDistanceFromSuggestionKm must be between 0 and 500.")
            .ValidateOnStart();
        services.AddHttpClient<IPlaceSearch, GooglePlaceSearch>((provider, client) =>
                client.Timeout = TimeSpan.FromSeconds(provider.GetRequiredService<IOptions<GooglePlacesOptions>>().Value.RequestTimeoutSeconds))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RedactLoggedHeaders(["X-Goog-Api-Key"]);
        services.AddSingleton<PlacesAccess>();
        services.AddHttpClient<IHotelSearch, GoogleHotelSearch>((provider, client) =>
                client.Timeout = TimeSpan.FromSeconds(provider.GetRequiredService<IOptions<GooglePlacesOptions>>().Value.RequestTimeoutSeconds))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RedactLoggedHeaders(["X-Goog-Api-Key"]);
        services.AddHttpClient<IStayAutocomplete, GoogleStayAutocomplete>((provider, client) =>
                client.Timeout = TimeSpan.FromSeconds(provider.GetRequiredService<IOptions<GooglePlacesOptions>>().Value.RequestTimeoutSeconds))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RedactLoggedHeaders(["X-Goog-Api-Key"]);
        services.AddMemoryCache();
        services.AddScoped<StaySuggestions>();
        services.AddScoped<StayPlaces>();
        services.AddScoped<StopLookup>();
        services.AddScoped<IPlacesEnricher, PlacesEnricher>();

        // Free stop photos from Wikipedia; nothing secret, and a failure only means no photo.
        services.AddOptions<StopPhotoOptions>().BindConfiguration(StopPhotoOptions.SectionName)
            .Validate(o => o.LookupBudgetSeconds is >= 1 and <= 15, "StopPhotos:LookupBudgetSeconds must be between 1 and 15.")
            .Validate(o => o.MaxConcurrentLookups is >= 1 and <= 10, "StopPhotos:MaxConcurrentLookups must be between 1 and 10.")
            .Validate(o => o.MaxDistanceKm is > 0 and <= 50, "StopPhotos:MaxDistanceKm must be between 0 and 50.")
            .Validate(o => o.PartialNameMaxDistanceMeters is > 0 and <= 2000,
                "StopPhotos:PartialNameMaxDistanceMeters must be between 0 and 2000.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.UserAgent), "StopPhotos:UserAgent is required by Wikimedia.")
            .ValidateOnStart();
        services.AddHttpClient<IStopPhotoFinder, WikipediaPhotoFinder>(client => client.Timeout = TimeSpan.FromSeconds(5))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        // The same Wikipedia lookup for a destination's photo on My Trips, kept per destination (DestinationPhotos).
        services.AddHttpClient<IDestinationPhotoFinder, WikipediaPhotoFinder>(client => client.Timeout = TimeSpan.FromSeconds(5))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddScoped<DestinationPhotos>();
        return services;
    }
}
