using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Api.Itineraries;

public sealed class GeminiItineraryGenerator(HttpClient client, IOptions<GeminiOptions> options,
    IOptions<BackupAiOptions>? backupOptions = null, ILogger<GeminiItineraryGenerator>? logger = null) : IItineraryGenerator
{
    private const int MaximumResponseBytes = 1024 * 1024;

    public async Task<IReadOnlyList<ItineraryDayDto>> GenerateAsync(TripInput trip, CancellationToken cancellationToken = default)
    {
        ItineraryValidation.ValidateInput(trip);
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.ApiKey) || settings.ApiKey.Any(char.IsControl))
            throw new ItineraryGenerationException(GenerationFailure.NotConfigured);

        var models = new[] { settings.Model }.Concat(settings.FallbackModels ?? [])
            .Where(model => !string.IsNullOrWhiteSpace(model)).Select(model => model.Trim()).Distinct().ToArray();
        ItineraryGenerationException? busy = null;
        foreach (var model in models)
        {
            try
            {
                // The main model gets the full timeout; a fallback only gets a short one (a timeout there reports the busy model).
                var timeout = busy is null ? settings.TimeoutSeconds : Math.Min(settings.TimeoutSeconds, settings.FallbackTimeoutSeconds);
                return await GenerateWithAsync(model, trip, settings, timeout, cancellationToken);
            }
            catch (ItineraryGenerationException error) when (IsBusy(error))
            {
                // Overloaded or rate-limited: Google's limits are per model, so try the next one.
                busy ??= error;
            }
            catch (ItineraryGenerationException) when (busy is not null)
            {
                // A fallback that fails another way (e.g. a retired model name) changes nothing: report the busy model.
                break;
            }
        }
        // Every Gemini model is busy: ask the backup AI, if one is set up. If it fails too, report Gemini's answer.
        if (backupOptions?.Value is { IsConfigured: true } backup)
        {
            try
            {
                logger?.LogInformation("Gemini is busy; asking the backup AI ({Model}).", backup.Model);
                return await GenerateWithBackupAsync(trip, backup, cancellationToken);
            }
            catch (ItineraryGenerationException error) when (error.Failure != GenerationFailure.InvalidResponse)
            {
                logger?.LogInformation("The backup AI failed too ({Code}).", error.Failure);
            }
        }
        throw busy!;
    }

    // An OpenAI-compatible chat API (Groq by default). Same prompt, same checks and repairs afterwards.
    private async Task<IReadOnlyList<ItineraryDayDto>> GenerateWithBackupAsync(TripInput trip, BackupAiOptions backup,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(backup.TimeoutSeconds));
        try
        {
            var baseUrl = backup.BaseUrl.EndsWith('/') ? backup.BaseUrl : backup.BaseUrl + "/";
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(baseUrl), "chat/completions"));
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", backup.ApiKey);
            request.Content = JsonContent.Create(ItineraryPrompt.CreateChatRequest(trip, backup));
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!response.IsSuccessStatusCode)
                throw new ItineraryGenerationException(response.StatusCode == HttpStatusCode.TooManyRequests
                    ? GenerationFailure.RateLimited : GenerationFailure.Unavailable,
                    transient: (int)response.StatusCode >= 500, reason: $"backup AI answered {(int)response.StatusCode}");
            var payload = await ReadBoundedAsync(response.Content, deadline.Token);
            using var envelope = JsonDocument.Parse(payload);
            var choice = envelope.RootElement.GetProperty("choices")[0];
            if (choice.GetProperty("finish_reason").GetString() != "stop")
                throw new ItineraryGenerationException(GenerationFailure.InvalidResponse, reason: "backup AI answer cut off");
            var text = choice.GetProperty("message").GetProperty("content").GetString();
            var draft = JsonSerializer.Deserialize<ItineraryDraftDto>(text ?? "", ItineraryPrompt.LenientJsonOptions);
            return ItineraryValidation.NormalizeTimeSlots(draft?.Days);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ItineraryGenerationException(GenerationFailure.Timeout);
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            throw new ItineraryGenerationException(GenerationFailure.Unavailable, transient: true);
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException
            or FormatException or IndexOutOfRangeException)
        {
            throw new ItineraryGenerationException(GenerationFailure.InvalidResponse, reason: "backup AI answer unreadable");
        }
    }

    public static bool IsBusy(ItineraryGenerationException error) =>
        error.Failure == GenerationFailure.RateLimited || (error.Failure == GenerationFailure.Unavailable && error.Transient);

    private async Task<IReadOnlyList<ItineraryDayDto>> GenerateWithAsync(string model, TripInput trip, GeminiOptions settings,
        int timeoutSeconds, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        HttpRequestMessage Request(bool thinking)
        {
            var request = new HttpRequestMessage(HttpMethod.Post,
                $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent");
            request.Headers.Add("x-goog-api-key", settings.ApiKey);
            request.Content = JsonContent.Create(ItineraryPrompt.CreateRequest(trip, settings, thinking));
            return request;
        }
        try
        {
            using var request = Request(thinking: true);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.StatusCode == HttpStatusCode.BadRequest && !string.IsNullOrWhiteSpace(settings.ThinkingLevel))
            {
                // A model that doesn't know the thinking setting refuses the request: ask again without it.
                response.Dispose();
                using var plain = Request(thinking: false);
                response = await client.SendAsync(plain, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            }
            using var answer = response;
            if (!response.IsSuccessStatusCode)
                throw new ItineraryGenerationException(response.StatusCode == HttpStatusCode.TooManyRequests
                    ? GenerationFailure.RateLimited : GenerationFailure.Unavailable,
                    transient: (int)response.StatusCode >= 500);
            var payload = await ReadBoundedAsync(response.Content, deadline.Token);
            using var envelope = JsonDocument.Parse(payload);
            var root = envelope.RootElement;
            if (root.TryGetProperty("promptFeedback", out var feedback) && feedback.TryGetProperty("blockReason", out _))
                throw new ItineraryGenerationException(GenerationFailure.Blocked);
            if (!root.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array || candidates.GetArrayLength() != 1)
                throw new ItineraryGenerationException(GenerationFailure.InvalidResponse);
            var candidate = candidates[0];
            var finishReason = candidate.GetProperty("finishReason").GetString();
            if (finishReason != "STOP")
                throw new ItineraryGenerationException(finishReason is "SAFETY" or "BLOCKLIST" or "PROHIBITED_CONTENT"
                    ? GenerationFailure.Blocked : GenerationFailure.InvalidResponse);
            var parts = candidate.GetProperty("content").GetProperty("parts");
            var text = string.Concat(parts.EnumerateArray()
                .Where(part => !(part.TryGetProperty("thought", out var thought) && thought.GetBoolean()))
                .Select(part => part.GetProperty("text").GetString()));
            var draft = JsonSerializer.Deserialize<ItineraryDraftDto>(text, ItineraryPrompt.JsonOptions);
            var days = ItineraryValidation.NormalizeTimeSlots(draft?.Days);
            return days;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ItineraryGenerationException(GenerationFailure.Timeout);
        }
        catch (HttpRequestException)
        {
            throw new ItineraryGenerationException(GenerationFailure.Unavailable, transient: true);
        }
        catch (IOException)
        {
            throw new ItineraryGenerationException(GenerationFailure.Unavailable, transient: true);
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            // Provider payloads can contain user input. Never expose them in errors or logs.
            throw new ItineraryGenerationException(GenerationFailure.InvalidResponse);
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > MaximumResponseBytes)
            throw new ItineraryGenerationException(GenerationFailure.InvalidResponse);
        using var buffer = new MemoryStream();
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaximumResponseBytes)
                throw new ItineraryGenerationException(GenerationFailure.InvalidResponse);
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}
