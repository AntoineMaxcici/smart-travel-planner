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

// Everyone's flights on a trip: /api/trips/{id}/flights. Kept apart from TripsController so the flights card can change
// without touching trip editing. Viewers see the flights, editors and the owner add their own, and each person removes
// only their own. A trip that isn't shared with the user returns 404, like every trip endpoint.
[ApiController, Authorize, Route("api/trips")]
public sealed class TripFlightsController(AppDbContext database, TimeProvider clock) : ControllerBase
{
    private string UserId => User.FindFirstValue(JwtRegisteredClaimNames.Sub)
        ?? throw new InvalidOperationException("The access token has no subject claim.");

    [HttpGet("{id:int}/flights")]
    public async Task<ActionResult<TripFlightsDto>> List(int id, CancellationToken cancellationToken)
    {
        var access = await TripAccess.FindAsync(database, id, UserId, cancellationToken);
        if (TripAccess.Deny(access, TripRole.Viewer) is { } denied) return denied;
        var trip = await database.Trips.AsNoTracking().Where(t => t.Id == id)
            .Include(t => t.Flights).ThenInclude(f => f.User)
            .SingleOrDefaultAsync(cancellationToken);
        return trip is null ? NotFound(new ApiError("Trip not found.")) : Answer(trip, access!);
    }

    // Adds the signed-in user's flight one way (replacing their earlier one that way) and sets the trip's arrival or
    // departure time from everyone's flights. The current plan is not changed: planning again makes the days fit.
    [HttpPost("{id:int}/flights")]
    public Task<ActionResult<TripFlightsDto>> Add(int id, AddFlightRequest request, CancellationToken cancellationToken) =>
        ChangeAsync(id, (trip, access) =>
        {
            var flight = request.Flight;
            var other = TripFlights.Own(trip, UserId, request.Direction == FlightDirection.Outbound ? FlightDirection.Return : FlightDirection.Outbound)
                ?.ToFlightDto();
            var problem = request.Direction == FlightDirection.Outbound
                ? FlightRules.Check(trip.StartDate, trip.EndDate, flight, other)
                : FlightRules.Check(trip.StartDate, trip.EndDate, other, flight);
            if (problem is not null) return BadRequest(new ApiError(problem));
            TripFlights.Add(trip, UserId, request.Direction, flight);
            return null;
        }, cancellationToken);

    // Removes one of the signed-in user's own flights.
    [HttpDelete("{id:int}/flights/{flightId:int}")]
    public Task<ActionResult<TripFlightsDto>> Remove(int id, int flightId, CancellationToken cancellationToken) =>
        ChangeAsync(id, (trip, access) =>
        {
            var flight = trip.Flights.SingleOrDefault(f => f.Id == flightId);
            if (flight is null) return NotFound(new ApiError("This flight isn't on the trip any more."));
            if (flight.UserId != UserId)
                return new ObjectResult(new ApiError("You can only remove your own flights.")) { StatusCode = StatusCodes.Status403Forbidden };
            TripFlights.Remove(trip, flight);
            return null;
        }, cancellationToken);

    // Both of the signed-in user's flights at once (a null flight removes it), for app versions from before group
    // flights. Answers with the trip, as it always did.
    [HttpPut("{id:int}/flights")]
    public async Task<ActionResult<TripDetailDto>> Save(int id, TripFlightsRequest request, CancellationToken cancellationToken)
    {
        var outbound = request.OutboundFlight is { } o ? o with { FlightNumber = FlightRules.Normalize(o.FlightNumber) } : null;
        var back = request.ReturnFlight is { } r ? r with { FlightNumber = FlightRules.Normalize(r.FlightNumber) } : null;
        (Trip Trip, TripAccess Access)? saved = null;
        var result = await ChangeAsync(id, (trip, access) =>
        {
            if (FlightRules.Check(trip.StartDate, trip.EndDate, outbound, back) is { } problem) return BadRequest(new ApiError(problem));
            TripFlights.Set(trip, UserId, outbound, back);
            saved = (trip, access);
            return null;
        }, cancellationToken, includeInterests: true);
        if (result.Result is not null || saved is not { } done) return result.Result!;
        return done.Trip.ToDetailDto() with { Role = done.Access.Role, OwnerName = done.Access.OwnerName };
    }

    // Loads the trip under the same row lock as editing and planning, so the times can't change halfway through a
    // generation, then applies the change and saves it. The change answers an error, or null to save.
    private async Task<ActionResult<TripFlightsDto>> ChangeAsync(int id, Func<Trip, TripAccess, ActionResult?> change,
        CancellationToken cancellationToken, bool includeInterests = false)
    {
        var access = await TripAccess.FindAsync(database, id, UserId, cancellationToken);
        if (TripAccess.Deny(access, TripRole.Editor) is { } denied) return denied;
        await InterruptedGenerations.RecoverAsync(database, clock, access!.OwnerId, cancellationToken);
        await using var edit = await database.Database.BeginTransactionAsync(cancellationToken);
        var query = database.Trips.FromSqlInterpolated($"SELECT * FROM \"Trips\" WHERE \"Id\" = {id} FOR UPDATE")
            .Include(t => t.Flights).ThenInclude(f => f.User);
        var trip = includeInterests
            ? await query.Include(t => t.TripInterests).ThenInclude(ti => ti.Interest).SingleOrDefaultAsync(cancellationToken)
            : await query.SingleOrDefaultAsync(cancellationToken);
        if (trip is null) return NotFound(new ApiError("Trip not found."));
        if (trip.Status == TripStatus.Generating)
            return Conflict(new ApiError("Wait for planning to finish before changing your flights."));
        if (change(trip, access) is { } refused) return refused;
        trip.UpdatedAtUtc = clock.GetUtcNow().UtcDateTime;
        await database.SaveChangesAsync(cancellationToken);
        await edit.CommitAsync(cancellationToken);
        // New flights need their person for "added by".
        foreach (var flight in trip.Flights.Where(f => f.User is null))
            await database.Entry(flight).Reference(f => f.User).LoadAsync(cancellationToken);
        return Answer(trip, access);
    }

    private TripFlightsDto Answer(Trip trip, TripAccess access) => new()
    {
        Flights = TripFlights.List(trip, UserId),
        ArrivalTimeLocal = trip.ArrivalTimeLocal,
        DepartureTimeLocal = trip.DepartureTimeLocal,
        CanAdd = access.CanEditPlan
    };
}
