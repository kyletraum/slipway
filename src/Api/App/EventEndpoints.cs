using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Slipway.Domain;
using Slipway.Infrastructure;

namespace Slipway.Api;

static class EventEndpoints
{
    const int DefaultLimit = 100, MaxLimit = 1000;

    /// <summary>
    /// How many events a demo holds before its guests may add no more. Each guest is limited too, but
    /// there can be any number of them. No more than the page lists, or late-dated events would push
    /// the sample ones out of everybody's sight.
    /// </summary>
    public const int DemoCapacity = DefaultLimit;
    const string DemoCapacityLock = "demo-event-capacity";

    public static void MapEventApi(this RouteGroupBuilder v1)
    {
        var events = v1.MapGroup("/events").WithTags("Events")
            .AllowRoles(Access.AnyRole);
        // Not a demo's visitors, until they have confirmed an address.
        UserRole[] mayChange = [UserRole.Guest, UserRole.Member, UserRole.Admin];
        events.MapGet("/", ListEvents).WithName("ListEvents").ProducesValidationProblem(Endpoints.Unprocessable422);
        events.MapPost("/", CreateEvent).WithName("CreateEvent").AllowRoles(mayChange).ProducesProblem(StatusCodes.Status409Conflict).ProducesValidationProblem(Endpoints.Unprocessable422);
        events.MapPut("/{id:guid}", UpdateEvent).WithName("UpdateEvent").AllowRoles(mayChange).ProducesValidationProblem(Endpoints.Unprocessable422);
    }

    /// <summary>The latest first, so what the limit leaves out is the oldest.</summary>
    static async Task<Results<Ok<List<EventResponse>>, ProblemHttpResult>> ListEvents(SlipwayDbContext db, CancellationToken ct, int? limit = null)
    {
        var take = limit ?? DefaultLimit;
        if (take is < 1 or > MaxLimit)
            return Endpoints.Unprocessable(new() { ["limit"] = [$"Between 1 and {MaxLimit}."] });
        var rows = await db.Events.AsNoTracking()
            .OrderByDescending(e => e.StartsAt).ThenBy(e => e.Id).Take(take).ToListAsync(ct);
        return TypedResults.Ok(rows.Select(ToResponse).ToList());
    }

    static async Task<Results<Created<EventResponse>, ProblemHttpResult>> CreateEvent(
        EventRequest request, SlipwayDbContext db, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        if (Errors(request) is { Count: > 0 } errors) return Endpoints.Unprocessable(errors);
        var now = clock.GetUtcNow();
        var created = new Event { Id = Guid.CreateVersion7(now), Title = "", CreatedAt = now };
        Apply(request, created, now);
        if (!http.User.IsInRole(nameof(UserRole.Guest)))
        {
            db.Events.Add(created);
            await db.SaveChangesAsync(ct);
        }
        else if (!await AddWithinCapacityAsync(created, db, ct))
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: ProblemTitles.DemoFull);
        return TypedResults.Created($"/api/v1/events/{created.Id}", ToResponse(created));
    }

    /// <summary>
    /// One guest's event at a time, from the count to the save. Otherwise several sent at the same moment
    /// would each find room for one more.
    /// </summary>
    static Task<bool> AddWithinCapacityAsync(Event created, SlipwayDbContext db, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear(); // a retry begins again
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext({DemoCapacityLock}))", ct);
            if (await db.Events.CountAsync(ct) >= DemoCapacity)
                return false;
            db.Events.Add(created);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return true;
        });

    static async Task<Results<Ok<EventResponse>, NotFound, ProblemHttpResult>> UpdateEvent(
        Guid id, EventRequest request, SlipwayDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (Errors(request) is { Count: > 0 } errors) return Endpoints.Unprocessable(errors);
        if (await db.Events.SingleOrDefaultAsync(e => e.Id == id, ct) is not { } existing)
            return TypedResults.NotFound();
        Apply(request, existing, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(ToResponse(existing));
    }

    static Dictionary<string, string[]> Errors(EventRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (HasNul(request.Title))
            errors["title"] = [NulRefused];
        else if (Trimmed(request.Title) is not { Length: <= Event.MaxTitle })
            errors["title"] = [$"Required, at most {Event.MaxTitle} characters."];
        if (request.StartsAt == default)
            errors["startsAt"] = ["Required."];
        if (HasNul(request.Location))
            errors["location"] = [NulRefused];
        else if (Trimmed(request.Location) is { Length: > Event.MaxLocation })
            errors["location"] = [$"At most {Event.MaxLocation} characters."];
        if (HasNul(request.Description))
            errors["description"] = [NulRefused];
        else if (Trimmed(request.Description) is { Length: > Event.MaxDescription })
            errors["description"] = [$"At most {Event.MaxDescription} characters."];
        return errors;
    }

    static void Apply(EventRequest request, Event to, DateTimeOffset now)
    {
        to.Title = Trimmed(request.Title)!;
        to.StartsAt = request.StartsAt.ToUniversalTime(); // timestamptz takes offset zero only
        to.Location = Trimmed(request.Location);
        to.Description = Trimmed(request.Description);
        to.UpdatedAt = now;
    }

    const string NulRefused = "Must not contain a NUL character.";

    /// <summary>JSON can carry a NUL; PostgreSQL's text cannot, and would fail the write.</summary>
    static bool HasNul(string? text) => text?.Contains('\0') is true;

    static string? Trimmed(string? text) => text?.Trim() is { Length: > 0 } trimmed ? trimmed : null;

    static EventResponse ToResponse(Event e) => new(e.Id, e.Title, e.StartsAt, e.Location, e.Description, e.UpdatedAt);
}
