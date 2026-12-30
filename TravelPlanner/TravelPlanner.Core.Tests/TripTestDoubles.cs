using Microsoft.Extensions.Time.Testing;
using TravelPlanner.Core.Dtos;
using TravelPlanner.Core.Services;

namespace TravelPlanner.Core.Tests;

internal static class TripTestData
{
    // A fixed "today" so dates in the tests never depend on when they run.
    public static readonly DateTimeOffset Now = new(2026, 11, 21, 9, 0, 0, TimeSpan.Zero);
    public static DateOnly Today => DateOnly.FromDateTime(Now.UtcDateTime);
    public static FakeTimeProvider Clock() => new(Now);

    public static TripSummaryDto Summary(int id, string destination, int startInDays, int days = 3,
        TripStatusDto status = TripStatusDto.Draft, TripBudgetLevel budget = TripBudgetLevel.Medium, params string[] interests) => new()
    {
        Id = id,
        DestinationName = destination,
        DestinationCountryCode = null,
        StartDate = Today.AddDays(startInDays),
        EndDate = Today.AddDays(startInDays + days - 1),
        BudgetLevel = budget,
        Status = status,
        Interests = interests,
        UpdatedAtUtc = Now.UtcDateTime
    };
}

/// <summary>Wraps FakeTripsApi so tests can count calls, hold a call open, or make it fail.</summary>
internal sealed class StubTripsApi(FakeTripsApi? inner = null) : ITripsApi
{
    public FakeTripsApi Inner { get; } = inner ?? new FakeTripsApi(TripTestData.Clock(), includeSampleTrips: false);
    public Func<Task> OnCall { get; set; } = () => Task.CompletedTask;
    public Exception? Error { get; set; }
    public int ListCalls { get; private set; }
    public int CreateCalls { get; private set; }
    public int DeleteCalls { get; private set; }
    public int InterestCalls { get; private set; }
    public int GenerateCalls { get; private set; }
    public int SaveItineraryCalls { get; private set; }
    /// <summary>Runs before generation only (after OnCall), e.g. to hold it open or make just generation fail.</summary>
    public Func<Task> OnGenerate { get; set; } = () => Task.CompletedTask;
    public List<(int Page, int PageSize)> PagesRequested { get; } = [];
    public TripRequest? LastCreate { get; private set; }

    public async Task<PagedResult<TripSummaryDto>> GetTripsAsync(int page = 1, int pageSize = TripsApi.DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        ListCalls++; PagesRequested.Add((page, pageSize));
        await BeforeAsync();
        return await Inner.GetTripsAsync(page, pageSize, cancellationToken);
    }

    public List<TripListQuery> Queries { get; } = [];

    public async Task<PagedResult<TripSummaryDto>> GetTripsAsync(TripListQuery query, CancellationToken cancellationToken = default)
    {
        ListCalls++; PagesRequested.Add((query.Page, query.PageSize)); Queries.Add(query);
        await BeforeAsync();
        return await Inner.GetTripsAsync(query, cancellationToken);
    }

    public List<(int TripId, TripFlightsRequest Request)> FlightSaves { get; } = [];

    public async Task<TripDetailDto> SaveFlightsAsync(int id, TripFlightsRequest request, CancellationToken cancellationToken = default)
    {
        FlightSaves.Add((id, request));
        await BeforeAsync();
        return await Inner.SaveFlightsAsync(id, request, cancellationToken);
    }

    public List<(int TripId, AddFlightRequest Request)> FlightAdds { get; } = [];
    public List<(int TripId, int FlightId)> FlightRemovals { get; } = [];

    /// <summary>Thrown by GetFlightsAsync only, like an older server without everyone's flights.</summary>
    public Exception? FlightsError { get; set; }

    public async Task<TripFlightsDto> GetFlightsAsync(int id, CancellationToken cancellationToken = default)
    {
        await BeforeAsync();
        if (FlightsError is not null) throw FlightsError;
        return await Inner.GetFlightsAsync(id, cancellationToken);
    }

    public async Task<TripFlightsDto> AddFlightAsync(int id, AddFlightRequest request, CancellationToken cancellationToken = default)
    {
        FlightAdds.Add((id, request));
        await BeforeAsync();
        return await Inner.AddFlightAsync(id, request, cancellationToken);
    }

    public async Task<TripFlightsDto> RemoveFlightAsync(int id, int flightId, CancellationToken cancellationToken = default)
    {
        FlightRemovals.Add((id, flightId));
        await BeforeAsync();
        return await Inner.RemoveFlightAsync(id, flightId, cancellationToken);
    }

    public async Task<TripDetailDto> GetTripAsync(int id, CancellationToken cancellationToken = default)
    {
        await BeforeAsync();
        return await Inner.GetTripAsync(id, cancellationToken);
    }

    public async Task<TripDetailDto> CreateTripAsync(TripRequest request, CancellationToken cancellationToken = default)
    {
        CreateCalls++; LastCreate = request;
        await BeforeAsync();
        return await Inner.CreateTripAsync(request, cancellationToken);
    }

    public int SaveTripCalls { get; private set; }
    public List<(TripRequest Request, bool Regenerate)> SavedTrips { get; } = [];
    public async Task<TripDetailDto> SaveTripAsync(int id, TripRequest request, bool regenerate = true, CancellationToken cancellationToken = default)
    {
        SaveTripCalls++;
        SavedTrips.Add((request, regenerate));
        await BeforeAsync();
        if (regenerate) await OnGenerate();
        return await Inner.SaveTripAsync(id, request, regenerate, cancellationToken);
    }

    public async Task DeleteTripAsync(int id, CancellationToken cancellationToken = default)
    {
        DeleteCalls++;
        await BeforeAsync();
        await Inner.DeleteTripAsync(id, cancellationToken);
    }

    public async Task<IReadOnlyList<InterestDto>> GetInterestsAsync(CancellationToken cancellationToken = default)
    {
        InterestCalls++;
        await BeforeAsync();
        return await Inner.GetInterestsAsync(cancellationToken);
    }

    public async Task<TripItineraryDto> RemoveStopAsync(int id, int dayNumber, int sortOrder, CancellationToken cancellationToken = default)
    {
        await BeforeAsync();
        return await Inner.RemoveStopAsync(id, dayNumber, sortOrder, cancellationToken);
    }

    public async Task<TripItineraryDto> EditStopAsync(int id, int dayNumber, int sortOrder, EditStopRequest request,
        CancellationToken cancellationToken = default)
    {
        await BeforeAsync();
        return await Inner.EditStopAsync(id, dayNumber, sortOrder, request, cancellationToken);
    }

    public async Task<TripItineraryDto> MoveStopAsync(int id, int dayNumber, int sortOrder, int offset, CancellationToken cancellationToken = default)
    {
        await BeforeAsync();
        return await Inner.MoveStopAsync(id, dayNumber, sortOrder, offset, cancellationToken);
    }

    /// <summary>Acts like a server from before expense tracking.</summary>
    public bool ExpensesUnsupported { get; set; }
    public Task<IReadOnlyList<TripExpenseDto>?> GetExpensesAsync(int id, CancellationToken cancellationToken = default) =>
        ExpensesUnsupported ? Task.FromResult<IReadOnlyList<TripExpenseDto>?>(null) : Inner.GetExpensesAsync(id, cancellationToken);
    public Task<TripExpenseDto> AddExpenseAsync(int id, AddExpenseRequest request, CancellationToken cancellationToken = default) =>
        Inner.AddExpenseAsync(id, request, cancellationToken);
    public Task DeleteExpenseAsync(int id, int expenseId, CancellationToken cancellationToken = default) =>
        Inner.DeleteExpenseAsync(id, expenseId, cancellationToken);

    /// <summary>Acts like a server from before trip sharing.</summary>
    public bool SharingUnsupported { get; set; }
    public List<string> RemovedMembers { get; } = [];
    /// <summary>Thrown by GetMembersAsync only, like being offline when the people are checked again.</summary>
    public Exception? MembersError { get; set; }

    public Task<IReadOnlyList<TripMemberDto>?> GetMembersAsync(int id, CancellationToken cancellationToken = default) =>
        MembersError is not null ? Task.FromException<IReadOnlyList<TripMemberDto>?>(MembersError)
        : SharingUnsupported ? Task.FromResult<IReadOnlyList<TripMemberDto>?>(null) : Inner.GetMembersAsync(id, cancellationToken);
    public async Task<TripInviteDto> CreateInviteAsync(int id, TripRole role, CancellationToken cancellationToken = default)
    {
        await BeforeAsync();
        return await Inner.CreateInviteAsync(id, role, cancellationToken);
    }
    public Task StopInvitesAsync(int id, CancellationToken cancellationToken = default) => Inner.StopInvitesAsync(id, cancellationToken);
    public Task<TripMemberDto> ChangeMemberRoleAsync(int id, string userId, TripRole role, CancellationToken cancellationToken = default) =>
        Inner.ChangeMemberRoleAsync(id, userId, role, cancellationToken);
    public async Task RemoveMemberAsync(int id, string userId, CancellationToken cancellationToken = default)
    {
        await BeforeAsync();
        RemovedMembers.Add(userId);
        await Inner.RemoveMemberAsync(id, userId, cancellationToken);
    }
    public async Task<JoinedTripDto> AcceptInviteAsync(string code, CancellationToken cancellationToken = default)
    {
        await BeforeAsync();
        return await Inner.AcceptInviteAsync(code, cancellationToken);
    }

    public List<(int Day, AddStopRequest Request)> AddedStops { get; } = [];

    public async Task<TripItineraryDto> AddStopAsync(int id, int dayNumber, AddStopRequest request, CancellationToken cancellationToken = default)
    {
        AddedStops.Add((dayNumber, request));
        await BeforeAsync();
        return await Inner.AddStopAsync(id, dayNumber, request, cancellationToken);
    }

    public async Task<TripGenerationDto> ReplanDayAsync(int id, int dayNumber, string? note, CancellationToken cancellationToken = default)
    {
        await BeforeAsync();
        return await Inner.ReplanDayAsync(id, dayNumber, note, cancellationToken);
    }

    public async Task<InterestDto> AddInterestAsync(string name, CancellationToken cancellationToken = default)
    {
        await BeforeAsync();
        return await Inner.AddInterestAsync(name, cancellationToken);
    }

    public async Task<TripGenerationDto> GenerateItineraryAsync(int id, CancellationToken cancellationToken = default)
    {
        GenerateCalls++;
        await BeforeAsync();
        await OnGenerate();
        return await Inner.GenerateItineraryAsync(id, cancellationToken);
    }

    public async Task<StaySuggestionsDto> GetStaySuggestionsAsync(int id, CancellationToken cancellationToken = default)
    {
        await BeforeAsync();
        return await Inner.GetStaySuggestionsAsync(id, cancellationToken);
    }

    public async Task<TripItineraryDto?> GetItineraryAsync(int id, CancellationToken cancellationToken = default)
    {
        await BeforeAsync();
        return await Inner.GetItineraryAsync(id, cancellationToken);
    }

    public async Task<TripItineraryDto> SaveItineraryAsync(int id, CancellationToken cancellationToken = default)
    {
        SaveItineraryCalls++;
        await BeforeAsync();
        return await Inner.SaveItineraryAsync(id, cancellationToken);
    }

    public int RestoreCalls { get; private set; }
    public async Task<IReadOnlyList<ItineraryRevisionDto>> GetItineraryVersionsAsync(int id, CancellationToken cancellationToken = default)
    {
        await BeforeAsync();
        return await Inner.GetItineraryVersionsAsync(id, cancellationToken);
    }

    public async Task<TripItineraryDto> RestoreItineraryAsync(int id, int itineraryId, CancellationToken cancellationToken = default)
    {
        RestoreCalls++;
        await BeforeAsync();
        return await Inner.RestoreItineraryAsync(id, itineraryId, cancellationToken);
    }

    // Adds a trip through the fake so it gets a real ID, starting the given number of days from TripTestData.Today.
    public TripDetailDto Seed(string destination, int startInDays, int days = 3, params int[] interestIds) =>
        Inner.CreateTripAsync(new TripRequest
        {
            DestinationName = destination,
            StartDate = TripTestData.Today.AddDays(startInDays),
            EndDate = TripTestData.Today.AddDays(startInDays + days - 1),
            InterestIds = interestIds.Length == 0 ? [1] : interestIds
        }).GetAwaiter().GetResult();

    private async Task BeforeAsync()
    {
        await OnCall();
        if (Error is not null) throw Error;
    }
}

internal sealed class StubNavigation : INavigationService
{
    public int NewTripCalls { get; private set; }
    public int BackCalls { get; private set; }
    public List<(int TripId, bool ReplaceCurrent)> TripsOpened { get; } = [];
    public List<int> EditsOpened { get; } = [];
    public Task GoToEditTripAsync(int tripId) { EditsOpened.Add(tripId); return Task.CompletedTask; }
    public List<int> MapsOpened { get; } = [];
    public Task GoToTripMapAsync(int tripId) { MapsOpened.Add(tripId); return Task.CompletedTask; }
    public List<int> VersionsOpened { get; } = [];
    public Task GoToTripVersionsAsync(int tripId) { VersionsOpened.Add(tripId); return Task.CompletedTask; }
    public Task GoToTripAsync(int tripId, bool replaceCurrent = false) { TripsOpened.Add((tripId, replaceCurrent)); return Task.CompletedTask; }
    public Task GoToNewTripAsync() { NewTripCalls++; return Task.CompletedTask; }
    public Task GoBackAsync() { BackCalls++; return Task.CompletedTask; }
    public int SettingsCalls { get; private set; }
    public Task GoToSettingsAsync() { SettingsCalls++; return Task.CompletedTask; }
}

internal sealed class StubLauncher : IUrlLauncher
{
    public bool Result { get; set; } = true;
    public List<Uri> Opened { get; } = [];
    public Task<bool> OpenAsync(Uri uri) { Opened.Add(uri); return Task.FromResult(Result); }
}

internal sealed class StubDialogs : IDialogService
{
    public bool Answer { get; set; } = true;
    public List<(string Title, string Message, string Accept, string Cancel)> Shown { get; } = [];
    public Task<bool> ConfirmAsync(string title, string message, string accept, string cancel)
    {
        Shown.Add((title, message, accept, cancel));
        return Task.FromResult(Answer);
    }
}

internal sealed class StubShare : IShareService
{
    public bool Result { get; set; } = true;
    public List<(string Title, string Text)> Shared { get; } = [];
    public Task<bool> ShareTextAsync(string title, string text) { Shared.Add((title, text)); return Task.FromResult(Result); }
    public List<(string Title, string FileName, string ContentType, string Content)> Files { get; } = [];
    public Task<bool> OpenFileAsync(string title, string fileName, string contentType, string content)
    {
        Files.Add((title, fileName, contentType, content));
        return Task.FromResult(Result);
    }
}
