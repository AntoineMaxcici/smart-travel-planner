using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TravelPlanner.Api.Data;
using TravelPlanner.Api.Data.Entities;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Controllers;

// What the traveller really spent on a trip. Like trips, another user's trip answers 404.
[ApiController, Authorize, Route("api/trips/{tripId:int}/expenses")]
public sealed class ExpensesController(AppDbContext database, TimeProvider clock) : ControllerBase
{
    private string UserId => User.FindFirstValue(JwtRegisteredClaimNames.Sub)
        ?? throw new InvalidOperationException("The access token has no subject claim.");

    private IQueryable<TripExpense> Expenses(int tripId) =>
        database.TripExpenses.Where(x => x.TripId == tripId && x.Trip.UserId == UserId);

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<TripExpenseDto>>> List(int tripId, CancellationToken cancellationToken)
    {
        if (!await database.Trips.AnyAsync(t => t.Id == tripId && t.UserId == UserId, cancellationToken)) return TripNotFound();
        return await Expenses(tripId).AsNoTracking()
            .OrderBy(x => x.SpentOn).ThenBy(x => x.Id)
            .Select(x => new TripExpenseDto(x.Id, x.Description, x.Amount, x.CurrencyCode, x.Category, x.SpentOn))
            .ToListAsync(cancellationToken);
    }

    [HttpPost]
    public async Task<ActionResult<TripExpenseDto>> Add(int tripId, AddExpenseRequest request, CancellationToken cancellationToken)
    {
        var trip = await database.Trips.AsNoTracking().Where(t => t.Id == tripId && t.UserId == UserId)
            .Select(t => new { t.StartDate, t.EndDate }).SingleOrDefaultAsync(cancellationToken);
        if (trip is null) return TripNotFound();
        if (!AddExpenseRequest.IsAroundTrip(request.SpentOn, trip.StartDate, trip.EndDate))
            return Problem(nameof(AddExpenseRequest.SpentOn), "Pick a date around the trip.");
        if (await database.TripExpenses.CountAsync(x => x.TripId == tripId, cancellationToken) >= AddExpenseRequest.MaximumExpensesPerTrip)
            return Conflict(new ApiError($"A trip can have at most {AddExpenseRequest.MaximumExpensesPerTrip} expenses."));
        var expense = new TripExpense
        {
            TripId = tripId,
            Description = string.Join(' ', request.Description.Split(' ', StringSplitOptions.RemoveEmptyEntries)),
            Amount = request.Amount, CurrencyCode = request.CurrencyCode, Category = request.Category, SpentOn = request.SpentOn,
            CreatedAtUtc = clock.GetUtcNow().UtcDateTime
        };
        database.TripExpenses.Add(expense);
        await database.SaveChangesAsync(cancellationToken);
        var dto = new TripExpenseDto(expense.Id, expense.Description, expense.Amount, expense.CurrencyCode, expense.Category, expense.SpentOn);
        return Created($"/api/trips/{tripId}/expenses/{expense.Id}", dto);
    }

    [HttpDelete("{expenseId:int}")]
    public async Task<IActionResult> Delete(int tripId, int expenseId, CancellationToken cancellationToken)
    {
        var deleted = await Expenses(tripId).Where(x => x.Id == expenseId).ExecuteDeleteAsync(cancellationToken);
        return deleted == 0 ? NotFound(new ApiError("This expense isn't on the trip any more.")) : NoContent();
    }

    private NotFoundObjectResult TripNotFound() => NotFound(new ApiError("Trip not found."));

    private BadRequestObjectResult Problem(string field, string message)
    {
        ModelState.AddModelError(field, message);
        return BadRequest(new ValidationProblemDetails(ModelState));
    }
}