using TravelPlanner.Core.Services;

namespace TravelPlanner.Maui.Services;

/// <summary>Opens links with MAUI's Launcher: Google Maps links open the Maps app when installed, else the browser.</summary>
public sealed class MauiUrlLauncher : IUrlLauncher
{
    public async Task<bool> OpenAsync(Uri uri)
    {
        try
        {
            return await MainThread.InvokeOnMainThreadAsync(() => Launcher.Default.OpenAsync(uri));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"Could not open {uri}: {ex.Message}");
            return false;
        }
    }
}
