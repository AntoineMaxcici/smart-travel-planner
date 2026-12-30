using TravelPlanner.Core.Services;

namespace TravelPlanner.Maui.Services;

/// <summary>Settings > Appearance: System, Light or Dark for every page at once (AppThemeBinding follows it).</summary>
public sealed class MauiAppearanceService : IAppearanceService
{
    public void Apply(AppAppearance appearance)
    {
        if (Application.Current is not { } app) return;
        var theme = ToTheme(appearance);
        if (MainThread.IsMainThread) app.UserAppTheme = theme;
        else MainThread.BeginInvokeOnMainThread(() => app.UserAppTheme = theme);
    }

    public static AppTheme ToTheme(AppAppearance appearance) => appearance switch
    {
        AppAppearance.Light => AppTheme.Light,
        AppAppearance.Dark => AppTheme.Dark,
        _ => AppTheme.Unspecified
    };
}
