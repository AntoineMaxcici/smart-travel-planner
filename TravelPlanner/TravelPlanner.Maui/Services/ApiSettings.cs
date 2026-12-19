namespace TravelPlanner.Maui.Services;

public static class ApiSettings
{
    /// <summary>Change to true to run the app with FakeTripsApi's sample trips instead of calling the API.</summary>
    public const bool UseFakeTripsByDefault = false;

    /// <summary>True when the app should use sample trips: set TRAVELPLANNER_FAKE_TRIPS=1, or UseFakeTripsByDefault.</summary>
    public static bool UseFakeTrips =>
        UseFakeTripsByDefault || Environment.GetEnvironmentVariable("TRAVELPLANNER_FAKE_TRIPS") == "1";

    /// <summary>With sample trips: how many generations fail first (TRAVELPLANNER_FAKE_FAIL_GENERATIONS), to try Retry.</summary>
    public static int FakeFailedGenerations =>
        int.TryParse(Environment.GetEnvironmentVariable("TRAVELPLANNER_FAKE_FAIL_GENERATIONS"), out var count) ? Math.Max(0, count) : 0;

    /// <summary>The deployed API (Azure App Service, see the README). Every build uses it unless told otherwise.</summary>
    public const string DeployedApiUrl = "https://travelplanner-api-4ey9g.azurewebsites.net/";

    /// <summary>
    /// Change to true to run Debug builds against the API on this computer (http://localhost:5082, or
    /// http://10.0.2.2:5082 from the Android emulator) instead of the deployed one.
    /// </summary>
    public static readonly bool UseLocalApiInDebug = false;

    /// <summary>
    /// The API address: TRAVELPLANNER_API_URL if set, else the deployed API (or the local one in Debug when
    /// <see cref="UseLocalApiInDebug"/> is on). Release builds only accept HTTPS.
    /// </summary>
    public static Uri BaseAddress
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("TRAVELPLANNER_API_URL");
            var fallback = DeployedApiUrl;
#if DEBUG
            if (UseLocalApiInDebug)
                fallback = DeviceInfo.Platform == DevicePlatform.Android ? "http://10.0.2.2:5082/" : "http://localhost:5082/";
#endif
            var address = new Uri((string.IsNullOrWhiteSpace(configured) ? fallback : configured).TrimEnd('/') + "/", UriKind.Absolute);
            if (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp)
                throw new InvalidOperationException("The API address must use HTTP or HTTPS.");
#if !DEBUG
            if (address.Scheme != Uri.UriSchemeHttps)
                throw new InvalidOperationException("Release builds require an HTTPS API address.");
#endif
            return address;
        }
    }
}
