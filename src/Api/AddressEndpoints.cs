using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slipway.Domain;
using Slipway.Infrastructure;
using Slipway.Naming;

namespace Slipway.Api;

/// <summary>
/// A person's own email addresses. Each is confirmed by a link sent to it, and is good for nothing before that.
/// </summary>
static class AddressEndpoints
{
    static readonly TimeSpan LinkLifetime = TimeSpan.FromHours(1);

    /// <summary>What the page looks for after the <c>#</c>.</summary>
    public const string LinkAction = "confirm-address";

    public static void MapAddressApi(this RouteGroupBuilder v1)
    {
        // Not visitors: a demo's visitor has no account to keep.
        var mine = v1.MapGroup("/addresses").WithTags("Addresses").AllowRoles(UserRole.Member, UserRole.Admin);
        mine.MapGet("/", List).WithName("ListAddresses");
        mine.MapPost("/", Add).WithName("AddAddress")
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesValidationProblem(Endpoints.Unprocessable422)
            .ProducesProblem(StatusCodes.Status429TooManyRequests).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        mine.MapPost("/{id:guid}/link", SendLinkAgain).WithName("SendAddressLink")
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesValidationProblem(Endpoints.Unprocessable422)
            .ProducesProblem(StatusCodes.Status429TooManyRequests).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        mine.MapPost("/{id:guid}/main", MakeMain).WithName("MakeMainAddress").ProducesProblem(StatusCodes.Status409Conflict);
        mine.MapPost("/{id:guid}/remove", Remove).WithName("RemoveAddress")
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // Without a session, because people read their email on another device. The secret is what allows it.
        v1.MapPost("/addresses/confirm", Confirm).WithTags("Addresses").WithName("ConfirmAddress")
            .AllowAnonymous().WithMetadata(new CsrfTokens.Exempt()).RequireRateLimiting(SignInRateLimit.Policy)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }

    static async Task<Ok<AddressesResponse>> List(SlipwayDbContext db, UserManager<SlipwayUser> users, IMailer mailer, HttpContext http, CancellationToken ct)
    {
        var me = users.GetUserId(http.User);
        var rows = await db.PersonAddresses.AsNoTracking().Where(a => a.UserId == me).OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).ToListAsync(ct);
        return TypedResults.Ok(new AddressesResponse(mailer.IsOn, rows.Select(ToResponse).ToList()));
    }

    static async Task<Results<Ok<AddressResponse>, ProblemHttpResult>> Add(
        AddAddressRequest request, SlipwayDbContext db, SignInManager<SlipwayUser> signIn, UserManager<SlipwayUser> users,
        IMailer mailer, MailLimit limit, IConfiguration config, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        if (!mailer.IsOn)
            return Conflict(ProblemTitles.EmailIsOff);
        var address = request.Address?.Trim();
        if (!Mail.IsAddress(address))
            return Endpoints.Unprocessable(new() { ["address"] = ["Enter one email address, such as name@example.com."] });
        var (person, refused) = await PasskeyCheck.VerifyAsync(request.Credential, signIn, users, http);
        if (person is null)
            return refused!;

        var normalized = PersonAddress.Normalize(address!);
        // Asked before the email goes out, and again when it is saved.
        if (Refusal(await db.PersonAddresses.AsNoTracking().Where(a => a.UserId == person.Id).ToListAsync(ct), normalized) is { } no)
            return Conflict(no);
        // That somebody else has confirmed it is not said here. Only whoever reads its mail finds out, from the link.
        var (link, failed) = await SendLinkAsync(address!, normalized, person, mailer, limit, config, clock, http, ct);
        if (link is null)
            return failed!;

        PersonAddress? saved = null;
        no = await OneAtATimeAsync(db, person.Id, async () =>
        {
            var mine = await db.PersonAddresses.Where(a => a.UserId == person.Id).ToListAsync(ct);
            if (Refusal(mine, normalized) is { } full)
                return full;
            saved = mine.SingleOrDefault(a => a.Normalized == normalized);
            if (saved is null)
            {
                var now = clock.GetUtcNow();
                saved = new() { Id = Guid.CreateVersion7(now), UserId = person.Id, Address = address!, Normalized = normalized, CreatedAt = now };
                db.PersonAddresses.Add(saved);
            }
            (saved.LinkSha256, saved.LinkExpiresAt) = (link.Hash, link.ExpiresAt);
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);
        return no is null ? TypedResults.Ok(ToResponse(saved!)) : Conflict(no);

        static string? Refusal(List<PersonAddress> mine, string normalized) =>
            mine.SingleOrDefault(a => a.Normalized == normalized) is { } there
                ? there.ConfirmedAt is null ? null : ProblemTitles.AddressConfirmedAlready // not confirmed: a new link
                : mine.Count >= PersonAddress.MostPerPerson ? ProblemTitles.TooManyAddresses : null;
    }

    static async Task<Results<NoContent, NotFound, ProblemHttpResult>> SendLinkAgain(
        Guid id, SlipwayDbContext db, UserManager<SlipwayUser> users, IMailer mailer, MailLimit limit, IConfiguration config,
        TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        if (!mailer.IsOn)
            return Conflict(ProblemTitles.EmailIsOff);
        var person = await users.GetUserAsync(http.User);
        if (person is null || await db.PersonAddresses.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id && a.UserId == person.Id, ct) is not { } row)
            return TypedResults.NotFound();
        if (row.ConfirmedAt is not null)
            return Conflict(ProblemTitles.AddressConfirmedAlready);
        var (link, failed) = await SendLinkAsync(row.Address, row.Normalized, person, mailer, limit, config, clock, http, ct);
        if (link is null)
            return failed!;
        // The last link stops working here. One pressed in the meantime has confirmed the address, and that stands.
        await db.PersonAddresses.Where(a => a.Id == id && a.ConfirmedAt == null).ExecuteUpdateAsync(
            set => set.SetProperty(a => a.LinkSha256, link.Hash).SetProperty(a => a.LinkExpiresAt, link.ExpiresAt), ct);
        return TypedResults.NoContent();
    }

    sealed record Link(string Hash, DateTimeOffset ExpiresAt);

    /// <summary>Sent first and saved after, so that a mail server that is down leaves nothing half done.</summary>
    static async Task<(Link? Link, ProblemHttpResult? Failed)> SendLinkAsync(
        string address, string normalized, SlipwayUser person, IMailer mailer, MailLimit limit, IConfiguration config,
        TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        if (!limit.Allows(person.Id, normalized))
        {
            Refusals.Count(http, RefusalReason.TooMany);
            return (null, TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: ProblemTitles.TooManyEmails));
        }
        var secret = EmailedLink.NewSecret();
        var link = new Link(EmailedLink.Hash(secret), clock.GetUtcNow() + LinkLifetime);
        var outcome = await mailer.SendAsync(new(address, $"Confirm your email address for {AppNames.Title}", $"""
            {person.UserName} wants to add this address to their account at {AppNames.Title}.

            If that is you, open this link and press the button. It works once, for an hour.

            {EmailedLink.To(config, LinkAction, secret)}

            If it is not you, do nothing. The address is not added.

            """), ct);
        return outcome switch
        {
            MailOutcome.Sent => (link, null),
            MailOutcome.Refused => (null, Endpoints.Unprocessable(new() { ["address"] = ["That address does not accept email. Check it for a mistake."] })),
            _ => (null, TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: ProblemTitles.EmailFailed)),
        };
    }

    static async Task<Results<Ok<AddressConfirmedResponse>, ProblemHttpResult>> Confirm(
        ConfirmAddressRequest request, SlipwayDbContext db, IMailer mailer, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        var hash = EmailedLink.Hash(request.Secret ?? "");
        // Whose it is, to take their turn. What the link may do is asked again inside it.
        var found = await db.PersonAddresses.AsNoTracking().Where(a => a.LinkSha256 == hash)
            .Join(db.Users, a => a.UserId, u => u.Id, (a, u) => new { a.UserId, u.UserName }).SingleOrDefaultAsync(ct);
        PersonAddress? confirmed = null;
        List<string> others = [];
        var refusal = found is null ? ProblemTitles.LinkRefused : null;
        if (found is not null)
            try
            {
                refusal = await OneAtATimeAsync(db, found.UserId, async () =>
                {
                    var now = clock.GetUtcNow();
                    var mine = await db.PersonAddresses.Where(a => a.UserId == found.UserId).ToListAsync(ct);
                    confirmed = mine.SingleOrDefault(a => a.LinkSha256 == hash && a.LinkExpiresAt > now);
                    if (confirmed is null)
                        return ProblemTitles.LinkRefused;
                    others = mine.Where(a => a.ConfirmedAt is not null).Select(a => a.Address).ToList();
                    confirmed.ConfirmedAt = now;
                    confirmed.IsMain = !mine.Any(a => a.IsMain);
                    (confirmed.LinkSha256, confirmed.LinkExpiresAt) = (null, null); // it works once
                    db.AuditEvents.Add(AuthEndpoints.Audit(http, AuditEventKind.AddressConfirmed, found.UserName!));
                    await db.SaveChangesAsync(ct);
                    return null;
                }, ct);
            }
            catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return Conflict(ProblemTitles.AddressTaken);
            }
        if (refusal is not null)
        {
            Refusals.Count(http, RefusalReason.Link);
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: refusal);
        }
        await TellAsync(mailer, others, found!.UserName!, $"{confirmed!.Address} was added to your account.");
        return TypedResults.Ok(new AddressConfirmedResponse(found.UserName!, confirmed.Address));
    }

    static async Task<Results<NoContent, NotFound, ProblemHttpResult>> MakeMain(
        Guid id, SlipwayDbContext db, UserManager<SlipwayUser> users, HttpContext http, CancellationToken ct)
    {
        var me = users.GetUserId(http.User)!;
        var refusal = await OneAtATimeAsync(db, me, async () =>
        {
            var mine = await db.PersonAddresses.Where(a => a.UserId == me).ToListAsync(ct);
            if (mine.SingleOrDefault(a => a.Id == id) is not { } chosen)
                return NotThere;
            if (chosen.ConfirmedAt is null)
                return ProblemTitles.AddressNotConfirmed;
            await MoveMainAsync(db, mine, chosen, ct);
            return null;
        }, ct);
        return refusal switch { null => TypedResults.NoContent(), NotThere => TypedResults.NotFound(), _ => Conflict(refusal) };
    }

    static async Task<Results<NoContent, NotFound, ProblemHttpResult>> Remove(
        Guid id, RemoveAddressRequest request, SlipwayDbContext db, SignInManager<SlipwayUser> signIn, UserManager<SlipwayUser> users,
        IMailer mailer, HttpContext http, CancellationToken ct)
    {
        var (person, refused) = await PasskeyCheck.VerifyAsync(request.Credential, signIn, users, http);
        if (person is null)
            return refused!;
        PersonAddress? removed = null;
        List<string> told = [];
        var refusal = await OneAtATimeAsync(db, person.Id, async () =>
        {
            var mine = await db.PersonAddresses.Where(a => a.UserId == person.Id).OrderBy(a => a.ConfirmedAt).ToListAsync(ct);
            removed = mine.SingleOrDefault(a => a.Id == id);
            if (removed is null)
                return NotThere;
            var confirmed = mine.Where(a => a.ConfirmedAt is not null).ToList();
            told = confirmed.Select(a => a.Address).ToList(); // the removed one among them
            if (removed.ConfirmedAt is not null)
            {
                if (confirmed.Count == 1)
                    return ProblemTitles.LastAddress;
                if (removed.IsMain)
                    await MoveMainAsync(db, mine, confirmed.First(a => a != removed), ct);
                db.AuditEvents.Add(AuthEndpoints.Audit(http, AuditEventKind.AddressRemoved, person.UserName!));
            }
            db.PersonAddresses.Remove(removed);
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);
        if (refusal is not null)
            return refusal == NotThere ? TypedResults.NotFound() : Conflict(refusal);
        // One that was never confirmed changes nothing about the account.
        if (removed!.ConfirmedAt is not null)
            await TellAsync(mailer, told, person.UserName!, $"{removed.Address} was removed from your account.");
        return TypedResults.NoContent();
    }

    const string NotThere = "not there";

    /// <summary>In two steps, because the database allows one main address at every moment.</summary>
    static async Task MoveMainAsync(SlipwayDbContext db, List<PersonAddress> mine, PersonAddress to, CancellationToken ct)
    {
        foreach (var address in mine)
            address.IsMain = false;
        await db.SaveChangesAsync(ct);
        to.IsMain = true;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// One change to a person's addresses at a time, from the look to the save. Otherwise two removals at the same
    /// moment would each find another address left. Saves nothing when the change gives a reason not to.
    /// </summary>
    static Task<string?> OneAtATimeAsync(SlipwayDbContext db, string userId, Func<Task<string?>> change, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear(); // a retry begins again
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM identity_user WHERE id = {userId} FOR UPDATE", ct);
            var refusal = await change();
            if (refusal is null)
                await tx.CommitAsync(ct);
            return refusal;
        });

    /// <summary>
    /// Writes to every confirmed address, so that a change made by a thief is seen. It cannot be turned off, and hanging
    /// up does not stop it. The change stands if the email fails: the log has a line, and the audit log has the change.
    /// </summary>
    static Task TellAsync(IMailer mailer, List<string> addresses, string userName, string what) =>
        Task.WhenAll(addresses.Select(to => mailer.SendAsync(new(to, $"Your {AppNames.Title} account has changed", $"""
            Hello {userName},

            {what}

            If you did this, there is nothing to do. If you did not, sign in, put it right, and tell an admin.

            """), CancellationToken.None)));

    static ProblemHttpResult Conflict(string title) => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: title);

    static AddressResponse ToResponse(PersonAddress a) => new(a.Id, a.Address, a.ConfirmedAt is not null, a.IsMain);
}
