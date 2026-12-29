using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Core.Services;

/// <summary>The signed-in user's own account (api/account): Settings uses it.</summary>
public interface IAccountApi
{
    Task<AccountSettingsDto> GetAsync(CancellationToken cancellationToken = default);
    Task<AccountSettingsDto> UpdateProfileAsync(UpdateProfileRequest request, CancellationToken cancellationToken = default);
    /// <summary>Returns a new sign-in for this device: the API signs every other device out.</summary>
    Task<LoginResponse> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default);
    Task DeleteAccountAsync(string password, CancellationToken cancellationToken = default);
}

/// <summary>Calls api/account. Give it the app's authenticated HttpClient (BearerTokenHandler adds the token).</summary>
public sealed class AccountApi(HttpClient client) : IAccountApi
{
    public async Task<AccountSettingsDto> GetAsync(CancellationToken cancellationToken = default)
    {
        using var response = await client.GetAsync("api/account", cancellationToken);
        await EnsureSuccessAsync(response, "Your settings couldn't be loaded. Please try again.", cancellationToken);
        return await ReadAsync<AccountSettingsDto>(response, cancellationToken);
    }

    public async Task<AccountSettingsDto> UpdateProfileAsync(UpdateProfileRequest request, CancellationToken cancellationToken = default)
    {
        using var response = await client.PutAsJsonAsync("api/account/profile", request, cancellationToken);
        await EnsureSuccessAsync(response, "Your changes couldn't be saved. Please try again.", cancellationToken);
        return await ReadAsync<AccountSettingsDto>(response, cancellationToken);
    }

    public async Task<LoginResponse> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default)
    {
        using var response = await client.PostAsJsonAsync("api/account/change-password", request, cancellationToken);
        await EnsureSuccessAsync(response, "Your password couldn't be changed. Please try again.", cancellationToken);
        return await ReadAsync<LoginResponse>(response, cancellationToken);
    }

    public async Task DeleteAccountAsync(string password, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, "api/account")
        {
            Content = JsonContent.Create(new DeleteAccountRequest { Password = password })
        };
        using var response = await client.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, "Your account couldn't be deleted. Please try again.", cancellationToken);
    }

    // A wrong password comes back as 400 with the API's message; 401 means the session itself ended.
    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string fallback, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        throw response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => new UnauthorizedSessionException(),
            HttpStatusCode.BadRequest => new AccountApiException(await ReadErrorAsync(response, fallback, cancellationToken)),
            HttpStatusCode.TooManyRequests => new AccountApiException(
                await ReadErrorAsync(response, "Too many attempts. Please wait a few minutes and try again.", cancellationToken)),
            _ => new AccountApiException(fallback)
        };
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken) where T : class
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken)
                ?? throw new AccountApiException("The server returned an invalid response.");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new AccountApiException("The server returned an invalid response.");
        }
    }

    // { "message": "..." } or a validation problem's { "errors": { "DisplayName": ["..."] } }.
    private static async Task<string> ReadErrorAsync(HttpResponseMessage response, string fallback, CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return fallback;
            foreach (var property in root.EnumerateObject())
            {
                if (property.NameEquals("message") || property.Name.Equals("message", StringComparison.OrdinalIgnoreCase))
                    if (property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { Length: > 0 } message) return message;
                if (property.Name.Equals("errors", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.Object)
                {
                    var messages = property.Value.EnumerateObject()
                        .Where(field => field.Value.ValueKind == JsonValueKind.Array)
                        .SelectMany(field => field.Value.EnumerateArray())
                        .Where(item => item.ValueKind == JsonValueKind.String)
                        .Select(item => item.GetString()!)
                        .ToList();
                    if (messages.Count > 0) return string.Join(" ", messages);
                }
            }
            return fallback;
        }
        catch (JsonException) { return fallback; }
    }
}

/// <summary>An account request failed. The message is safe to show to the user.</summary>
public sealed class AccountApiException(string message) : Exception(message);
