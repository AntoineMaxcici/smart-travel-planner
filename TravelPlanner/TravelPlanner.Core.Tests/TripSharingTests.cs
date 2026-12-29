using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;
using TravelPlanner.Core.ViewModels;

namespace TravelPlanner.Core.Tests;

public class TripSharingTests
{
    private readonly StubTripsApi api = new();
    private readonly StubNavigation navigation = new();
    private readonly StubShare share = new();
    private readonly StubDialogs dialogs = new();
    private static readonly TripInviteAddress Address = new(new Uri("https://triply.example/join/"));

    private async Task<TripViewModel> OpenAsync(int tripId)
    {
        var vm = new TripViewModel(api, navigation, new StubLauncher(), TripTestData.Clock(), share: share,
            inviteAddress: Address, dialogs: dialogs) { TripId = tripId };
        await vm.LoadCommand.ExecuteAsync(null);
        await vm.FriendsLoad;
        await vm.ExpensesLoad;
        return vm;
    }

    private async Task<int> PlannedTripAsync()
    {
        var trip = api.Seed("Lisbon", 2, 2, 1);
        await api.Inner.GenerateItineraryAsync(trip.Id);
        return trip.Id;
    }

    [Fact]
    public async Task TheOwnerInvitesFriendsAndSharesTheCodeAndLink()
    {
        var vm = await OpenAsync(await PlannedTripAsync());
        Assert.True(vm.IsOwner);
        Assert.False(vm.HasSharedText);
        Assert.True(vm.Friends.IsAvailable);
        Assert.Equal("Just you so far. Invite friends to plan it together.", vm.Friends.SummaryText);

        await vm.Friends.InviteEditorsCommand.ExecuteAsync(null);
        Assert.True(vm.Friends.HasInvite);
        Assert.Matches("^[A-Z2-9]{4}(-[A-Z2-9]{4}){3}$", vm.Friends.InviteCode);
        Assert.Equal($"https://triply.example/join/{vm.Friends.InviteCode}", vm.Friends.InviteLink);
        Assert.StartsWith("Anyone with this code can join and change the plan until ", vm.Friends.InviteText);
        var (title, text) = Assert.Single(share.Shared);
        Assert.Equal("Join my trip to Lisbon", title);
        Assert.Contains(vm.Friends.InviteCode, text);
        Assert.Contains(vm.Friends.InviteLink, text);

        await vm.Friends.StopInvitesCommand.ExecuteAsync(null);
        Assert.False(vm.Friends.HasInvite);
        Assert.Equal("Invites stopped. Friends already on the trip stay.", vm.Friends.Message);
    }

    [Fact]
    public async Task TheOwnerChangesAFriendsRightsAndTakesThemOff()
    {
        var id = await PlannedTripAsync();
        api.Inner.AddMember(id, new TripMemberDto("ana", "Ana", TripRole.Viewer, false));
        var vm = await OpenAsync(id);
        Assert.Equal("You and 1 friend", vm.Friends.SummaryText);
        var you = vm.Friends.Members[0];
        Assert.Equal(("You (you)", "Owner", false), (you.Name, you.RoleText, you.CanManage));
        var ana = vm.Friends.Members[1];
        Assert.Equal(("Ana", "View only", true, "Let them edit"), (ana.Name, ana.RoleText, ana.CanManage, ana.ToggleRoleText));

        await vm.Friends.ToggleRoleCommand.ExecuteAsync(ana);
        Assert.Equal("Can edit", vm.Friends.Members[1].RoleText);

        dialogs.Answer = false;
        await vm.Friends.RemoveMemberCommand.ExecuteAsync(vm.Friends.Members[1]);
        Assert.Equal(2, vm.Friends.Members.Count);
        dialogs.Answer = true;
        await vm.Friends.RemoveMemberCommand.ExecuteAsync(vm.Friends.Members[1]);
        Assert.Equal(["ana"], api.RemovedMembers);
        Assert.Single(vm.Friends.Members);
    }

    [Fact]
    public async Task AViewerSeesThePlanButChangesNothing()
    {
        var id = await PlannedTripAsync();
        api.Inner.ShareAs(id, TripRole.Viewer, "Antoine");
        var vm = await OpenAsync(id);

        Assert.Equal("Shared by Antoine · view only", vm.SharedText);
        Assert.False(vm.IsOwner);
        Assert.False(vm.CanEditPlan);
        Assert.True(vm.HasItinerary);
        var stop = vm.Days[0].Stops[0];
        Assert.False(vm.EditCommand.CanExecute(null));
        Assert.False(vm.RemoveStopCommand.CanExecute(stop));
        Assert.False(vm.MoveStopDownCommand.CanExecute(stop));
        Assert.False(vm.AddStopCommand.CanExecute(null));
        Assert.False(vm.ReplanDayCommand.CanExecute(null));
        Assert.False(vm.ShowReplanButton);
        Assert.False(vm.GenerateCommand.CanExecute(null));
        vm.StartEditStopCommand.Execute(stop);
        Assert.False(stop.IsEditing);
        vm.StartAddStopCommand.Execute(null);
        Assert.False(vm.IsAddingStop);

        // Expenses are visible but not added.
        Assert.True(vm.Expenses.IsAvailable);
        Assert.False(vm.Expenses.CanEdit);
        vm.Expenses.StartAddCommand.Execute(null);
        Assert.False(vm.Expenses.IsAdding);

        // The Friends card: who owns it, no invites, and a way to leave.
        Assert.Equal("Antoine's trip · you can view it", vm.Friends.SummaryText);
        Assert.False(vm.Friends.InviteViewersCommand.CanExecute(null));
        Assert.All(vm.Friends.Members, m => Assert.False(m.CanManage));
        await vm.Friends.LeaveCommand.ExecuteAsync(null);
        Assert.Equal(["me"], api.RemovedMembers);
        Assert.Equal(1, navigation.BackCalls);
        Assert.Empty((await api.Inner.GetTripsAsync()).Items);
    }

    [Fact]
    public async Task AnEditorChangesThePlanButNotTheTripsDetails()
    {
        var id = await PlannedTripAsync();
        api.Inner.ShareAs(id, TripRole.Editor, "Antoine");
        var vm = await OpenAsync(id);

        Assert.Equal("Shared by Antoine · you can change the plan", vm.SharedText);
        Assert.True(vm.CanEditPlan);
        var stop = vm.Days[0].Stops[0];
        Assert.True(vm.RemoveStopCommand.CanExecute(stop));
        Assert.True(vm.Expenses.CanEdit);
        Assert.False(vm.EditCommand.CanExecute(null));
        Assert.False(vm.ChooseStayCommand.CanExecute(null));
        Assert.False(vm.HasStayChoices);
        Assert.Equal("Antoine's trip · you can change the plan", vm.Friends.SummaryText);
    }

    [Fact]
    public async Task OnAServerWithoutSharingTheFriendsCardStaysHidden()
    {
        api.SharingUnsupported = true;
        var vm = await OpenAsync(await PlannedTripAsync());
        Assert.False(vm.Friends.IsAvailable);
        Assert.True(vm.IsOwner);
    }

    [Fact]
    public async Task JoiningATripWithACodeOpensIt()
    {
        var id = await PlannedTripAsync();
        var code = (await api.Inner.CreateInviteAsync(id, TripRole.Viewer)).Code;
        var trips = new MyTripsViewModel(api, new StubSession(), navigation, dialogs, TripTestData.Clock());

        trips.OpenJoinCommand.Execute(null);
        Assert.True(trips.IsJoinOpen);
        trips.JoinCode = "hello";
        await trips.JoinCommand.ExecuteAsync(null);
        Assert.StartsWith("Paste the invite code", trips.JoinError);
        trips.JoinCode = "ABCD-EFGH-JKLM-NPQR";
        await trips.JoinCommand.ExecuteAsync(null);
        Assert.Equal("This invite isn't valid any more. Ask your friend for a new one.", trips.JoinError);

        trips.JoinCode = $"https://triply.example/join/{code.ToLowerInvariant()}";
        await trips.JoinCommand.ExecuteAsync(null);
        Assert.Null(trips.JoinError);
        Assert.False(trips.IsJoinOpen);
        Assert.Equal([(id, false)], navigation.TripsOpened);
    }

    [Fact]
    public async Task ASharedTripInMyTripsIsLeftNotDeleted()
    {
        var id = await PlannedTripAsync();
        api.Inner.ShareAs(id, TripRole.Editor, "Selim");
        var trips = new MyTripsViewModel(api, new StubSession(), navigation, dialogs, TripTestData.Clock());
        await trips.LoadCommand.ExecuteAsync(null);
        var card = Assert.Single(trips.Trips);
        Assert.Equal(("Shared by Selim · you can edit", "Leave trip"), (card.SharedText, card.RemoveText));

        await trips.DeleteTripCommand.ExecuteAsync(card);
        Assert.Equal("Leave trip?", dialogs.Shown.Single().Title);
        Assert.Equal(["me"], api.RemovedMembers);
        Assert.Equal(0, api.DeleteCalls);
        Assert.Empty(trips.Trips);
    }

    [Fact]
    public async Task AViewerSeesPlanHistoryButRestoresNothing()
    {
        var id = await PlannedTripAsync();
        await api.Inner.GenerateItineraryAsync(id);
        api.Inner.ShareAs(id, TripRole.Viewer, "Antoine");
        var vm = new TripVersionsViewModel(api, navigation, TripTestData.Clock()) { TripId = id };
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.True(vm.IsViewOnly);
        Assert.Equal(2, vm.Versions.Count);
        Assert.All(vm.Versions, v => Assert.False(v.CanRestore));
        Assert.All(vm.Versions, v => Assert.False(v.HasRestoreNote));
    }

    [Theory]
    [InlineData("abcd-efgh-jkmn-pqrs", "ABCD-EFGH-JKMN-PQRS")]
    [InlineData(" ABCDEFGHJKMNPQRS ", "ABCD-EFGH-JKMN-PQRS")]
    [InlineData("https://x.example/join/ABCD-EFGH-JKMN-PQRS/", "ABCD-EFGH-JKMN-PQRS")]
    [InlineData("ABCD-EFGH", null)]
    [InlineData("", null)]
    public void InviteCodesAreReadFromACodeOrALink(string text, string? expected) =>
        Assert.Equal(expected, TripSharing.ReadCode(text));
}