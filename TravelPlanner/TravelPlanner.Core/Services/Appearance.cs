namespace TravelPlanner.Core.Services;

/// <summary>The app's colours: following the device (the default), or always light, or always dark.</summary>
public enum AppAppearance { System, Light, Dark }

/// <summary>Switches the app's colours (MAUI: Application.UserAppTheme), right away and for every page.</summary>
public interface IAppearanceService
{
    void Apply(AppAppearance appearance);
}

/// <summary>The Appearance setting, kept on this device.</summary>
public static class AppearanceSettings
{
    public const string Key = "appearance";

    /// <summary>What was chosen on this device; System when nothing (or something unknown) was saved.</summary>
    public static AppAppearance ReadAppearance(this IAppPreferences preferences) =>
        Enum.TryParse<AppAppearance>(preferences.Get(Key), ignoreCase: false, out var appearance) && Enum.IsDefined(appearance)
            ? appearance : AppAppearance.System;

    /// <summary>Saves the choice; System, the default, is saved as nothing.</summary>
    public static void SaveAppearance(this IAppPreferences preferences, AppAppearance appearance) =>
        preferences.Set(Key, appearance == AppAppearance.System ? null : appearance.ToString());
}
