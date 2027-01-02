using System.ComponentModel;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using Slipway.Domain;
using Slipway.Infrastructure;
using Slipway.Naming;

namespace Slipway.Api;

/// <summary>
/// How a demo's visitor becomes a guest, who may change its data: they type an address, and press the button that the
/// emailed link leads to. Whoever runs the demo is told the address.
/// </summary>
static class DemoGuests
{
    static readonly TimeSpan LinkLifetime = TimeSpan.FromHours(1);

    /// <summary>What the page looks for after the <c>#</c>.</summary>
    public const string LinkAction = "try-demo";

    /// <summary>The page promises this to everybody who gives an address.</summary>
    const int MonthsKept = 6;

    const string OneAtATimeLock = "demo-guests";

    public sealed class Settings
    {
        /// <summary>Who is told of each new guest. The demo forgets its guests when it stops, so that email is the record.</summary>
        public string TellAddress { get; set; } = "";
    }

    public static void AddDemoGuests(this WebApplicationBuilder builder)
    {
        var (services, config) = (builder.Services, builder.Configuration);
        services.AddOptions<Settings>().Bind(config.GetSection("Demo"))
            .Validate<IOptions<MailSettings>>((s, mail) => !DemoMode.IsOn(builder.Environment) || !mail.Value.IsOn || Mail.IsAddress(s.TellAddress),
                "Demo:TellAddress must be the address of whoever runs the demo, who is told of each new guest.")
            .ValidateOnStart();
        services.Configure<DemoLinkLimit.Settings>(config.GetSection("RateLimits:DemoLink"));
        services.AddSingleton<DemoLinkLimit>();
    }

    public static void MapDemoGuestApi(this RouteGroupBuilder v1)
    {
        if (!DemoMode.MapsTheWayIn(((IEndpointRouteBuilder)v1).ServiceProvider))
            return;
        v1.MapPost("/demo/link", Ask).WithTags("Demo").WithName("AskForDemoLink").AllowRoles(UserRole.Visitor)
            .WithDescription("Sends a link to the address, which lets its reader change the demo's data. Only a demo has this route.")
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesValidationProblem(Endpoints.Unprocessable422)
            .ProducesProblem(StatusCodes.Status429TooManyRequests).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        // Without a session, because people read their email on another device. The secret is what allows it.
        v1.MapPost("/auth/demo/confirm", Confirm).WithTags("Demo").WithName("ConfirmDemoAddress")
            .WithDescription("Signs in whoever holds the link, as a guest. Only a demo has this route.")
            .AllowAnonymous().WithMetadata(new CsrfTokens.Exempt()).RequireRateLimiting(SignInRateLimit.Policy)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }

    static async Task<Results<NoContent, ProblemHttpResult>> Ask(
        AskForDemoLinkRequest request, SlipwayDbContext db, UserManager<SlipwayUser> users, IMailer mailer, MailLimit mailLimit,
        DemoLinkLimit limit, IConfiguration config, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        if (!mailer.IsOn)
            return Conflict(ProblemTitles.EmailIsOff);
        var address = request.Address?.Trim();
        if (!Mail.IsAddress(address))
            return Endpoints.Unprocessable(new() { ["address"] = ["Enter one email address, such as name@example.com."] });
        if (await users.GetUserAsync(http.User) is not { } visitor)
            return TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized); // forgotten, and not yet signed out
        var normalized = PersonAddress.Normalize(address!);
        if (!limit.Allows(SignInRateLimit.Caller(http, config), normalized))
        {
            Refusals.Count(http, RefusalReason.TooMany);
            return TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: ProblemTitles.TooManyEmails);
        }
        // Whether somebody has the address already is not said here. Only whoever reads its mail finds out.
        var (hash, failed) = await Account.SendLinkAsync(visitor.Id, address!, normalized, secret => new(address!, $"Try the {AppNames.Title} demo", $"""
            Somebody, probably you, wants to try the {AppNames.Title} demo with this address.

            If that is you, open this link and press the button. You can then change what is in the demo. It works once, for an hour.

            {EmailedLink.To(config, LinkAction, secret)}

            Whoever runs the demo is then told this address. If it is not you, do nothing: nobody is told.

            """), mailer, mailLimit, http);
        if (hash is null)
            return failed!;

        ct = CancellationToken.None; // the email is on its way, so its link is saved whoever has left
        await Account.OneAtATimeAsync(db, visitor.Id, async () =>
        {
            var now = clock.GetUtcNow();
            await db.PersonAddresses.Where(a => a.UserId == visitor.Id).ExecuteDeleteAsync(ct); // one at a time: the newest
            db.PersonAddresses.Add(new()
            {
                Id = Guid.CreateVersion7(now), UserId = visitor.Id, Address = address!, Normalized = normalized, CreatedAt = now,
                LinkSha256 = hash, LinkExpiresAt = now + LinkLifetime,
            });
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);
        return TypedResults.NoContent();
    }

    /// <remarks>
    /// The visitor who asked stays a visitor, and only this browser gets in. Otherwise a stranger could type somebody's
    /// address, wait for them to press the button, and change things in their name.
    /// </remarks>
    static async Task<Results<Ok<SessionResponse>, ProblemHttpResult>> Confirm(
        ConfirmDemoAddressRequest request, SlipwayDbContext db, SignInManager<SlipwayUser> signIn, UserManager<SlipwayUser> users,
        IMailer mailer, IOptions<Settings> settings, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        var hash = EmailedLink.Hash(request.Secret ?? "");
        SlipwayUser? guest = null;
        string? newAddress = null;
        string? refusal;
        try
        {
            refusal = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear(); // a retry begins again
                (guest, newAddress) = (null, null);
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                // One at a time, so that two links to one address find the same guest.
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext({OneAtATimeLock}))", ct);
                var now = clock.GetUtcNow();
                // A visitor's only. Another person's unconfirmed address has a link that adds it to their account.
                var working = db.PersonAddresses.Where(a => a.LinkSha256 == hash && a.LinkExpiresAt > now && a.ConfirmedAt == null
                    && db.Users.Any(u => u.Id == a.UserId && u.Role == UserRole.Visitor));
                var asked = await working.AsNoTracking().SingleOrDefaultAsync(ct);
                // Deleting it is what uses it up.
                if (asked is null || await working.ExecuteDeleteAsync(ct) == 0)
                    return ProblemTitles.LinkRefused;

                var theirs = await db.PersonAddresses.Where(a => a.Normalized == asked.Normalized && a.ConfirmedAt != null)
                    .Join(db.Users, a => a.UserId, u => u.Id, (_, u) => u).SingleOrDefaultAsync(ct);
                if (theirs is { Role: not UserRole.Guest })
                    return ProblemTitles.AddressTaken; // an account's: its passkey is the way in, and not this
                guest = theirs;
                if (guest is null)
                {
                    guest = new() { Id = Guid.CreateVersion7(now).ToString(), UserName = "guest-" + RandomNumberGenerator.GetHexString(10, lowercase: true), Role = UserRole.Guest };
                    if (!(await users.CreateAsync(guest)).Succeeded)
                        throw new InvalidOperationException("A guest could not be made.");
                    newAddress = asked.Address;
                    await db.Invitations.Where(i => i.Normalized == asked.Normalized).ExecuteDeleteAsync(ct); // nobody could join with it now
                    db.PersonAddresses.Add(new()
                    {
                        Id = Guid.CreateVersion7(now), UserId = guest.Id, Address = asked.Address, Normalized = asked.Normalized,
                        CreatedAt = now, ConfirmedAt = now, IsMain = true,
                    });
                }
                db.AuditEvents.Add(AuthEndpoints.Audit(http, newAddress is null ? AuditEventKind.SignInSucceeded : AuditEventKind.AddressConfirmed, guest.UserName!));
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return null;
            });
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Conflict(ProblemTitles.AddressTaken); // somebody with an account confirmed it at this very moment
        }
        if (refusal == ProblemTitles.AddressTaken)
            return Conflict(refusal);
        if (refusal is not null)
        {
            Refusals.Count(http, RefusalReason.Link);
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: refusal);
        }
        await signIn.SignInAsync(guest!, isPersistent: true);
        // Hanging up does not stop it. If it cannot be sent, the log has a line, and the guest is let in all the same.
        if (newAddress is not null && settings.Value.TellAddress is { Length: > 0 } tell)
            await mailer.SendAsync(new(tell, $"Somebody new is trying the {AppNames.Title} demo", $"""
                {newAddress} confirmed their address at the demo, as {guest!.UserName}.

                They were told that the address is kept for at most {MonthsKept} months. This email is the only lasting record of it,
                so delete it by then.

                """), CancellationToken.None);
        return TypedResults.Ok(new SessionResponse(guest!.UserName!, guest.Role));
    }

    /// <summary>A demo that is not stopped for so long still keeps the page's promise. With a guest goes their address.</summary>
    public static Task ForgetOldGuestsAsync(SlipwayDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var oldest = now.AddMonths(-MonthsKept);
        return db.Users.Where(u => u.Role == UserRole.Guest && db.PersonAddresses.Any(a => a.UserId == u.Id && a.ConfirmedAt < oldest)).ExecuteDeleteAsync(ct);
    }

    static ProblemHttpResult Conflict(string title) => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: title);
}

public sealed record AskForDemoLinkRequest(string Address);

public sealed record ConfirmDemoAddressRequest(
    [property: Description("What follows the = in the emailed link.")]
    string Secret);

/// <summary>
/// How many links a demo sends. Anybody may ask for one to any address, so without an end the demo could be used to bother
/// strangers, or to use up the emails that its mail provider allows. In memory, so a restart begins again.
/// </summary>
public sealed class DemoLinkLimit : IDisposable
{
    public sealed class Settings
    {
        /// <summary>Counted by where they come from, because a new visitor is a click away.</summary>
        public int PerCallerAnHour { get; set; } = 5;
        public int PerAddressADay { get; set; } = 3;
        /// <summary>Each can cause a second email, to whoever runs the demo.</summary>
        public int InAllADay { get; set; } = 30;
    }

    readonly PartitionedRateLimiter<(string Caller, string Address)> all;

    public DemoLinkLimit(IOptions<Settings> settings)
    {
        var limits = settings.Value;
        all = PartitionedRateLimiter.CreateChained(
            Window(x => "caller " + x.Caller, limits.PerCallerAnHour, TimeSpan.FromHours(1)),
            Window(x => "address " + x.Address, limits.PerAddressADay, TimeSpan.FromDays(1)),
            Window(_ => "all", limits.InAllADay, TimeSpan.FromDays(1)));
    }

    static PartitionedRateLimiter<(string Caller, string Address)> Window(Func<(string Caller, string Address), string> key, int permits, TimeSpan window) =>
        PartitionedRateLimiter.Create<(string Caller, string Address), string>(x => RateLimitPartition.GetFixedWindowLimiter(key(x), _ => new()
        {
            PermitLimit = permits,
            Window = window,
            QueueLimit = 0,
        }));

    public bool Allows(string caller, string normalizedAddress)
    {
        using var lease = all.AttemptAcquire((caller, normalizedAddress));
        return lease.IsAcquired;
    }

    public void Dispose() => all.Dispose();
}
