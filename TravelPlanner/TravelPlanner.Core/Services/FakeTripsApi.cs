using System.ComponentModel.DataAnnotations;
using TravelPlanner.Core.Dtos;

namespace TravelPlanner.Core.Services;

/// <summary>
/// An in-memory ITripsApi with sample trips, for running the app without the API and for tests.
/// It follows the real API's rules: newest start date first, paging, validation, and 404 for unknown trips.
/// Changes last until the app closes.
/// </summary>
public sealed class FakeTripsApi : ITripsApi
{
    // The same interests the database seeds (migration SeedInterests).
    public static readonly IReadOnlyList<InterestDto> SampleInterests =
    [
        new(1, "Food", "Local dishes, markets, cafes and restaurants."),
        new(2, "Museums", "Art, science and history museums."),
        new(3, "History", "Monuments, old towns and historic sites."),
        new(4, "Nature", "Parks, gardens, hikes and viewpoints."),
        new(5, "Nightlife", "Bars, live music and evening entertainment."),
        new(6, "Shopping", "Shopping streets, boutiques and souvenirs."),
        new(7, "Beaches", "Beaches, coastline and waterfront walks."),
        new(8, "Art", "Galleries, street art and architecture.")
    ];

    private readonly Lock gate = new();
    private readonly List<TripDetailDto> trips = [];
    private readonly Dictionary<int, TripItineraryDto> itineraries = [];
    // Every version of each trip's plan, oldest first, with when it was made. The current one is in itineraries too.
    private readonly Dictionary<int, List<(TripItineraryDto Itinerary, DateTime CreatedAtUtc)>> versions = [];
    private int nextItineraryId = 1;
    private readonly TimeProvider clock;
    private readonly TimeSpan delay;
    private int nextId = 1;

    /// <summary>How many of the next generations fail (with a timeout message), to try the Retry button.</summary>
    public int FailNextGenerations { get; set; }
    /// <summary>Extra pause for a generation, which takes several seconds with the real API.</summary>
    public TimeSpan GenerationDelay { get; set; }

    /// <param name="delay">Optional pause before each call, to show loading states while running the app.</param>
    public FakeTripsApi(TimeProvider? clock = null, TimeSpan delay = default, bool includeSampleTrips = true)
    {
        this.clock = clock ?? TimeProvider.System;
        this.delay = delay;
        if (!includeSampleTrips) return;
        var today = Today;
        Add("Lisbon", "PT", today.AddDays(12), today.AddDays(16), TripBudgetLevel.Medium, TripStatusDto.Ready, [1, 3, 7],
            "Ride tram 28 and try pastéis de nata in Belém.");
        Add("Kyoto", "JP", today.AddDays(45), today.AddDays(52), TripBudgetLevel.High, TripStatusDto.Draft, [3, 4, 8], null);
        Add("Marrakesh", "MA", today.AddDays(80), today.AddDays(84), TripBudgetLevel.Low, TripStatusDto.Draft, [1, 6], null);
        Add("Reykjavík", "IS", today.AddDays(-20), today.AddDays(-15), TripBudgetLevel.High, TripStatusDto.Ready, [4], "Northern lights tour.");
        // Ready trips already have a saved plan, like trips planned earlier with the real API.
        foreach (var trip in trips.Where(t => t.Status == TripStatusDto.Ready))
            Remember(trip.Id, itineraries[trip.Id] = new TripItineraryDto(nextItineraryId++, 1, IsSaved: true, SampleDays(trip), trip.DestinationName, trip.DestinationCountryCode));
    }

    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<PagedResult<TripSummaryDto>> GetTripsAsync(int page = 1, int pageSize = TripsApi.DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, TripsApi.MaximumPageSize);
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            var ordered = trips.OrderByDescending(t => t.StartDate).ThenByDescending(t => t.Id).ToList();
            return new PagedResult<TripSummaryDto>
            {
                Items = ordered.Skip((page - 1) * pageSize).Take(pageSize).Select(ToSummary).ToList(),
                Page = page,
                PageSize = pageSize,
                TotalCount = ordered.Count
            };
        }
    }

    public async Task<PagedResult<TripSummaryDto>> GetTripsAsync(TripListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.PageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.PageSize, TripsApi.MaximumPageSize);
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            var today = query.Today ?? Today;
            var matching = trips.Select(ToSummary).Where(t => TripListFilter.Matches(t, query.Search, query.When, today))
                .OrderByDescending(t => t.StartDate).ThenByDescending(t => t.Id).ToList();
            return new PagedResult<TripSummaryDto>
            {
                Items = matching.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToList(),
                Page = query.Page,
                PageSize = query.PageSize,
                TotalCount = matching.Count
            };
        }
    }

    public async Task<TripDetailDto> GetTripAsync(int id, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate) return Find(id);
    }

    public async Task<TripDetailDto> CreateTripAsync(TripRequest request, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        Validate(request, checkPastStart: true);
        lock (gate)
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var trip = Build(nextId++, request, TripStatusDto.Draft, now, now);
            trips.Add(trip);
            return trip;
        }
    }

    public async Task<TripDetailDto> SaveTripAsync(int id, TripRequest request, bool regenerate = true,
        CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        TripDetailDto saved;
        lock (gate)
        {
            var existing = Find(id);
            if (existing.Status == TripStatusDto.Generating)
                throw new TripsApiException("Wait for generation to finish before editing this trip.");
            Validate(request, checkPastStart: request.StartDate != existing.StartDate);
            saved = KeepFittingFlights(Build(id, request, existing.Status, existing.CreatedAtUtc, clock.GetUtcNow().UtcDateTime), existing);
            trips[trips.IndexOf(existing)] = saved;
        }
        if (!regenerate) return saved;
        // Like the API: the edits stay saved even when planning them fails.
        try
        {
            var generation = await GenerateItineraryAsync(id, cancellationToken);
            return await GetTripAsync(id, cancellationToken) with { Generation = generation };
        }
        catch (TripsApiException ex) when (ex is not TripChangesSavedException)
        {
            throw new TripChangesSavedException($"Your changes were saved. Regeneration failed: {ex.Message}");
        }
    }

    public async Task<TripDetailDto> SaveFlightsAsync(int id, TripFlightsRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            var existing = Find(id);
            if (existing.Status == TripStatusDto.Generating)
                throw new TripsApiException("Wait for planning to finish before changing your flights.");
            static TripFlightDto? Clean(TripFlightDto? flight) => flight is null ? null
                : flight with { FlightNumber = FlightRules.Normalize(flight.FlightNumber), Time = new TimeOnly(flight.Time.Hour, flight.Time.Minute) };
            var outbound = Clean(request.OutboundFlight);
            var back = Clean(request.ReturnFlight);
            if (outbound is not null && !FlightRules.IsValidNumber(outbound.FlightNumber)
                || back is not null && !FlightRules.IsValidNumber(back.FlightNumber))
                throw new TripsApiException(FlightRules.InvalidNumberMessage);
            if (FlightRules.Check(existing.StartDate, existing.EndDate, outbound, back) is { } problem)
                throw new TripsApiException(problem);
            foreach (var (direction, flight) in new[] { (FlightDirection.Outbound, outbound), (FlightDirection.Return, back) })
            {
                if (flight is not null) PutFlight(id, MyName, true, direction, flight);
                else if (FlightsOf(id).FirstOrDefault(f => f.IsMine && f.Direction == direction) is { } old) DropFlight(id, old);
            }
            return Find(id);
        }
    }

    // Everyone's flights, like the API: one each way per person, and the trip's arrival is the latest landing on the
    // first day and its departure the earliest departure on the last day.
    private readonly Dictionary<int, List<GroupFlightDto>> flights = [];
    private int nextFlightId = 1;
    private const string MyName = "You";

    public async Task<TripFlightsDto> GetFlightsAsync(int id, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate) return FlightsAnswer(Find(id));
    }

    public async Task<TripFlightsDto> AddFlightAsync(int id, AddFlightRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            var trip = Find(id);
            if (!trip.Role.CanEditPlan()) throw new TripsApiException("You can view this trip but not change it. Ask its owner for edit rights.");
            if (trip.Status == TripStatusDto.Generating) throw new TripsApiException("Wait for planning to finish before changing your flights.");
            if (!FlightRules.IsValidNumber(request.FlightNumber)) throw new TripsApiException(FlightRules.InvalidNumberMessage);
            var flight = request.Flight;
            var other = FlightsOf(id).FirstOrDefault(f => f.IsMine && f.Direction != request.Direction)?.Flight;
            var problem = request.Direction == FlightDirection.Outbound
                ? FlightRules.Check(trip.StartDate, trip.EndDate, flight, other)
                : FlightRules.Check(trip.StartDate, trip.EndDate, other, flight);
            if (problem is not null) throw new TripsApiException(problem);
            PutFlight(id, MyName, true, request.Direction, flight);
            return FlightsAnswer(Find(id));
        }
    }

    public async Task<TripFlightsDto> RemoveFlightAsync(int id, int flightId, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            var trip = Find(id);
            if (trip.Status == TripStatusDto.Generating) throw new TripsApiException("Wait for planning to finish before changing your flights.");
            var flight = FlightsOf(id).FirstOrDefault(f => f.Id == flightId)
                ?? throw new TripsApiException("This flight isn't on the trip any more.");
            if (!flight.IsMine) throw new TripsApiException("You can only remove your own flights.");
            DropFlight(id, flight);
            return FlightsAnswer(Find(id));
        }
    }

    /// <summary>A friend's flight on a trip, as if they had added it: sample data and tests.</summary>
    public void AddFriendFlight(int tripId, string name, FlightDirection direction, TripFlightDto flight)
    {
        lock (gate) PutFlight(tripId, name, false, direction, flight);
    }

    private List<GroupFlightDto> FlightsOf(int tripId) =>
        flights.TryGetValue(tripId, out var list) ? list : flights[tripId] = [];

    private TripFlightsDto FlightsAnswer(TripDetailDto trip) => new()
    {
        Flights = FlightsOf(trip.Id).OrderBy(f => f.Direction).ThenBy(f => f.Date).ThenBy(f => f.Time).ThenBy(f => f.Id).ToArray(),
        ArrivalTimeLocal = trip.ArrivalTimeLocal,
        DepartureTimeLocal = trip.DepartureTimeLocal,
        CanAdd = trip.Role.CanEditPlan()
    };

    private void PutFlight(int tripId, string name, bool mine, FlightDirection direction, TripFlightDto flight) =>
        ChangeFlights(tripId, direction, list =>
        {
            var old = list.FindIndex(f => f.AddedBy == name && f.IsMine == mine && f.Direction == direction);
            var row = new GroupFlightDto
            {
                Id = old >= 0 ? list[old].Id : nextFlightId++, Direction = direction, FlightNumber = FlightRules.Normalize(flight.FlightNumber),
                Date = flight.Date, Time = new TimeOnly(flight.Time.Hour, flight.Time.Minute), AddedBy = name, IsMine = mine
            };
            if (old >= 0) list[old] = row;
            else list.Add(row);
        });

    private void DropFlight(int tripId, GroupFlightDto flight) =>
        ChangeFlights(tripId, flight.Direction, list => list.RemoveAll(f => f.Id == flight.Id));

    // Only the way that changed is touched: while anyone flies that way the flights decide its time; when the last
    // flight that way goes, the time it had set goes with it and a time typed by hand stays.
    private void ChangeFlights(int tripId, FlightDirection direction, Action<List<GroupFlightDto>> change)
    {
        var trip = Find(tripId);
        var list = FlightsOf(tripId);
        var before = TimeFrom(trip, list, direction);
        change(list);
        var current = direction == FlightDirection.Outbound ? trip.ArrivalTimeLocal : trip.DepartureTimeLocal;
        var updated = list.Any(f => f.Direction == direction) ? TimeFrom(trip, list, direction)
            : before is not null && current == before ? null : current;
        var changed = direction == FlightDirection.Outbound ? trip with { ArrivalTimeLocal = updated } : trip with { DepartureTimeLocal = updated };
        trips[trips.IndexOf(trip)] = WithOwnerFlights(changed with { UpdatedAtUtc = clock.GetUtcNow().UtcDateTime });
    }

    private static TimeOnly? TimeFrom(TripDetailDto trip, IEnumerable<GroupFlightDto> list, FlightDirection direction)
    {
        var way = list.Where(f => f.Direction == direction).Select(f => f.Flight);
        return direction == FlightDirection.Outbound
            ? FlightRules.GroupArrivalTime(trip.StartDate, way)
            : FlightRules.GroupDepartureTime(trip.EndDate, way);
    }

    // The trip shows the traveller's own flights, as the API shows the owner's.
    private TripDetailDto WithOwnerFlights(TripDetailDto trip) => trip with
    {
        OutboundFlight = FlightsOf(trip.Id).FirstOrDefault(f => f.IsMine && f.Direction == FlightDirection.Outbound)?.Flight,
        ReturnFlight = FlightsOf(trip.Id).FirstOrDefault(f => f.IsMine && f.Direction == FlightDirection.Return)?.Flight
    };

    // Editing the trip keeps its flights, unless the new dates leave one outside the trip; a time only it had set goes.
    private TripDetailDto KeepFittingFlights(TripDetailDto saved, TripDetailDto existing)
    {
        var list = FlightsOf(saved.Id);
        var gone = list.Where(f => !FlightRules.Fits(saved.StartDate, saved.EndDate, f.Direction, f.Flight)).ToList();
        list.RemoveAll(gone.Contains);
        if (gone.Any(f => f.Direction == FlightDirection.Outbound && f.Time == saved.ArrivalTimeLocal))
            saved = saved with { ArrivalTimeLocal = TimeFrom(saved, list, FlightDirection.Outbound) };
        if (gone.Any(f => f.Direction == FlightDirection.Return && f.Time == saved.DepartureTimeLocal))
            saved = saved with { DepartureTimeLocal = TimeFrom(saved, list, FlightDirection.Return) };
        return WithOwnerFlights(saved);
    }

    public async Task DeleteTripAsync(int id, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            var trip = Find(id);
            if (trip.Status == TripStatusDto.Generating)
                throw new TripsApiException("Wait for generation to finish before deleting this trip.");
            trips.Remove(trip);
            itineraries.Remove(id);
            versions.Remove(id);
            expenses.Remove(id);
        }
    }

    public async Task<IReadOnlyList<InterestDto>> GetInterestsAsync(CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate) return [.. AllInterests];
    }

    public async Task<InterestDto> AddInterestAsync(string name, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        name = name.Trim();
        lock (gate)
        {
            if (AllInterests.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)) is { } existing)
                return existing;
            var added = new InterestDto(100 + ownInterests.Count, name, null);
            ownInterests.Add(added);
            return added;
        }
    }

    private readonly List<InterestDto> ownInterests = [];
    private IEnumerable<InterestDto> AllInterests => SampleInterests.Concat(ownInterests);

    public async Task<TripGenerationDto> GenerateItineraryAsync(int id, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        TripDetailDto trip;
        lock (gate)
        {
            trip = Find(id);
            if (trip.Status == TripStatusDto.Generating)
                throw new TripsApiException("This trip is already generating. Please wait for it to finish.");
            if (TripRules.StartsInThePast(trip.StartDate, clock))
                throw new TripsApiException("Check the trip dates and details before generating. The trip must start today or later.");
            SetStatus(id, TripStatusDto.Generating);
        }
        try
        {
            if (GenerationDelay > TimeSpan.Zero) await Task.Delay(GenerationDelay, clock, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            lock (gate) SetStatus(id, TripStatusDto.Failed);
            throw;
        }
        lock (gate)
        {
            if (FailNextGenerations > 0)
            {
                FailNextGenerations--;
                SetStatus(id, TripStatusDto.Failed);
                throw new TripsApiException("The itinerary service took too long to respond. Please try again.");
            }
            var revision = versions.TryGetValue(id, out var previous) ? previous.Max(v => v.Itinerary.RevisionNumber) + 1 : 1;
            var itinerary = new TripItineraryDto(nextItineraryId++, revision, IsSaved: false, SampleDays(trip), trip.DestinationName, trip.DestinationCountryCode);
            itineraries[id] = itinerary;
            Remember(id, itinerary);
            SetStatus(id, TripStatusDto.Ready);
            return new TripGenerationDto(revision, itinerary.ItineraryId, revision, TripStatusDto.Ready, itinerary.Days);
        }
    }

    /// <summary>Three made-up hotels for a planned trip with no place to stay (the offline demo has no Google).</summary>
    public async Task<StaySuggestionsDto> GetStaySuggestionsAsync(int id, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            var trip = Find(id);
            var stops = itineraries.GetValueOrDefault(id)?.Days.SelectMany(d => d.Stops).Count() ?? 0;
            if (stops == 0 || !string.IsNullOrWhiteSpace(trip.StayAddress)) return new() { Hotels = [], StopCount = stops };
            HotelSuggestionDto Hotel(string name, double rating, int reviews, string price, int nearby) => new()
            {
                Name = $"{name} {trip.DestinationName}", Address = $"Old town, {trip.DestinationName}", Rating = rating,
                RatingCount = reviews, PriceText = price, GoogleMapsUri = null, StopsNearby = Math.Min(nearby, stops),
                Latitude = 0, Longitude = 0
            };
            return new()
            {
                StopCount = stops,
                Hotels = [Hotel("Hotel Central", 4.6, 1840, "$$", stops), Hotel("Casa do Largo", 4.7, 612, "$$", stops - 1),
                    Hotel("Riverside Suites", 4.4, 2310, "$$$", stops - 2)]
            };
        }
    }

    public async Task<TripItineraryDto?> GetItineraryAsync(int id, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            Find(id);
            return itineraries.GetValueOrDefault(id);
        }
    }

    public async Task<TripItineraryDto> SaveItineraryAsync(int id, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            if (Find(id).Status == TripStatusDto.Generating)
                throw new TripsApiException("Wait for generation to finish before saving this trip.");
            if (!itineraries.TryGetValue(id, out var itinerary))
                throw new TripsApiException("This trip has no itinerary yet. Generate one first.");
            var saved = itineraries[id] = itinerary with { IsSaved = true };
            Remember(id, saved);
            return saved;
        }
    }

    public async Task<IReadOnlyList<ItineraryRevisionDto>> GetItineraryVersionsAsync(int id,
        CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            var trip = Find(id);
            var currentId = itineraries.GetValueOrDefault(id)?.ItineraryId;
            return versions.GetValueOrDefault(id, []).OrderByDescending(v => v.Itinerary.RevisionNumber).Select(v =>
            {
                var days = v.Itinerary.Days;
                var isCurrent = v.Itinerary.ItineraryId == currentId;
                return new ItineraryRevisionDto(v.Itinerary.ItineraryId, v.Itinerary.RevisionNumber, isCurrent,
                    v.Itinerary.IsSaved, v.CreatedAtUtc, days.Count == 0 ? null : days.Min(d => d.ItineraryDate),
                    days.Count == 0 ? null : days.Max(d => d.ItineraryDate), days.Count, days.Sum(d => d.Stops.Count),
                    !isCurrent && FitsDates(v.Itinerary, trip));
            }).ToList();
        }
    }

    public async Task<TripItineraryDto> RestoreItineraryAsync(int id, int itineraryId, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            var trip = Find(id);
            if (trip.Status == TripStatusDto.Generating)
                throw new TripsApiException("Wait for generation to finish before restoring a version.");
            var version = versions.GetValueOrDefault(id, []).FirstOrDefault(v => v.Itinerary.ItineraryId == itineraryId).Itinerary
                ?? throw new TripsApiException("This version of the plan wasn't found.");
            if (itineraries.GetValueOrDefault(id)?.ItineraryId == itineraryId) return version;
            if (!FitsDates(version, trip))
                throw new TripsApiException("This version was planned for different dates or destination. Change the trip's dates back to restore it, or plan the trip again.");
            itineraries[id] = version;
            SetStatus(id, TripStatusDto.Ready);
            return version;
        }
    }

    public async Task<TripItineraryDto> RemoveStopAsync(int id, int dayNumber, int sortOrder, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            Find(id);
            var plan = itineraries.GetValueOrDefault(id) ?? throw new TripsApiException("This trip has no itinerary yet. Generate one first.");
            var day = plan.Days.FirstOrDefault(d => d.DayNumber == dayNumber);
            if (day is null || day.Stops.All(s => s.SortOrder != sortOrder))
                throw new TripsApiException("This stop isn't in the plan any more.");
            if (day.Stops.Count == 1) throw new TripsApiException("A day needs at least one stop. Use Replan this day to change it.");
            return NewVersion(id, plan, day with { Stops = Renumber(day.Stops.Where(s => s.SortOrder != sortOrder)) });
        }
    }

    public async Task<TripItineraryDto> EditStopAsync(int id, int dayNumber, int sortOrder, EditStopRequest request,
        CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        var problems = new List<ValidationResult>();
        if (!Validator.TryValidateObject(request, new ValidationContext(request), problems, true))
            throw new TripsApiException(problems[0].ErrorMessage ?? "Check the times and cost, then try again.");
        lock (gate)
        {
            Find(id);
            var plan = itineraries.GetValueOrDefault(id) ?? throw new TripsApiException("This trip has no itinerary yet. Generate one first.");
            var day = plan.Days.FirstOrDefault(d => d.DayNumber == dayNumber);
            if (day is null || day.Stops.All(s => s.SortOrder != sortOrder)) throw new TripsApiException("This stop isn't in the plan any more.");
            var stops = day.Stops.Select(s => s.SortOrder != sortOrder ? s : s with
            {
                StartTimeLocal = request.StartTimeLocal, EndTimeLocal = request.EndTimeLocal,
                TimeSlot = request.StartTimeLocal is { } start
                    ? start.Hour < 12 ? ItineraryTimeSlot.Morning : start.Hour < 18 ? ItineraryTimeSlot.Afternoon : ItineraryTimeSlot.Evening
                    : s.TimeSlot,
                EstimatedCost = request.EstimatedCost,
                UserNote = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim()
            }).ToArray();
            if (stops.All(s => s.StartTimeLocal is not null))
                stops = stops.OrderBy(s => s.StartTimeLocal).Select((s, i) => s with { SortOrder = i + 1 }).ToArray();
            return NewVersion(id, plan, day with { Stops = stops });
        }
    }

    private readonly Dictionary<int, List<TripExpenseDto>> expenses = [];
    private int nextExpenseId = 1;

    public async Task<IReadOnlyList<TripExpenseDto>?> GetExpensesAsync(int id, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            Find(id);
            return expenses.GetValueOrDefault(id, []).OrderBy(x => x.SpentOn).ThenBy(x => x.Id).ToArray();
        }
    }

    public async Task<TripExpenseDto> AddExpenseAsync(int id, AddExpenseRequest request, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        var problems = new List<ValidationResult>();
        if (!Validator.TryValidateObject(request, new ValidationContext(request), problems, true))
            throw new TripsApiException(problems[0].ErrorMessage ?? "Check the amount and date, then try again.");
        lock (gate)
        {
            var trip = Find(id);
            if (!AddExpenseRequest.IsAroundTrip(request.SpentOn, trip.StartDate, trip.EndDate))
                throw new TripsApiException("Pick a date around the trip.");
            var list = expenses.TryGetValue(id, out var existing) ? existing : expenses[id] = [];
            if (list.Count >= AddExpenseRequest.MaximumExpensesPerTrip)
                throw new TripsApiException($"A trip can have at most {AddExpenseRequest.MaximumExpensesPerTrip} expenses.");
            var expense = new TripExpenseDto(nextExpenseId++, string.Join(' ', request.Description.Split(' ', StringSplitOptions.RemoveEmptyEntries)),
                request.Amount, request.CurrencyCode, request.Category, request.SpentOn);
            list.Add(expense);
            return expense;
        }
    }

    public async Task DeleteExpenseAsync(int id, int expenseId, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            Find(id);
            expenses.GetValueOrDefault(id)?.RemoveAll(x => x.Id == expenseId);
        }
    }

    // Planning with friends, offline: the signed-in traveller owns every trip here, so invites only bring them back to it.
    public const string FakeUserId = "fake-you";
    private readonly Dictionary<int, List<TripMemberDto>> members = [];
    private readonly Dictionary<string, (int TripId, TripRole Role)> invites = [];

    /// <summary>For tests and screenshots: shows the trip as one a friend shared, with this role.</summary>
    public void ShareAs(int id, TripRole role, string ownerName)
    {
        lock (gate)
        {
            var index = trips.FindIndex(t => t.Id == id);
            if (index < 0) throw new TripsApiException("Trip not found.");
            trips[index] = trips[index] with { Role = role, OwnerName = role == TripRole.Owner ? null : ownerName };
        }
    }

    public async Task<IReadOnlyList<TripMemberDto>?> GetMembersAsync(int id, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            var trip = Find(id);
            var you = new TripMemberDto(FakeUserId, "You", trip.Role, true);
            var owner = trip.Role == TripRole.Owner ? you : new TripMemberDto("fake-owner", trip.OwnerName ?? "Your friend", TripRole.Owner, false);
            var list = new List<TripMemberDto> { owner };
            if (trip.Role != TripRole.Owner) list.Add(you);
            list.AddRange(members.GetValueOrDefault(id, []));
            return list;
        }
    }

    /// <summary>For tests: a friend on the trip, as if they had joined with an invite.</summary>
    public void AddMember(int id, TripMemberDto member)
    {
        lock (gate)
        {
            Find(id);
            (members.TryGetValue(id, out var list) ? list : members[id] = []).Add(member);
        }
    }

    public async Task<TripInviteDto> CreateInviteAsync(int id, TripRole role, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            if (Find(id).Role != TripRole.Owner) throw new TripsApiException("Only the trip's owner can do this.");
            const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
            var code = TripSharing.ReadCode(System.Security.Cryptography.RandomNumberGenerator.GetString(alphabet, 16))!;
            invites[code] = (id, role);
            return new TripInviteDto(code, role, clock.GetUtcNow().UtcDateTime + TripSharing.InviteLifetime);
        }
    }

    public async Task StopInvitesAsync(int id, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate)
            foreach (var code in invites.Where(i => i.Value.TripId == id).Select(i => i.Key).ToArray()) invites.Remove(code);
    }

    public async Task<TripMemberDto> ChangeMemberRoleAsync(int id, string userId, TripRole role, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            var list = members.GetValueOrDefault(id) ?? [];
            var index = list.FindIndex(m => m.UserId == userId);
            if (index < 0) throw new TripsApiException("This friend isn't on the trip any more.");
            return list[index] = list[index] with { Role = role };
        }
    }

    public async Task RemoveMemberAsync(int id, string userId, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            if (userId is "me" or FakeUserId)
            {
                // Leaving a shared trip: it's gone from the list.
                if (Find(id).Role == TripRole.Owner) throw new TripsApiException("The owner can't leave their own trip. Delete it instead.");
                trips.RemoveAll(t => t.Id == id);
                return;
            }
            members.GetValueOrDefault(id)?.RemoveAll(m => m.UserId == userId);
        }
    }

    public async Task<JoinedTripDto> AcceptInviteAsync(string code, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        if (TripSharing.ReadCode(code) is not { } read)
            throw new TripsApiException("That doesn't look like an invite code. It has 16 letters and numbers.");
        lock (gate)
        {
            if (!invites.TryGetValue(read, out var invite) || trips.All(t => t.Id != invite.TripId))
                throw new TripsApiException("This invite isn't valid any more. Ask your friend for a new one.");
            var trip = Find(invite.TripId);
            return new JoinedTripDto(trip.Id, trip.DestinationName, trip.Role);
        }
    }

    public async Task<TripItineraryDto> MoveStopAsync(int id, int dayNumber, int sortOrder, int offset, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        lock (gate)
        {
            Find(id);
            var plan = itineraries.GetValueOrDefault(id) ?? throw new TripsApiException("This trip has no itinerary yet. Generate one first.");
            var day = plan.Days.FirstOrDefault(d => d.DayNumber == dayNumber);
            var stops = day?.Stops.OrderBy(s => s.SortOrder).ToList();
            var from = stops?.FindIndex(s => s.SortOrder == sortOrder) ?? -1;
            if (day is null || from < 0) throw new TripsApiException("This stop isn't in the plan any more.");
            var to = from + offset;
            if (offset is not (-1 or 1) || to < 0 || to >= stops!.Count)
                throw new TripsApiException(offset < 0 ? "This is already the first stop of the day." : "This is already the last stop of the day.");
            // Each position keeps its time and part of the day; the stops swap places.
            var (a, b) = (stops[from], stops[to]);
            stops[from] = b with { SortOrder = a.SortOrder, TimeSlot = a.TimeSlot, StartTimeLocal = a.StartTimeLocal, EndTimeLocal = a.EndTimeLocal };
            stops[to] = a with { SortOrder = b.SortOrder, TimeSlot = b.TimeSlot, StartTimeLocal = b.StartTimeLocal, EndTimeLocal = b.EndTimeLocal };
            return NewVersion(id, plan, day with { Stops = stops });
        }
    }

    public async Task<TripItineraryDto> AddStopAsync(int id, int dayNumber, AddStopRequest request, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        var problems = new List<ValidationResult>();
        if (!Validator.TryValidateObject(request, new ValidationContext(request), problems, true))
            throw new TripsApiException(problems[0].ErrorMessage ?? "Check the stop, then try again.");
        lock (gate)
        {
            Find(id);
            var plan = itineraries.GetValueOrDefault(id) ?? throw new TripsApiException("This trip has no itinerary yet. Generate one first.");
            var day = plan.Days.FirstOrDefault(d => d.DayNumber == dayNumber) ?? throw new TripsApiException("This day isn't in the plan any more.");
            if (day.Stops.Count >= AddStopRequest.MaximumStopsPerDay)
                throw new TripsApiException($"A day can have at most {AddStopRequest.MaximumStopsPerDay} stops.");
            var start = request.StartTimeLocal;
            var end = request.EndTimeLocal ?? start?.AddHours(1);
            var stops = day.Stops.OrderBy(s => s.SortOrder).ToList();
            var added = new ItineraryStopDto
            {
                SortOrder = 0, DisplayName = string.Join(' ', request.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries)),
                TimeSlot = start is { } at
                    ? at.Hour < 12 ? ItineraryTimeSlot.Morning : at.Hour < 18 ? ItineraryTimeSlot.Afternoon : ItineraryTimeSlot.Evening
                    : stops.LastOrDefault()?.TimeSlot ?? ItineraryTimeSlot.Afternoon,
                StartTimeLocal = start, EndTimeLocal = start is null ? null : end, Category = null, ShortDescription = null,
                DisplayAddress = null, DisplayLatitude = null, DisplayLongitude = null, EstimatedCost = request.EstimatedCost,
                CurrencyCode = request.EstimatedCost is > 0 ? stops.Select(s => s.CurrencyCode).FirstOrDefault(c => c is not null) : null,
                EstimatedVisitMinutes = 60, TravelMinutesFromPrevious = null,
                UserNote = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim()
            };
            var index = start is { } time
                ? stops.FindLastIndex(s => s.StartTimeLocal is { } other ? other <= time : s.TimeSlot <= added.TimeSlot) + 1
                : stops.Count;
            stops.Insert(index, added);
            return NewVersion(id, plan, day with { Stops = stops.Select((s, i) => s with { SortOrder = i + 1 }).ToArray() });
        }
    }

    public async Task<TripGenerationDto> ReplanDayAsync(int id, int dayNumber, string? note, CancellationToken cancellationToken = default)
    {
        await PauseAsync(cancellationToken);
        if (GenerationDelay > TimeSpan.Zero) await Task.Delay(GenerationDelay, clock, cancellationToken);
        lock (gate)
        {
            var trip = Find(id);
            var plan = itineraries.GetValueOrDefault(id) ?? throw new TripsApiException("This trip has no itinerary yet. Generate one first.");
            var day = plan.Days.FirstOrDefault(d => d.DayNumber == dayNumber) ?? throw new TripsApiException("This day isn't part of the plan.");
            if (FailNextGenerations > 0)
            {
                FailNextGenerations--;
                throw new TripsApiException("Your plan wasn't changed. The itinerary service took too long to respond. Please try again.");
            }
            // A different set of sample stops for this day, in reverse order.
            var sample = SampleDays(trip);
            var other = sample[(dayNumber) % sample.Count];
            var changed = NewVersion(id, plan, day with
            {
                Theme = other.Theme,
                Stops = Renumber(other.Stops.Reverse().Select((s, i) => s with { SortOrder = i + 1 }))
            });
            return new TripGenerationDto(changed.RevisionNumber, changed.ItineraryId, changed.RevisionNumber, TripStatusDto.Ready, changed.Days);
        }
    }

    // The current plan with one day replaced, as a new current version of the same saved state.
    private TripItineraryDto NewVersion(int id, TripItineraryDto plan, ItineraryDayDto changedDay)
    {
        var revision = versions.GetValueOrDefault(id, []).Max(v => v.Itinerary.RevisionNumber) + 1;
        var changed = plan with
        {
            ItineraryId = nextItineraryId++, RevisionNumber = revision,
            Days = plan.Days.Select(d => d.DayNumber == changedDay.DayNumber ? changedDay : d).ToArray()
        };
        itineraries[id] = changed;
        Remember(id, changed);
        return changed;
    }

    private static ItineraryStopDto[] Renumber(IEnumerable<ItineraryStopDto> stops) =>
        stops.OrderBy(s => s.SortOrder).Select((s, i) => s with { SortOrder = i + 1, TravelMinutesFromPrevious = i == 0 ? 0 : s.TravelMinutesFromPrevious }).ToArray();

    // Like the API: a version fits when it has one day for each date of the trip.
    private static bool FitsDates(TripItineraryDto itinerary, TripDetailDto trip) =>
        string.Equals(itinerary.PlannedDestination, trip.DestinationName, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(itinerary.PlannedCountryCode, trip.DestinationCountryCode, StringComparison.OrdinalIgnoreCase) &&
        itinerary.Days.Count == trip.EndDate.DayNumber - trip.StartDate.DayNumber + 1
        && itinerary.Days.Min(d => d.ItineraryDate) == trip.StartDate && itinerary.Days.Max(d => d.ItineraryDate) == trip.EndDate;

    private void Remember(int tripId, TripItineraryDto itinerary)
    {
        if (!versions.TryGetValue(tripId, out var list)) versions[tripId] = list = [];
        var index = list.FindIndex(v => v.Itinerary.ItineraryId == itinerary.ItineraryId);
        if (index >= 0) list[index] = (itinerary, list[index].CreatedAtUtc);
        else list.Add((itinerary, clock.GetUtcNow().UtcDateTime));
    }

    private void SetStatus(int id, TripStatusDto status)
    {
        var index = trips.FindIndex(t => t.Id == id);
        if (index >= 0) trips[index] = trips[index] with { Status = status, UpdatedAtUtc = clock.GetUtcNow().UtcDateTime };
    }

    // City centres of the sample trips, so their stops show on the trip map. Other destinations have no coordinates.
    private static readonly Dictionary<string, (double Latitude, double Longitude)> SampleCentres = new()
    {
        ["Lisbon"] = (38.7139, -9.1394), ["Kyoto"] = (35.0116, 135.7681),
        ["Marrakesh"] = (31.6295, -7.9811), ["Reykjavík"] = (64.1355, -21.8954)
    };

    // Each sample place keeps its own made-up spot, up to about 2 km from the centre.
    private static (double? Latitude, double? Longitude) SampleSpot(string city, int idea)
    {
        if (!SampleCentres.TryGetValue(city, out var centre)) return (null, null);
        var angle = idea * 2.4;
        var distance = 0.006 + idea % 4 * 0.004;
        return (Math.Round(centre.Latitude + distance * Math.Sin(angle), 6), Math.Round(centre.Longitude + distance * Math.Cos(angle), 6));
    }

    // Plausible stops built from the trip's interests: three or four per day, morning to evening, with costs.
    private static IReadOnlyList<ItineraryDayDto> SampleDays(TripDetailDto trip)
    {
        var city = trip.DestinationName;
        var ideas = trip.Interests.Select(i => i.Name).DefaultIfEmpty("History")
            .SelectMany(name => SampleStops(name, city)).ToArray();
        var factor = trip.BudgetLevel switch { TripBudgetLevel.Low => 0.5m, TripBudgetLevel.High => 2.5m, _ => 1m };
        var dayCount = trip.EndDate.DayNumber - trip.StartDate.DayNumber + 1;
        var next = 0;
        return Enumerable.Range(0, dayCount).Select(index =>
        {
            var count = index % 2 == 0 ? 4 : 3;
            var slots = count == 4
                ? new[] { (ItineraryTimeSlot.Morning, 9), (ItineraryTimeSlot.Afternoon, 12), (ItineraryTimeSlot.Afternoon, 15), (ItineraryTimeSlot.Evening, 19) }
                : new[] { (ItineraryTimeSlot.Morning, 10), (ItineraryTimeSlot.Afternoon, 14), (ItineraryTimeSlot.Evening, 19) };
            return new ItineraryDayDto
            {
                DayNumber = index + 1,
                ItineraryDate = trip.StartDate.AddDays(index),
                Theme = index == 0 ? $"First look at {city}" : $"More of {city}",
                Notes = "Sample plan: check opening hours and prices before you go.",
                Stops = slots.Select((slot, order) =>
                {
                    var position = next++ % ideas.Length;
                    var idea = ideas[position];
                    var spot = SampleSpot(city, position);
                    return new ItineraryStopDto
                    {
                        SortOrder = order + 1,
                        TimeSlot = slot.Item1,
                        StartTimeLocal = new TimeOnly(slot.Item2, 0),
                        EndTimeLocal = new TimeOnly(slot.Item2 + 1, 30),
                        DisplayName = idea.Name,
                        Category = idea.Category,
                        ShortDescription = idea.Description,
                        DisplayAddress = $"{city} city centre",
                        DisplayLatitude = spot.Latitude,
                        DisplayLongitude = spot.Longitude,
                        EstimatedCost = idea.Cost * factor,
                        CurrencyCode = "USD",
                        EstimatedVisitMinutes = 90,
                        TravelMinutesFromPrevious = order == 0 ? 0 : 20,
                        OpeningHours = SampleHours(idea.Category)
                    };
                }).ToArray()
            };
        }).ToArray();
    }

    private static readonly string[] WeekDays = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];

    // Weekly hours like Google Places writes them, for indoor places. Museums and galleries close on Mondays.
    private static IReadOnlyList<string>? SampleHours(string category) => category switch
    {
        "Museum" or "Gallery" => WeekDays.Select(day => day == "Monday" ? "Monday: Closed" : $"{day}: 10:00 AM – 6:00 PM").ToArray(),
        "Food market" => WeekDays.Select(day => day == "Sunday" ? "Sunday: Closed" : $"{day}: 8:00 AM – 2:00 PM").ToArray(),
        "Restaurant" or "Bar" => WeekDays.Select(day => $"{day}: 12:00 PM – 11:30 PM").ToArray(),
        "Landmark" => WeekDays.Select(day => $"{day}: 9:30 AM – 7:00 PM").ToArray(),
        _ => null
    };

    private static IEnumerable<(string Name, string Category, string Description, decimal Cost)> SampleStops(string interest, string city) =>
        interest switch
        {
            "Food" => [($"{city} central market", "Food market", "Graze through local stalls and try the regional specialities.", 15m),
                       ($"Family-run bistro in {city}", "Restaurant", "A long, relaxed meal of classic local dishes.", 35m)],
            "Museums" => [($"{city} National Museum", "Museum", "The city's main collection, from early history to today.", 12m)],
            "History" => [($"{city} Old Town", "Historic district", "Wander the oldest streets, squares and churches on foot.", 0m),
                          ($"{city} Castle", "Landmark", "Fortress walls with sweeping views over the rooftops.", 10m)],
            "Nature" => [($"{city} Botanical Garden", "Park", "Shaded paths, glasshouses and quiet corners.", 5m),
                         ($"{city} viewpoint", "Viewpoint", "A short climb to the best panorama in town.", 0m)],
            "Nightlife" => [($"Live music bar in {city}", "Bar", "Local bands and a lively crowd after dark.", 20m)],
            "Shopping" => [($"{city} shopping street", "Shopping", "Boutiques, crafts and souvenirs along the main street.", 0m)],
            "Beaches" => [($"{city} beachfront", "Beach", "Sand, sea breeze and a waterfront promenade.", 0m)],
            "Art" => [($"{city} Contemporary Art Gallery", "Gallery", "Rotating exhibitions from local and international artists.", 8m)],
            _ => [($"{city} landmark", "Sightseeing", $"A highlight for {interest.ToLowerInvariant()} lovers.", 10m)]
        };

    private void Add(string destination, string country, DateOnly start, DateOnly end, TripBudgetLevel budget,
        TripStatusDto status, int[] interestIds, string? notes)
    {
        var request = new TripRequest
        {
            DestinationName = destination, DestinationCountryCode = country, StartDate = start, EndDate = end,
            BudgetLevel = budget, InterestIds = interestIds, Notes = notes
        };
        var now = clock.GetUtcNow().UtcDateTime;
        trips.Add(Build(nextId++, request, status, now, now));
    }

    private TripDetailDto Find(int id) =>
        trips.FirstOrDefault(t => t.Id == id) ?? throw new TripsApiException("Trip not found.");

    private void Validate(TripRequest request, bool checkPastStart)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(request, new ValidationContext(request), results, validateAllProperties: true);
        var messages = results.Select(r => r.ErrorMessage).OfType<string>().ToList();
        if (checkPastStart && request.StartDate != default && TripRules.StartsInThePast(request.StartDate, clock))
            messages.Add(TripRules.PastStartMessage);
        var unknown = (request.InterestIds ?? []).Where(id => AllInterests.All(i => i.Id != id)).ToArray();
        if (unknown.Length > 0) messages.Add($"Unknown interest IDs: {string.Join(", ", unknown)}.");
        if (messages.Count > 0) throw new TripsApiException(string.Join(" ", messages.Distinct()));
    }

    private TripDetailDto Build(int id, TripRequest request, TripStatusDto status, DateTime createdAtUtc, DateTime updatedAtUtc) => new()
    {
        Id = id,
        DestinationName = request.DestinationName.Trim(),
        DestinationCountryCode = request.DestinationCountryCode,
        StartDate = request.StartDate,
        EndDate = request.EndDate,
        BudgetLevel = request.BudgetLevel,
        Status = status,
        Interests = AllInterests.Where(i => request.InterestIds.Contains(i.Id)).ToList(),
        Notes = request.Notes,
        StayAddress = request.StayAddress,
        ArrivalTimeLocal = request.ArrivalTimeLocal,
        DepartureTimeLocal = request.DepartureTimeLocal,
        MustSeePlaces = StayRules.CleanPlaces(request.MustSeePlaces),
        CreatedAtUtc = createdAtUtc,
        UpdatedAtUtc = updatedAtUtc
    };

    private static TripSummaryDto ToSummary(TripDetailDto trip) => new()
    {
        Id = trip.Id,
        DestinationName = trip.DestinationName,
        DestinationCountryCode = trip.DestinationCountryCode,
        StartDate = trip.StartDate,
        EndDate = trip.EndDate,
        BudgetLevel = trip.BudgetLevel,
        Status = trip.Status,
        Interests = trip.Interests.Select(i => i.Name).ToList(),
        UpdatedAtUtc = trip.UpdatedAtUtc,
        Role = trip.Role,
        OwnerName = trip.OwnerName
    };

    private Task PauseAsync(CancellationToken cancellationToken) =>
        delay > TimeSpan.Zero ? Task.Delay(delay, clock, cancellationToken) : Task.CompletedTask;
}
