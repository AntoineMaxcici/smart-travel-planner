using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using TravelPlanner.Api.Auth;
using TravelPlanner.Api.Data;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Api.Controllers;

// The signed-in user's own account: name, preferred currency, password, and deleting the account.
[ApiController, Authorize, Route("api/account")]
public sealed class AccountController(UserManager<ApplicationUser> users, JwtTokenService tokens, AppDbContext database)
    : ControllerBase
{
    private const string WrongPasswordMessage = "That password is incorrect.";
    private const string TooManyAttemptsMessage = "Too many attempts. Please wait a few minutes and try again.";

    [HttpGet]
    public async Task<ActionResult<AccountSettingsDto>> Get() =>
        await CurrentUserAsync() is { } user ? ToDto(user) : Unauthorized();

    // PUT /api/account/profile: display name and preferred currency.
    [HttpPut("profile")]
    public async Task<ActionResult<AccountSettingsDto>> UpdateProfile(UpdateProfileRequest request)
    {
        if (await CurrentUserAsync() is not { } user) return Unauthorized();
        user.DisplayName = request.DisplayName.Trim();
        user.PreferredCurrency = request.PreferredCurrency;
        var result = await users.UpdateAsync(user);
        if (!result.Succeeded) return BadRequest(new ApiError(Describe(result)));
        return ToDto(user);
    }

    // POST /api/account/change-password: a wrong current password counts towards the lockout (5 tries, 5 minutes), like
    // Delete account. On success Identity's ChangePasswordAsync sets the new one, every other device is signed out and
    // this one gets new tokens.
    [HttpPost("change-password")]
    public async Task<ActionResult<LoginResponse>> ChangePassword(ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        if (await CurrentUserAsync() is not { } user) return Unauthorized();
        if (await users.IsLockedOutAsync(user))
            return StatusCode(StatusCodes.Status429TooManyRequests, new ApiError(TooManyAttemptsMessage));
        if (request.NewPassword == request.CurrentPassword)
            return BadRequest(new ApiError("Choose a new password that is different from the current one."));

        // Checked before the transaction: a failed attempt must be saved even though nothing else is. Recorded inside
        // the transaction, returning without committing rolled it back, so wrong guesses never locked the account.
        if (!await users.CheckPasswordAsync(user, request.CurrentPassword))
        {
            await users.AccessFailedAsync(user);
            return BadRequest(new ApiError("Your current password is incorrect."));
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var result = await users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded) return BadRequest(new ApiError(Describe(result)));
        await users.ResetAccessFailedCountAsync(user);
        await tokens.RevokeAllAsync(user.Id, cancellationToken);
        var issued = await tokens.IssueAsync(user, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Ok(issued);
    }

    // DELETE /api/account with { "password": "..." }: deletes the user. The database cascades to their trips (with plans
    // and generation runs), their own interests, saved places and sign-ins. Nobody else's data is touched.
    [HttpDelete]
    public async Task<IActionResult> Delete(DeleteAccountRequest request)
    {
        if (await CurrentUserAsync() is not { } user) return Unauthorized();
        if (await users.IsLockedOutAsync(user))
            return StatusCode(StatusCodes.Status429TooManyRequests, new ApiError(TooManyAttemptsMessage));
        if (!await users.CheckPasswordAsync(user, request.Password))
        {
            await users.AccessFailedAsync(user);
            return BadRequest(new ApiError(WrongPasswordMessage));
        }
        var result = await users.DeleteAsync(user);
        if (!result.Succeeded) return BadRequest(new ApiError(Describe(result)));
        return NoContent();
    }

    private async Task<ApplicationUser?> CurrentUserAsync() =>
        User.FindFirstValue(JwtRegisteredClaimNames.Sub) is { } id ? await users.FindByIdAsync(id) : null;

    private static AccountSettingsDto ToDto(ApplicationUser user) =>
        new(user.Email ?? "", user.DisplayName, user.PreferredCurrency);

    private static string Describe(IdentityResult result) =>
        string.Join(" ", result.Errors.Select(error => error.Description));
}
