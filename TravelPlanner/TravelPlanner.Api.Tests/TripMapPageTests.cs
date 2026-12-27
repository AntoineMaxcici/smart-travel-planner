using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace TravelPlanner.Api.Tests;

public sealed class TripMapPageTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    // The map key is set explicitly, so a developer's own user secret never changes these tests.
    private async Task<(HttpResponseMessage Response, string Html)> GetPageAsync(string key, string environment = "Development")
    {
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["GoogleMaps:BrowserKey"] = key,
                // Production refuses to start without these; nothing is sent.
                ["Email:Smtp:Host"] = "smtp.example.com",
                ["Email:Smtp:Username"] = "test@example.com",
                ["Email:Smtp:Password"] = "test-only"
            }));
        });
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        var response = await client.GetAsync("/trip-map");
        return (response, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task PageOpensWithoutSignInAndUsesTheKey()
    {
        var (response, html) = await GetPageAsync("test-browser-key");
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("strict-origin-when-cross-origin", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
            Assert.Equal("frame-ancestors 'none'", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        }
        Assert.Contains("const key = \"test-browser-key\", enabled = true;", html);
        Assert.DoesNotContain("__", html);
    }

    [Theory]
    [InlineData("Production", "false")]
    [InlineData("Development", "true")]
    public async Task WithoutAKeyOnlyDevelopmentLoadsTheMap(string environment, string enabled)
    {
        var (response, html) = await GetPageAsync("", environment);
        response.Dispose();
        Assert.Contains($"const key = \"\", enabled = {enabled};", html);
    }

    [Fact]
    public async Task KeyCannotBreakOutOfTheScript()
    {
        var (response, html) = await GetPageAsync("\"</script><b>");
        response.Dispose();
        Assert.DoesNotContain("</script><b>", html);
    }
}
