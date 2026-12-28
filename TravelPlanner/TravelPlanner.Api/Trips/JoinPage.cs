using System.Net;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Trips;

/// <summary>
/// GET /join/{code}: where an invite link opens. It shows the code and how to use it in Triply. It shows nothing
/// about the trip, so it needs no sign-in, and the code is only checked when it's used in the app.
/// </summary>
public static class JoinPage
{
    public static void MapJoinPage(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet(TripSharing.JoinPath + "/{code}", (HttpContext context, string code) =>
        {
            var headers = context.Response.Headers;
            headers.CacheControl = "no-store";
            headers.XContentTypeOptions = "nosniff";
            headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'";
            headers["Referrer-Policy"] = "no-referrer";
            var read = TripSharing.ReadCode(code);
            return Results.Content(Render(read), "text/html; charset=utf-8",
                statusCode: read is null ? StatusCodes.Status404NotFound : StatusCodes.Status200OK);
        }).ExcludeFromDescription();

    private static string Render(string? code) => Html.Replace("__BODY__", code is null
        ? "<h1>This invite link isn't complete</h1><p>Ask your friend to send the whole link again.</p>"
        : $"""
           <h1>You're invited to plan a trip</h1>
           <ol>
             <li>Open Triply and sign in (or create an account).</li>
             <li>On My Trips, choose <b>Join a trip</b>.</li>
             <li>Paste this code, or this whole link:</li>
           </ol>
           <p class="code">{WebUtility.HtmlEncode(code)}</p>
           <p class="small">The invite works for 7 days.</p>
           """);

    private const string Html = """
        <!DOCTYPE html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Join a trip on Triply</title>
        <style>
          body { font-family: system-ui, sans-serif; background: #0f1720; color: #e7edf3; margin: 0; padding: 40px 20px; }
          main { max-width: 480px; margin: 0 auto; background: #18232f; border-radius: 16px; padding: 28px; }
          h1 { font-size: 22px; margin-top: 0; }
          li { margin: 6px 0; }
          .code { font: 600 22px ui-monospace, monospace; letter-spacing: 2px; background: #0f1720; padding: 14px; border-radius: 10px; text-align: center; user-select: all; }
          .small { color: #9fb0c0; font-size: 14px; }
        </style>
        </head>
        <body><main>__BODY__</main></body>
        </html>
        """;
}