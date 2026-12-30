using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using TravelPlanner.Api.Itineraries;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Tests;

// When every Gemini model is busy, the plan comes from the backup AI (an OpenAI-compatible chat API such as Groq).
public sealed class BackupAiTests
{
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }

    private static GeminiItineraryGenerator Generator(Func<HttpRequestMessage, Task<HttpResponseMessage>> send, string backupKey = "fake-groq-key") =>
        new(new HttpClient(new Handler(send)), Options.Create(new GeminiOptions { ApiKey = "fake-gemini-key" }),
            Options.Create(new BackupAiOptions { ApiKey = backupKey }));

    private static HttpResponseMessage ChatReply(string content, string finish = "stop") => new(HttpStatusCode.OK)
    {
        Content = new StringContent(new JsonObject
        {
            ["choices"] = new JsonArray(new JsonObject
            {
                ["finish_reason"] = finish,
                ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = content }
            })
        }.ToJsonString(), Encoding.UTF8, "application/json")
    };

    private static string PlanWithExtraField(TripInput trip)
    {
        var plan = JsonNode.Parse(JsonSerializer.Serialize(new ItineraryDraftDto { Days = ItineraryTestData.Days(trip) }, ItineraryPrompt.JsonOptions))!;
        plan["summary"] = "Models without a schema sometimes add fields like this.";
        return plan.ToJsonString();
    }

    [Fact]
    public async Task WhenEveryGeminiModelIsBusyTheBackupAiMakesThePlan()
    {
        var trip = ItineraryTestData.Trip();
        var asked = new List<string>();
        JsonNode? body = null;
        var generator = Generator(async request =>
        {
            asked.Add(request.RequestUri!.Host);
            if (request.RequestUri.Host != "api.groq.com") return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            body = JsonNode.Parse(await request.Content!.ReadAsStringAsync());
            return ChatReply(PlanWithExtraField(trip));
        });
        var days = await generator.GenerateAsync(trip);
        Assert.Equal(2, days.Count);
        Assert.Equal("api.groq.com", asked[^1]);
        Assert.Equal("json_object", (string?)body!["response_format"]!["type"]);
        Assert.Equal("openai/gpt-oss-120b", (string?)body["model"]);
    }

    [Fact]
    public async Task WithoutABackupKeyTheBusyAnswerStays()
    {
        var calls = 0;
        var generator = Generator(_ => { calls++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)); }, backupKey: "");
        var error = await Assert.ThrowsAsync<ItineraryGenerationException>(() => generator.GenerateAsync(ItineraryTestData.Trip()));
        Assert.Equal(GenerationFailure.Unavailable, error.Failure);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task ABusyBackupReportsGeminiAsBusySoThePlanIsTriedAgain()
    {
        var generator = Generator(request => Task.FromResult(new HttpResponseMessage(
            request.RequestUri!.Host == "api.groq.com" ? HttpStatusCode.TooManyRequests : HttpStatusCode.ServiceUnavailable)));
        var error = await Assert.ThrowsAsync<ItineraryGenerationException>(() => generator.GenerateAsync(ItineraryTestData.Trip()));
        Assert.True(error.Transient);
    }

    [Fact]
    public async Task ACutOffBackupAnswerIsInvalid()
    {
        var trip = ItineraryTestData.Trip();
        var generator = Generator(request => Task.FromResult(request.RequestUri!.Host == "api.groq.com"
            ? ChatReply("{\"days\":[", finish: "length") : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        var error = await Assert.ThrowsAsync<ItineraryGenerationException>(() => generator.GenerateAsync(trip));
        Assert.Equal(GenerationFailure.InvalidResponse, error.Failure);
    }
}
