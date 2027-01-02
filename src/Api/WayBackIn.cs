using System.Threading.Channels;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Slipway.Domain;
using Slipway.Infrastructure;
using Slipway.Naming;

namespace Slipway.Api;

/// <summary>
/// For somebody who has lost every passkey: a link to a confirmed address, which lets them make a new one. Whoever reads
/// that mailbox can take the account, so the link ends every session and is told to every address.
/// </summary>
static class WayBackIn
{
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromHours(1);

    /// <summary>What the page looks for after the <c>#</c>.</summary>
    public const string LinkAction = "way-back-in";

    public sealed class Settings
    {
        /// <summary>
        /// Whether an admin can get back in by email. An app that holds sensitive data can say no, and then an admin's
        /// mailbox is no key to it. What is left for them is the host command.
        /// </summary>
        public bool Admins { get; set; } = true;
    }

    public static void AddWayBackIn(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<Settings>(config.GetSection("WayBackIn"));
        services.Configure<WayBackInLimit.Settings>(config.GetSection("RateLimits:WayBackIn"));
        services.AddSingleton<WayBackInLimit>();
        services.AddSingleton<WayBackInQueue>();
        services.AddHostedService<WayBackInSender>();
    }

    public static void MapWayBackInApi(this RouteGroupBuilder v1)
    {
        // No session, and so no token, can exist: the secret in the link is what allows the last two.
        var back = v1.MapGroup("/auth/way-back-in").WithTags("Authentication").AllowAnonymous()
            .WithMetadata(new CsrfTokens.Exempt()).RequireRateLimiting(SignInRateLimit.Policy)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        back.MapPost("/link", Ask).WithName("AskForWayBackIn")
            .WithDescription("Answers the same, and as fast, whether or not anybody has the address.")
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesValidationProblem(Endpoints.Unprocessable422);
        back.MapPost("/options", Begin).WithName("BeginWayBackIn")
            .Produces(StatusCodes.Status200OK, contentType: "application/json").ProducesProblem(StatusCodes.Status400BadRequest);
        back.MapPost("/", Complete).WithName("CompleteWayBackIn")
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
    }

    /// <summary>Looks nothing up: how long that takes would say whether the address is known.</summary>
    static Results<Accepted, ProblemHttpResult> Ask(AskForWayBackInRequest request, IMailer mailer, WayBackInQueue queue)
    {
        if (!mailer.IsOn)
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: ProblemTitles.EmailIsOff);
        var address = request.Address?.Trim();
        if (!Mail.IsAddress(address))
            return Endpoints.Unprocessable(new() { ["address"] = ["Enter one email address, such as name@example.com."] });
        return queue.Add(PersonAddress.Normalize(address!))
            ? TypedResults.Accepted((string?)null)
            : TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: ProblemTitles.EmailFailed);
    }

    /// <summary>A confirmed address whose link this is, while it works. An unconfirmed one's link only confirms.</summary>
    static IQueryable<PersonAddress> Working(SlipwayDbContext db, string hash, DateTimeOffset now) =>
        db.PersonAddresses.Where(a => a.LinkSha256 == hash && a.LinkExpiresAt > now && a.ConfirmedAt != null);

    /// <summary>
    /// Asked when the link is sent, and again when it is used: a member may have become an admin. A demo's guest has an
    /// address too, but no account to get back in to, and a passkey would outlive their visit.
    /// </summary>
    public static bool IsOpenTo(SlipwayUser person, Settings settings) =>
        person.Role == UserRole.Member || (person.Role == UserRole.Admin && settings.Admins);

    static async Task<Results<ContentHttpResult, ProblemHttpResult>> Begin(
        BeginWayBackInRequest request, SlipwayDbContext db, SignInManager<SlipwayUser> signIn, IOptions<Settings> settings,
        TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        var person = await Working(db, EmailedLink.Hash(request.Secret ?? ""), clock.GetUtcNow())
            .Join(db.Users, a => a.UserId, u => u.Id, (_, u) => u).AsNoTracking().SingleOrDefaultAsync(ct);
        return person is not null && IsOpenTo(person, settings.Value)
            ? TypedResults.Text(await PasskeyEndpoints.CreationOptionsAsync(signIn, person), "application/json")
            : LinkRefused(http);
    }

    static async Task<Results<Ok<SessionResponse>, ProblemHttpResult>> Complete(
        CompleteWayBackInRequest request, SlipwayDbContext db, SignInManager<SlipwayUser> signIn, UserManager<SlipwayUser> users,
        IMailer mailer, IOptions<Settings> settings, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        var hash = EmailedLink.Hash(request.Secret ?? "");
        // Whose it is, to take their turn. Whether the link works is asked again inside it.
        if (await Working(db, hash, clock.GetUtcNow()).Select(a => a.UserId).SingleOrDefaultAsync(ct) is not { } userId)
            return LinkRefused(http);
        var (made, refused) = await PasskeyEndpoints.AttestAsync(request.Credential, userId, signIn, http);
        if (made is null)
            return refused!;

        SlipwayUser? person = null;
        var refusal = await Account.OneAtATimeAsync(db, userId, async () =>
        {
            person = await users.FindByIdAsync(userId);
            if (person is null || !IsOpenTo(person, settings.Value) || !await Working(db, hash, clock.GetUtcNow()).AnyAsync(ct))
                return ProblemTitles.LinkRefused;
            // Every link of theirs, or one in another mailbox would still be a way in after this.
            await db.PersonAddresses.Where(a => a.UserId == userId && a.ConfirmedAt != null && a.LinkSha256 != null).ExecuteUpdateAsync(
                set => set.SetProperty(a => a.LinkSha256, (string?)null).SetProperty(a => a.LinkExpiresAt, (DateTimeOffset?)null), ct);
            // No limit on how many here: it would keep out somebody who has lost them all. The other ones stay, for the
            // person to remove, because most are on devices that they still have.
            if (!(await users.AddOrUpdatePasskeyAsync(person, made)).Succeeded || !(await users.UpdateSecurityStampAsync(person)).Succeeded)
                return ProblemTitles.PasskeyRefused;
            db.AuditEvents.Add(AuthEndpoints.Audit(http, AuditEventKind.WayBackUsed, person.UserName!));
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);
        if (refusal is ProblemTitles.LinkRefused)
            return LinkRefused(http);
        if (refusal is not null)
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: refusal);

        await signIn.SignInAsync(person!, isPersistent: true);
        await TellAsync(db, mailer, person!);
        return TypedResults.Ok(new SessionResponse(person!.UserName!, person.Role));
    }

    static async Task TellAsync(SlipwayDbContext db, IMailer mailer, SlipwayUser person)
    {
        // Hanging up must not stop it: a thief would.
        var theirs = Account.TellAsync(mailer, await Account.ConfirmedAddressesAsync(db, person.Id, CancellationToken.None), person.UserName!,
            "Somebody used an emailed link to get back in to your account. They made a new passkey, and every other browser was signed out.");
        if (person.Role != UserRole.Admin)
        {
            await theirs;
            return;
        }
        var admins = await db.PersonAddresses.AsNoTracking().Where(a => a.ConfirmedAt != null && a.UserId != person.Id)
            .Join(db.Users.Where(u => u.Role == UserRole.Admin), a => a.UserId, u => u.Id, (a, _) => a.Address).ToListAsync(CancellationToken.None);
        await Task.WhenAll(theirs, Account.SendToAllAsync(mailer, admins, $"An admin of {AppNames.Title} got back in by email", $"""
            {person.UserName}, who is an admin of {AppNames.Title}, used an emailed link to get back in, and made a new passkey.

            Ask them whether it was them, and not by email. If it was not, somebody else can now do everything that an
            admin can: tell whoever runs the server at once.

            """));
    }

    static ProblemHttpResult LinkRefused(HttpContext http)
    {
        Refusals.Count(http, RefusalReason.Link);
        return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: ProblemTitles.LinkRefused);
    }
}

/// <summary>
/// How many of these links one address may get. Apart from <see cref="MailLimit"/>, because anybody may ask for one: a
/// stranger, or another member, would otherwise use up the emails of somebody who needs to get back in. The window is no
/// longer than a link lives, so when there are no more, the newest one in the mailbox still works.
/// </summary>
public sealed class WayBackInLimit(IOptions<WayBackInLimit.Settings> settings) : IDisposable
{
    public sealed class Settings
    {
        public int PerAddressAnHour { get; set; } = 3;
    }

    readonly PartitionedRateLimiter<string> addresses = PartitionedRateLimiter.Create<string, string>(key =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new()
        {
            PermitLimit = settings.Value.PerAddressAnHour,
            Window = WayBackIn.LinkLifetime,
            QueueLimit = 0,
        }));

    public bool Allows(string normalizedAddress)
    {
        using var lease = addresses.AttemptAcquire(normalizedAddress);
        return lease.IsAcquired;
    }

    public void Dispose() => addresses.Dispose();
}

/// <summary>The addresses somebody asked for, until <see cref="WayBackInSender"/> gets to them. Lost at a restart: they ask again.</summary>
public sealed class WayBackInQueue
{
    readonly Channel<string> waiting = Channel.CreateBounded<string>(100);

    /// <summary>False when there are too many already.</summary>
    public bool Add(string normalizedAddress) => waiting.Writer.TryWrite(normalizedAddress);

    public IAsyncEnumerable<string> ReadAllAsync(CancellationToken ct) => waiting.Reader.ReadAllAsync(ct);
}

/// <summary>Looks the addresses up and sends the links, where nobody can time it.</summary>
sealed partial class WayBackInSender(
    WayBackInQueue queue, WayBackInLimit limit, IServiceScopeFactory scopes, IMailer mailer, IConfiguration config,
    IOptions<WayBackIn.Settings> settings, TimeProvider clock, ILogger<WayBackInSender> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var address in queue.ReadAllAsync(stoppingToken))
            try
            {
                await SendAsync(address, stoppingToken);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                LogFailed(e.GetType().Name); // not its message, which could hold the address
            }
    }

    async Task SendAsync(string normalized, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SlipwayDbContext>();
        var found = await db.PersonAddresses.AsNoTracking().Where(a => a.Normalized == normalized && a.ConfirmedAt != null)
            .Join(db.Users, a => a.UserId, u => u.Id, (a, u) => new { a.Id, a.Address, Person = u }).SingleOrDefaultAsync(ct);
        // Counted only for an address that is here, so that invented ones take up no memory.
        if (found is null || !WayBackIn.IsOpenTo(found.Person, settings.Value) || !limit.Allows(normalized))
            return;
        var secret = EmailedLink.NewSecret();
        var expires = clock.GetUtcNow() + WayBackIn.LinkLifetime;
        // Sent first and saved after: if it cannot be sent, the link before it still works.
        if (await mailer.SendAsync(new(found.Address, $"Get back in to {AppNames.Title}", $"""
            Hello {found.Person.UserName},

            Somebody, probably you, asked for a way back in to your account at {AppNames.Title}.

            Open this link on the device you want to use, and make a new passkey there. It works once, for an hour.

            {EmailedLink.To(config, WayBackIn.LinkAction, secret)}

            Whoever has this link can take your account, so show it to nobody. If you did not ask for it, do nothing.

            """), ct) == MailOutcome.Sent)
            await db.PersonAddresses.Where(a => a.Id == found.Id && a.ConfirmedAt != null).ExecuteUpdateAsync(
                set => set.SetProperty(a => a.LinkSha256, EmailedLink.Hash(secret)).SetProperty(a => a.LinkExpiresAt, expires), ct);
    }

    [LoggerMessage(LogLevel.Warning, "A way back in was not sent: {Reason}.")]
    partial void LogFailed(string reason);
}
