namespace TravelPlanner.Maui.Controls;

/// <summary>
/// The light/dark colour pairs from Colors.xaml for controls built in code, which can't use AppThemeBinding in markup.
/// </summary>
public static class ThemeColors
{
    /// <summary>A colour from the app's resources (Colors.xaml), or the fallback before they are loaded.</summary>
    public static Color Resource(string key, Color fallback) =>
        Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Color color ? color : fallback;

    public static bool IsDark => Application.Current?.RequestedTheme == AppTheme.Dark;

    /// <summary>The field outline: light grey, or the dark theme's line colour.</summary>
    public static Color Line => IsDark ? Resource("LineDark", Color.FromArgb("#2A3652")) : Color.FromArgb("#DEE2F0");

    /// <summary>A card's surface: white, or the dark theme's card colour.</summary>
    public static Color SurfaceDark => Resource("SurfaceDark", Color.FromArgb("#151E33"));
}
