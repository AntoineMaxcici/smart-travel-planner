using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TravelPlanner.Api.Auth;
using TravelPlanner.Api.Places;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Controllers;

[ApiController, Authorize, Route("api/places")]
public sealed class PlacesController(StayPlaces stays) : ControllerBase
{
    // "Where are you staying?" suggestions as the traveller types: up to five hotels matching q, near the destination.
    // Fewer than 3 letters, no Google key or Google unreachable: an empty list, since typing an address always works.
    [HttpGet("stays")]
    [EnableRateLimiting(RateLimitPolicies.PlaceSuggestions)]
    public Task<IReadOnlyList<StayPlaceDto>> Stays([FromQuery] string? q, [FromQuery] string? destination,
        CancellationToken cancellationToken) =>
        stays.SuggestAsync(q, destination, cancellationToken);
}
