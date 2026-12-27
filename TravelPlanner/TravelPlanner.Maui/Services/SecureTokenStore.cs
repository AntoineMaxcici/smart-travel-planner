using TravelPlanner.Core.Services;

namespace TravelPlanner.Maui.Services;

public sealed class SecureTokenStore : ITokenStore
{
    private const string TokenKey = "travelplanner.access_token";
    private const string RefreshKey = "travelplanner.refresh_token";

    public async Task<string?> ReadAsync()
    {
        try { return await SecureStorage.Default.GetAsync(TokenKey); }
        catch (Exception)
        {
            // Restored Android backups can contain unreadable encryption keys.
            await RemoveAsync();
            throw new AuthException("Your saved session could not be read. Please sign in again.");
        }
    }

    public async Task WriteAsync(string token)
    {
        try { await SecureStorage.Default.SetAsync(TokenKey, token); }
        catch (Exception) { throw new AuthException("Your session could not be saved securely. Please try again."); }
    }

    public async Task<string?> ReadRefreshAsync()
    {
        try { return await SecureStorage.Default.GetAsync(RefreshKey); }
        catch (Exception)
        {
            await RemoveAsync();
            throw new AuthException("Your saved session could not be read. Please sign in again.");
        }
    }

    public async Task WriteRefreshAsync(string value)
    {
        try { await SecureStorage.Default.SetAsync(RefreshKey, value); }
        catch (Exception) { throw new AuthException("Your session could not be saved securely. Please try again."); }
    }

    private const string PendingKey = "travelplanner.pending_logouts";

    public async Task<string?> ReadPendingLogoutsAsync()
    {
        try { return await SecureStorage.Default.GetAsync(PendingKey); }
        catch (Exception) { throw new AuthException("Pending sign-outs could not be read."); }
    }

    public async Task WritePendingLogoutsAsync(string value)
    {
        try
        {
            if (value.Length == 0) SecureStorage.Default.Remove(PendingKey);
            else await SecureStorage.Default.SetAsync(PendingKey, value);
        }
        catch (Exception) { throw new AuthException("Pending sign-outs could not be saved."); }
    }

    public Task RemoveAsync()
    {
        try { SecureStorage.Default.Remove(TokenKey); SecureStorage.Default.Remove(RefreshKey); return Task.CompletedTask; }
        catch (Exception) { throw new AuthException("Your saved session could not be cleared. Please try again."); }
    }
}
