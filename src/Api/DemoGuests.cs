using System.Buffers.Text;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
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

        /// <summary>How long to wait before telling them again, if the email could not be sent. Each try after that waits twice as long.</summary>
        public TimeSpan TellAgainAfter { get; set; } = TimeSpan.FromMinutes(1);

        /// <summary>
        /// Signs the links, so that one still works after the demo has stopped and lost its database. Empty: a link works
        /// only while the database remembers it.
        /// </summary>
        public string LinkKey { get; set; } = "";
    }

    public static void AddDemoGuests(this WebApplicationBuilder builder)
    {
        var (services, config) = (builder.Services, builder.Configuration);
        services.AddOptions<Settings>().Bind(config.GetSection("Demo"))
            .Validate<IOptions<MailSettings>>((s, mail) => !DemoMode.IsOn(builder.Environment) || !mail.Value.IsOn || Mail.IsAddress(s.TellAddress),
                "Demo:TellAddress must be the address of whoever runs the demo, who is told of each new guest.")
            .Validate(s => s.LinkKey.Length is 0 or >= 32, "Demo:LinkKey must have at least 32 characters, chosen at random.")
            .ValidateOnStart();
        services.Configure<DemoLinkLimit.Settings>(config.GetSection("RateLimits:DemoLink"));
        services.AddSingleton<DemoLinkLimit>();
        services.AddSingleton<OwnerNews>();
        services.AddHostedService(s => s.GetRequiredService<OwnerNews>());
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
        DemoLinkLimit limit, IOptions<Settings> settings, IConfiguration config, TimeProvider clock, HttpContext http, CancellationToken ct)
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
        var expires = clock.GetUtcNow() + LinkLifetime;
        // Whether somebody has the address already is not said here. Only whoever reads its mail finds out.
        var (hash, failed) = await Account.SendLinkAsync(visitor.Id, address!, normalized, secret => new(address!, $"Try the {AppNames.Title} demo", $"""
            Somebody, probably you, wants to try the {AppNames.Title} demo with this address.

            If that is you, open this link and press the button. You can then change what is in the demo. It works once, for an hour.

            {EmailedLink.To(config, LinkAction, DemoLink.Seal(settings.Value.LinkKey, secret, new(visitor.Id, expires, address!)))}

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
                LinkSha256 = hash, LinkExpiresAt = expires,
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
        IMailer mailer, OwnerNews news, IOptions<Settings> settings, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        // Before the link is used up: it must not swap somebody's account for a guest.
        if (http.User.Identity?.IsAuthenticated is true && !DemoMode.IsVisiting(http.User))
            return Conflict(ProblemTitles.SignedInAlready);
        var link = request.Secret ?? "";
        var hash = EmailedLink.Hash(DemoLink.SecretOf(link));
        var signed = DemoLink.Open(settings.Value.LinkKey, link);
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
                var address = await working.Select(a => a.Address).SingleOrDefaultAsync(ct);
                if (address is not null)
                    await working.ExecuteDeleteAsync(ct); // which uses it up
                else if (signed is not null && signed.ExpiresAt > now && !await db.Users.AnyAsync(u => u.Id == signed.VisitorId, ct))
                {
                    // The demo has forgotten who asked, as it does when it stops. Remembering them is what uses the link up:
                    // a visitor who is here, and without this link, has used it or asked for a newer one.
                    var asker = DemoMode.NewVisitor(now);
                    asker.Id = signed.VisitorId;
                    if (!(await users.CreateAsync(asker)).Succeeded)
                        throw new InvalidOperationException("The visitor who asked could not be added again.");
                    address = signed.Address;
                }
                else
                    return ProblemTitles.LinkRefused;

                var normalized = PersonAddress.Normalize(address);
                var theirs = await db.PersonAddresses.Where(a => a.Normalized == normalized && a.ConfirmedAt != null)
                    .Join(db.Users, a => a.UserId, u => u.Id, (_, u) => u).SingleOrDefaultAsync(ct);
                if (theirs is { Role: not UserRole.Guest })
                    return ProblemTitles.AddressTaken; // an account's: its passkey is the way in, and not this
                guest = theirs;
                if (guest is null)
                {
                    guest = new() { Id = Guid.CreateVersion7(now).ToString(), UserName = "guest-" + RandomNumberGenerator.GetHexString(10, lowercase: true), Role = UserRole.Guest };
                    if (!(await users.CreateAsync(guest)).Succeeded)
                        throw new InvalidOperationException("A guest could not be made.");
                    newAddress = address;
                    db.PersonAddresses.Add(new()
                    {
                        Id = Guid.CreateVersion7(now), UserId = guest.Id, Address = address, Normalized = normalized,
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
        // Hanging up does not stop it. If it cannot be sent, the guest is let in all the same, and it is tried again.
        if (newAddress is not null && settings.Value.TellAddress is { Length: > 0 } tell)
        {
            var message = new MailMessage(tell, $"Somebody new is trying the {AppNames.Title} demo", $"""
                {newAddress} confirmed their address at the demo, as {guest!.UserName}.

                They were told that the address is kept for at most {MonthsKept} months. This email is the only lasting record of it,
                so delete it by then.

                """);
            if (await mailer.SendAsync(message, CancellationToken.None) != MailOutcome.Sent)
                news.TryLater(message);
        }
        return TypedResults.Ok(new SessionResponse(guest!.UserName!, guest.Role));
    }

    /// <summary>
    /// A demo that is not stopped for so long still keeps the page's promise. With a guest goes their address. One that
    /// nobody confirmed is of no use once its link has ended.
    /// </summary>
    public static async Task ForgetOldAddressesAsync(SlipwayDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var oldest = now.AddMonths(-MonthsKept);
        await db.Users.Where(u => u.Role == UserRole.Guest && db.PersonAddresses.Any(a => a.UserId == u.Id && a.ConfirmedAt < oldest)).ExecuteDeleteAsync(ct);
        await db.PersonAddresses.Where(a => a.ConfirmedAt == null && a.LinkExpiresAt <= now
            && db.Users.Any(u => u.Id == a.UserId && u.Role == UserRole.Visitor)).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// A guest's address is not taken: whoever reads its mail may still get an account with it, and the guest goes then.
    /// Called in the transaction that gives the address to the account, just before it is saved.
    /// </summary>
    public static async Task MakeWayAsync(SlipwayDbContext db, string normalized, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext({OneAtATimeLock}))", ct);
        await db.Users.Where(u => u.Role == UserRole.Guest
            && db.PersonAddresses.Any(a => a.UserId == u.Id && a.Normalized == normalized && a.ConfirmedAt != null)).ExecuteDeleteAsync(ct);
    }

    static ProblemHttpResult Conflict(string title) => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: title);
}

public sealed record AskForDemoLinkRequest(string Address);

public sealed record ConfirmDemoAddressRequest(
    [property: Description("What follows the = in the emailed link.")]
    string Secret);

/// <summary>
/// A link that says itself who asked, for which address, and until when: <c>secret.details.signature</c>. A hosted demo
/// stops minutes after its last visitor and its database goes with it, often before the email is read.
/// </summary>
static class DemoLink
{
    public sealed record Details(string VisitorId, DateTimeOffset ExpiresAt, string Address);

    /// <summary>Without a key, the secret alone.</summary>
    public static string Seal(string key, string secret, Details details)
    {
        if (key.Length == 0)
            return secret;
        var text = $"{secret}.{Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(details))}";
        return $"{text}.{Base64Url.EncodeToString(Sign(key, text))}";
    }

    /// <summary>The part whose hash the database has.</summary>
    public static string SecretOf(string link) => link.Split('.')[0];

    /// <summary>Null unless this key signed it. Whether it has ended or was used is for the caller to ask.</summary>
    public static Details? Open(string key, string link)
    {
        var end = link.LastIndexOf('.');
        if (key.Length == 0 || end < 0 || !Base64Url.IsValid(link.AsSpan(end + 1)))
            return null;
        // Compared first, so nothing that somebody else wrote is read.
        if (!CryptographicOperations.FixedTimeEquals(Sign(key, link[..end]), Base64Url.DecodeFromChars(link.AsSpan(end + 1))))
            return null;
        return JsonSerializer.Deserialize<Details>(Base64Url.DecodeFromChars(link.AsSpan(0, end)[(link.IndexOf('.') + 1)..]));
    }

    static byte[] Sign(string key, string text) => HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(text));
}

/// <summary>
/// Tells the owner of a guest when the email could not be sent at once. In memory, which a hosted demo's database does not
/// outlive either: if the demo stops first, that guest's address is lost.
/// </summary>
sealed class OwnerNews(IMailer mailer, IOptions<DemoGuests.Settings> settings, TimeProvider clock) : BackgroundService
{
    static readonly TimeSpan LongestWait = TimeSpan.FromHours(1);

    /// <summary>A provider's daily allowance is back by then. What is given up is in the log, as an email that was not sent.</summary>
    static readonly TimeSpan GiveUpAfter = TimeSpan.FromDays(2);

    readonly Channel<(MailMessage Message, DateTimeOffset Since)> waiting = Channel.CreateBounded<(MailMessage, DateTimeOffset)>(100);

    public void TryLater(MailMessage message) => waiting.Writer.TryWrite((message, clock.GetUtcNow()));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // In turn: what keeps one from being sent keeps the next one too.
        await foreach (var (message, since) in waiting.Reader.ReadAllAsync(stoppingToken))
            for (var wait = settings.Value.TellAgainAfter; clock.GetUtcNow() - since < GiveUpAfter; wait = wait * 2 < LongestWait ? wait * 2 : LongestWait)
            {
                await Task.Delay(wait, clock, stoppingToken);
                if (await mailer.SendAsync(message, stoppingToken) == MailOutcome.Sent)
                    break;
            }
    }
}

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
