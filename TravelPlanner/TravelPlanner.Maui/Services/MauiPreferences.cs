using TravelPlanner.Core.Services;

namespace TravelPlanner.Maui.Services;

/// <summary>Small settings kept on this device with MAUI's Preferences.</summary>
public sealed class MauiPreferences : IAppPreferences
{
    public string? Get(string key) => Preferences.Default.Get<string?>(key, null);

    public void Set(string key, string? value)
    {
        if (value is null) Preferences.Default.Remove(key);
        else Preferences.Default.Set(key, value);
    }
}