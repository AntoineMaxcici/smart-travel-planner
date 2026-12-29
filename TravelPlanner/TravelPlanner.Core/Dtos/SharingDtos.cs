using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace TravelPlanner.Core.Dtos;

/// <summary>
/// What someone may do with a trip. The owner does everything; an editor changes the plan (stops, replanning,
/// versions) and the expenses; a viewer only looks. Only the owner edits the trip's details, shares or deletes it.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<TripRole>))]
public enum TripRole
{
    Owner,
    Editor,
    Viewer
}

/// <summary>One person on a trip, for the Friends panel.</summary>
public sealed record TripMemberDto(string UserId, string Name, TripRole Role, bool IsYou);

/// <summary>An invitation: the code friends paste into "Join a trip" (the app also shares a link to /join/{code}).</summary>
public sealed record TripInviteDto(string Code, TripRole Role, DateTime ExpiresAtUtc);

/// <summary>The answer to accepting an invitation: the trip now in your list.</summary>
public sealed record JoinedTripDto(int TripId, string DestinationName, TripRole Role);

/// <summary>POST /api/trips/{id}/invites.</summary>
public sealed class CreateInviteRequest
{
    [EnumDataType(typeof(TripRole))]
    public TripRole Role { get; init; } = TripRole.Viewer;
}

/// <summary>PUT /api/trips/{id}/members/{userId}.</summary>
public sealed class ChangeMemberRequest
{
    [EnumDataType(typeof(TripRole))]
    public TripRole Role { get; init; } = TripRole.Viewer;
}

/// <summary>POST /api/trip-invites/accept: a code, or the whole invite link.</summary>
public sealed class AcceptInviteRequest
{
    [Required(ErrorMessage = "Paste the invite code or link."), StringLength(300)]
    public string Code { get; init; } = "";
}

public static class TripSharing
{
    public const int MaximumMembers = 10;
    public static readonly TimeSpan InviteLifetime = TimeSpan.FromDays(7);
    public const string JoinPath = "/join";

    public static bool CanEditPlan(this TripRole role) => role is TripRole.Owner or TripRole.Editor;

    /// <summary>"ABCD-EFGH-JKLM-NPQR" from a pasted code or invite link; null when it isn't one.</summary>
    public static string? ReadCode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var last = text.Trim().TrimEnd('/');
        var slash = last.LastIndexOf('/');
        if (slash >= 0) last = last[(slash + 1)..];
        var letters = new string(last.Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        return letters.Length == 16 ? string.Join('-', Enumerable.Range(0, 4).Select(i => letters.Substring(i * 4, 4))) : null;
    }
}