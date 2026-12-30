using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TravelPlanner.Api.Auth;
using TravelPlanner.Api.Photos;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Controllers;

[ApiController, Authorize, Route("api/photos")]
public sealed class PhotosController(DestinationPhotos photos) : ControllerBase
{
    // The photo for a trip's card: a free Wikipedia photo of the destination with its credit, or 204 when there is none.
    [HttpGet("destination")]
    [EnableRateLimiting(RateLimitPolicies.DestinationPhotos)]
    public async Task<ActionResult<DestinationPhotoDto>> Destination([FromQuery] string? name, [FromQuery] string? country,
        CancellationToken cancellationToken)
    {
        if (await photos.FindAsync(name, country, cancellationToken) is { } photo) return photo;
        return NoContent();
    }
}
