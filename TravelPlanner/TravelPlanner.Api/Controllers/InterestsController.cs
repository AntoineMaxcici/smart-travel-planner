using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TravelPlanner.Api.Data;
using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Controllers;

[ApiController, Authorize, Route("api/interests")]
public sealed class InterestsController(AppDbContext database) : ControllerBase
{
    private string UserId => User.FindFirstValue(JwtRegisteredClaimNames.Sub)
        ?? throw new InvalidOperationException("The access token has no subject.");

    // The choices for the interests step of the trip form: the app's own, then the ones this user added.
    // Send the IDs back in TripRequest.InterestIds.
    [HttpGet]
    public async Task<IReadOnlyList<InterestDto>> List(CancellationToken cancellationToken) =>
        await database.Interests.AsNoTracking()
            .Where(i => i.OwnerUserId == null || i.OwnerUserId == UserId)
            .OrderBy(i => i.OwnerUserId != null).ThenBy(i => i.Id)
            .Select(i => new InterestDto(i.Id, i.Name, i.Description))
            .ToListAsync(cancellationToken);

    // Adds an interest of the user's own. A name that already exists (in any letter case) returns that interest
    // instead, with 200; a new one returns 201.
    [HttpPost]
    public async Task<ActionResult<InterestDto>> Add(InterestRequest request, CancellationToken cancellationToken)
    {
        var name = string.Join(' ', request.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length < 2)
            return ValidationProblem(new ValidationProblemDetails(new Dictionary<string, string[]>
            {
                [nameof(InterestRequest.Name)] = ["Type at least 2 letters."]
            }));
        var userId = UserId;
        var lower = name.ToLowerInvariant();
        var existing = await database.Interests.AsNoTracking()
            .Where(i => (i.OwnerUserId == null || i.OwnerUserId == userId) && i.Name.ToLower() == lower)
            .OrderBy(i => i.OwnerUserId != null)
            .FirstOrDefaultAsync(cancellationToken);
        if (existing is not null) return Ok(new InterestDto(existing.Id, existing.Name, existing.Description));
        if (await database.Interests.CountAsync(i => i.OwnerUserId == userId, cancellationToken) >= InterestRequest.MaximumPerUser)
            return BadRequest(new ApiError($"You can add up to {InterestRequest.MaximumPerUser} interests of your own."));

        var interest = new Interest { Name = name, OwnerUserId = userId };
        database.Interests.Add(interest);
        await database.SaveChangesAsync(cancellationToken);
        return Created($"/api/interests/{interest.Id}", new InterestDto(interest.Id, interest.Name, null));
    }
}