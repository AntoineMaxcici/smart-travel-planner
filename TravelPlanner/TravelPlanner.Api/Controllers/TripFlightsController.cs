using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TravelPlanner.Api.Data;
using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Api.Itineraries;
using TravelPlanner.Api.Trips;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Controllers;

// PUT /api/trips/{id}/flights: the traveller's flight there and back. Kept apart from TripsController so the flights
// card can change without touching trip editing. Like every trip endpoint, another user's trip returns 404.
[ApiController, Authorize, Route("api/trips")]
public sealed class TripFlightsController(AppDbContext database, TimeProvider clock) : ControllerBase
{
    private string UserId => User.FindFirstValue(JwtRegisteredClaimNames.Sub)
        ?? throw new InvalidOperationException("The access token has no subject claim.");

    // Saves both flights (null removes one) and sets the trip's arrival and departure times from them. The current
    // plan is not changed: planning the trip again makes the days fit the flights.
    [HttpPut("{id:int}/flights")]
    public async Task<ActionResult<TripDetailDto>> Save(int id, TripFlightsRequest request, CancellationToken cancellationToken)
    {
        await InterruptedGenerations.RecoverAsync(database, clock, UserId, cancellationToken);
        await using var edit = await database.Database.BeginTransactionAsync(cancellationToken);
        // The same row lock as editing and planning, so the times can't change halfway through a generation.
        var trip = await database.Trips
            .FromSqlInterpolated($"SELECT * FROM \"Trips\" WHERE \"Id\" = {id} AND \"UserId\" = {UserId} FOR UPDATE")
            .Include(t => t.TripInterests).ThenInclude(ti => ti.Interest)
            .SingleOrDefaultAsync(cancellationToken);
        if (trip is null) return NotFound(new ApiError("Trip not found."));
        if (trip.Status == TripStatus.Generating)
            return Conflict(new ApiError("Wait for planning to finish before changing your flights."));

        var outbound = request.OutboundFlight is { } o ? o with { FlightNumber = FlightRules.Normalize(o.FlightNumber) } : null;
        var back = request.ReturnFlight is { } r ? r with { FlightNumber = FlightRules.Normalize(r.FlightNumber) } : null;
        if (FlightRules.Check(trip.StartDate, trip.EndDate, outbound, back) is { } problem)
            return BadRequest(new ApiError(problem));

        TripFlights.Set(trip, outbound, back);
        trip.UpdatedAtUtc = clock.GetUtcNow().UtcDateTime;
        await database.SaveChangesAsync(cancellationToken);
        await edit.CommitAsync(cancellationToken);
        return trip.ToDetailDto();
    }
}
