namespace TravelPlanner.Api.Auth;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";
    public string Issuer { get; set; } = "";
    public string Audience { get; set; } = "";
    public string SigningKey { get; set; } = "";
    public int ExpiryMinutes { get; set; } = 60;
    // How long a device stays signed in without being used. Each refresh starts a new period.
    public int RefreshDays { get; set; } = 30;
}
