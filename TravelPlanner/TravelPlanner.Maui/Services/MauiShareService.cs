using TravelPlanner.Core.Services;

namespace TravelPlanner.Maui.Services;

/// <summary>Opens the system share sheet (Android) or Share window (Windows) with MAUI's Share API.</summary>
public sealed class MauiShareService : IShareService
{
    public async Task<bool> ShareTextAsync(string title, string text)
    {
        try
        {
            await MainThread.InvokeOnMainThreadAsync(() => Share.Default.RequestAsync(new ShareTextRequest { Title = title, Text = text }));
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"Could not share: {ex.Message}");
            return false;
        }
    }
}
