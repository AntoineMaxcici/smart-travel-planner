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

    public async Task<bool> OpenFileAsync(string title, string fileName, string contentType, string content)
    {
        string path;
        try
        {
            // A folder of its own in the cache, so each export replaces the last one of the same trip.
            var folder = Path.Combine(FileSystem.CacheDirectory, "exports");
            Directory.CreateDirectory(folder);
            path = Path.Combine(folder, fileName);
            await File.WriteAllTextAsync(path, content, new System.Text.UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Could not save {fileName}: {ex.Message}");
            return false;
        }
        try
        {
            var opened = await MainThread.InvokeOnMainThreadAsync(() =>
                Launcher.Default.OpenAsync(new OpenFileRequest(title, new ReadOnlyFile(path, contentType))));
            if (opened) return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"Could not open {fileName}: {ex.Message}");
        }
        try
        {
            await MainThread.InvokeOnMainThreadAsync(() =>
                Share.Default.RequestAsync(new ShareFileRequest(title, new ShareFile(path, contentType))));
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine($"Could not share {fileName}: {ex.Message}");
            return false;
        }
    }
}
