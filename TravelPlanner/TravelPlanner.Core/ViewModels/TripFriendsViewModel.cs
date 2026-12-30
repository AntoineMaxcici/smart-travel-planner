using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.ViewModels;

/// <summary>Where invite links open: the server's /join/ page (see the API's JoinPage).</summary>
public sealed record TripInviteAddress(Uri JoinBase)
{
    public Uri LinkFor(string code) => new(JoinBase, code);
}

/// <summary>One person in the Friends card.</summary>
public sealed class TripMemberViewModel(TripMemberDto member, bool canManage)
{
    public TripMemberDto Member { get; } = member;
    public string UserId => Member.UserId;
    public string Name => Member.IsYou ? $"{DisplayName} (you)" : DisplayName;
    private string DisplayName => string.IsNullOrWhiteSpace(Member.Name) ? "A friend" : Member.Name.Trim();
    public string Initial => DisplayName[..1].ToUpperInvariant();
    public string RoleText => RoleName(Member.Role);
    /// <summary>The owner can change a friend's rights or take them off the trip; nobody manages the owner.</summary>
    public bool CanManage { get; } = canManage && member.Role != TripRole.Owner && !member.IsYou;
    public string ToggleRoleText => Member.Role == TripRole.Editor ? "Make view only" : "Let them edit";

    public static string RoleName(TripRole role) => role switch
    {
        TripRole.Owner => "Owner",
        TripRole.Editor => "Can edit",
        _ => "View only"
    };
}

/// <summary>
/// "Friends": who is on the trip. The owner invites friends with a code (view only or can edit), changes what each
/// may do and takes them off; a friend sees who else is on it and can leave. Hidden on a server without sharing.
/// </summary>
public sealed partial class TripFriendsViewModel(ITripsApi api, INavigationService navigation, IShareService? share = null,
    TripInviteAddress? address = null, IDialogService? dialogs = null, IReminderScheduler? reminders = null) : ObservableObject
{
    private int tripId;
    private string destination = "";

    public ObservableCollection<TripMemberViewModel> Members { get; } = [];

    [ObservableProperty]
    private bool isAvailable;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsOwner), nameof(IsFriend), nameof(SummaryText))]
    private TripRole role = TripRole.Owner;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(InviteViewersCommand), nameof(InviteEditorsCommand), nameof(StopInvitesCommand),
        nameof(ToggleRoleCommand), nameof(RemoveMemberCommand), nameof(LeaveCommand), nameof(ShareInviteCommand))]
    private bool isBusy;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasError))]
    private string? error;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasInvite), nameof(InviteCode), nameof(InviteLink), nameof(HasInviteLink), nameof(InviteText))]
    private TripInviteDto? invite;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasMessage))]
    private string? message;

    public bool IsOwner => Role == TripRole.Owner;
    public bool IsFriend => !IsOwner;
    public bool HasError => !string.IsNullOrWhiteSpace(Error);
    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);
    public bool HasInvite => Invite is not null;
    public string InviteCode => Invite?.Code ?? "";
    public string InviteLink => Invite is { } made && address is not null ? address.LinkFor(made.Code).ToString() : "";
    public bool HasInviteLink => InviteLink.Length > 0;
    public string InviteText => Invite is not { } made ? ""
        : $"Anyone with this code can join {(made.Role == TripRole.Editor ? "and change the plan" : "and view the plan")} until "
          + $"{made.ExpiresAtUtc.ToLocalTime().ToString("ddd d MMM", CultureInfo.CurrentCulture)}.";

    public string SummaryText
    {
        get
        {

            if (!IsOwner) return Members.FirstOrDefault(m => m.Member.Role == TripRole.Owner) is { } owner
                ? $"{owner.Name}'s trip · you {(Role == TripRole.Editor ? "can change the plan" : "can view it")}" : "";
            return Members.Count(m => m.Member.Role != TripRole.Owner) switch
            {
                0 => "Just you so far. Invite friends to plan it together.",
                1 => "You and 1 friend",
                var count => $"You and {count} friends"
            };
        }
    }

    /// <summary>Loads who is on the trip. Called by the trip page after the trip shows.</summary>
    public async Task LoadAsync(int id, string tripDestination, TripRole yourRole, CancellationToken cancellationToken)
    {
        tripId = id;
        destination = tripDestination;
        Role = yourRole;
        try
        {
            var loaded = await api.GetMembersAsync(id, cancellationToken);
            Show(loaded ?? []);
            IsAvailable = loaded is not null;
            Error = null;
        }
        catch (NotSupportedException) { IsAvailable = false; }
        catch (UnauthorizedSessionException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (TripViewModel.IsExpected(ex))
        {
            IsAvailable = true;
            Error = "The people on this trip couldn't be loaded. Open the trip again to retry.";
        }
    }

    /// <summary>
    /// Checks again who is on the trip, quietly (the trip page does this every few seconds while it's open, and the
    /// Refresh button on the card). Any failure, such as being offline, keeps the list as it is and shows nothing.
    /// </summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (tripId <= 0 || !IsAvailable || IsBusy) return;
        try
        {
            var loaded = await api.GetMembersAsync(tripId, cancellationToken);
            if (loaded is not null && !IsBusy) Show(loaded);
        }
        catch (Exception ex) when (ex is UnauthorizedSessionException or OperationCanceledException or NotSupportedException
                                       || TripViewModel.IsExpected(ex)) { }
    }

    private void Show(IEnumerable<TripMemberDto> members)
    {
        Members.Clear();
        foreach (var member in members) Members.Add(new TripMemberViewModel(member, IsOwner));
        OnPropertyChanged(nameof(SummaryText));
    }

    private bool CanManage() => !IsBusy && IsOwner;
    private bool CanAct() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanManage))]
    private Task InviteViewersAsync(CancellationToken cancellationToken) => InviteAsync(TripRole.Viewer, cancellationToken);

    [RelayCommand(CanExecute = nameof(CanManage))]
    private Task InviteEditorsAsync(CancellationToken cancellationToken) => InviteAsync(TripRole.Editor, cancellationToken);

    private async Task InviteAsync(TripRole inviteRole, CancellationToken cancellationToken)
    {
        if (!CanManage()) return;
        IsBusy = true;
        Error = null;
        Message = null;
        try
        {
            Invite = await api.CreateInviteAsync(tripId, inviteRole, cancellationToken);
        }
        catch (UnauthorizedSessionException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (TripViewModel.IsExpected(ex)) { Error = TripViewModel.Describe(ex, "Making the invite"); }
        finally { IsBusy = false; }
        if (Invite is not null) await ShareInviteAsync();
    }

    /// <summary>The share sheet with the code and the link; the code also stays on the card to copy.</summary>
    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task ShareInviteAsync()
    {
        if (Invite is not { } made || share is null) return;
        var text = $"Join my trip to {destination} on Triply!\n\nOpen Triply, choose \"Join a trip\" on My Trips and paste this code: {made.Code}";
        if (InviteLink.Length > 0) text += $"\n\nOr open {InviteLink}";
        bool shared;
        try { shared = await share.ShareTextAsync($"Join my trip to {destination}", text); }
        catch (Exception) { shared = false; }
        if (!shared) Message = "Copy the code below and send it to your friends.";
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task StopInvitesAsync(CancellationToken cancellationToken)
    {
        if (!CanManage()) return;
        IsBusy = true;
        Error = null;
        try
        {
            await api.StopInvitesAsync(tripId, cancellationToken);
            Invite = null;
            Message = "Invites stopped. Friends already on the trip stay.";
        }
        catch (UnauthorizedSessionException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (TripViewModel.IsExpected(ex)) { Error = TripViewModel.Describe(ex, "Stopping the invites"); }
        finally { IsBusy = false; }
    }

    private bool CanManageMember(TripMemberViewModel? member) => CanManage() && member is { CanManage: true };

    [RelayCommand(CanExecute = nameof(CanManageMember))]
    private async Task ToggleRoleAsync(TripMemberViewModel? member, CancellationToken cancellationToken)
    {
        if (!CanManageMember(member)) return;
        IsBusy = true;
        Error = null;
        Message = null;
        try
        {
            var newRole = member!.Member.Role == TripRole.Editor ? TripRole.Viewer : TripRole.Editor;
            var changed = await api.ChangeMemberRoleAsync(tripId, member.UserId, newRole, cancellationToken);
            var index = Members.IndexOf(member);
            if (index >= 0) Members[index] = new TripMemberViewModel(member.Member with { Role = changed.Role }, IsOwner);
            OnPropertyChanged(nameof(SummaryText));
        }
        catch (UnauthorizedSessionException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (TripViewModel.IsExpected(ex)) { Error = TripViewModel.Describe(ex, "Changing their rights"); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManageMember))]
    private async Task RemoveMemberAsync(TripMemberViewModel? member, CancellationToken cancellationToken)
    {
        if (!CanManageMember(member)) return;
        if (dialogs is not null && !await dialogs.ConfirmAsync("Take them off the trip?",
                $"{member!.Name} won't see {destination} any more. You can invite them again later.", "Remove", "Keep"))
            return;
        IsBusy = true;
        Error = null;
        Message = null;
        try
        {
            await api.RemoveMemberAsync(tripId, member!.UserId, cancellationToken);
            Members.Remove(member);
            OnPropertyChanged(nameof(SummaryText));
        }
        catch (UnauthorizedSessionException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (TripViewModel.IsExpected(ex)) { Error = TripViewModel.Describe(ex, "Removing them"); }
        finally { IsBusy = false; }
    }

    private bool CanLeave() => !IsBusy && !IsOwner;

    /// <summary>A friend leaves the shared trip: it's gone from their list, and its reminders stop.</summary>
    [RelayCommand(CanExecute = nameof(CanLeave))]
    private async Task LeaveAsync(CancellationToken cancellationToken)
    {
        if (!CanLeave()) return;
        if (dialogs is not null && !await dialogs.ConfirmAsync("Leave this trip?",
                $"You won't see {destination} any more. Its owner can invite you again.", "Leave", "Stay"))
            return;
        IsBusy = true;
        Error = null;
        var left = false;
        try
        {
            await api.RemoveMemberAsync(tripId, "me", cancellationToken);
            left = true;
            if (reminders is not null)
            {
                try { await reminders.CancelAsync(tripId); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { }
            }
        }
        catch (UnauthorizedSessionException) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (TripViewModel.IsExpected(ex)) { Error = TripViewModel.Describe(ex, "Leaving the trip"); }
        finally { IsBusy = false; }
        if (left) await navigation.GoBackAsync();
    }

    partial void OnRoleChanged(TripRole value)
    {
        LeaveCommand.NotifyCanExecuteChanged();
        InviteViewersCommand.NotifyCanExecuteChanged();
        InviteEditorsCommand.NotifyCanExecuteChanged();
        StopInvitesCommand.NotifyCanExecuteChanged();
    }
}