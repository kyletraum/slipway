using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slipway.Domain;
using Slipway.Infrastructure;
using Slipway.Naming;

namespace Slipway.Api;

/// <summary>
/// How somebody other than the first admin gets an account: an admin invites an address, and whoever reads its mail joins
/// from the link, as a member. Following it proves the address, so the account begins with a confirmed one.
/// </summary>
static class Invitations
{
    /// <summary>Days and not an hour, because nobody is waiting for it.</summary>
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromDays(7);

    /// <summary>What the page looks for after the <c>#</c>.</summary>
    public const string LinkAction = "join";

    public static void MapInvitationApi(this RouteGroupBuilder v1)
    {
        var invitations = v1.MapGroup("/invitations").WithTags("Invitations").AllowRoles(UserRole.Admin)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        invitations.MapGet("/", List).WithName("ListInvitations");
        invitations.MapPost("/", Invite).WithName("Invite")
            .WithDescription("Sends a link to the address. Inviting it again sends a new link, and the last one stops working.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesValidationProblem(Endpoints.Unprocessable422)
            .ProducesProblem(StatusCodes.Status429TooManyRequests).ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // No session, and so no token, can exist: the secret in the link is what allows both.
        var join = v1.MapGroup("/auth/join").WithTags("Authentication").AllowAnonymous()
            .WithMetadata(new CsrfTokens.Exempt()).RequireRateLimiting(SignInRateLimit.Policy)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        join.MapPost("/options", Begin).WithName("BeginJoin").Produces(StatusCodes.Status200OK, contentType: "application/json");
        join.MapPost("/", Complete).WithName("CompleteJoin").ProducesProblem(StatusCodes.Status409Conflict);
    }

    static async Task<Ok<InvitationsResponse>> List(SlipwayDbContext db, IMailer mailer, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var working = Working(db, now);
        return TypedResults.Ok(new InvitationsResponse(mailer.IsOn, await db.Invitations.AsNoTracking()
            .OrderByDescending(i => i.CreatedAt).ThenBy(i => i.Id)
            .Join(db.Users, i => i.InvitedById, u => u.Id, (i, u) => new InvitationResponse(
                i.Id, i.Address, u.UserName!, i.LinkExpiresAt, working.Any(w => w.Id == i.Id)))
            .ToListAsync(ct)));
    }

    static async Task<Results<NoContent, ProblemHttpResult>> Invite(
        InviteRequest request, SlipwayDbContext db, SignInManager<SlipwayUser> signIn, UserManager<SlipwayUser> users,
        IMailer mailer, MailLimit limit, IConfiguration config, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        if (!mailer.IsOn)
            return Conflict(ProblemTitles.EmailIsOff);
        var address = request.Address?.Trim();
        if (!Mail.IsAddress(address))
            return Endpoints.Unprocessable(new() { ["address"] = ["Enter one email address, such as name@example.com."] });
        // A stolen session could otherwise invite its thief, who would still be here after it ended.
        var (admin, refused) = await PasskeyCheck.VerifyAsync(request.Credential, signIn, users, http);
        if (admin is null)
            return refused!;
        var normalized = PersonAddress.Normalize(address!);
        if (await IsHereAsync())
            return Conflict(ProblemTitles.AlreadyHere);

        // Sent first and saved after: if it cannot be sent, the link before it still works.
        var (hash, failed) = await Account.SendLinkAsync(admin.Id, address!, normalized, secret => new(address!, $"Join {AppNames.Title}", $"""
            {admin.UserName} invites you to {AppNames.Title}.

            To join, open this link on the device you want to use. You choose a user name and make a passkey there, so there
            is no password. The link works once, for 7 days.

            {EmailedLink.To(config, LinkAction, secret)}

            Whoever has this link can join in your place, so show it to nobody. If you did not expect it, do nothing.

            """), mailer, limit, http);
        if (hash is null)
            return failed!;

        ct = CancellationToken.None; // the email is on its way, so its link is saved whoever has left
        var refusal = await Account.OneAtATimeAsync(db, admin.Id, async () =>
        {
            if (await IsHereAsync()) // confirmed while the email went out
                return ProblemTitles.AlreadyHere;
            var now = clock.GetUtcNow();
            // One statement, so that two admins who invite the same address at once leave one invitation.
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO invitation (id, address, normalized, invited_by_id, created_at, link_sha256, link_expires_at)
                VALUES ({Guid.CreateVersion7(now)}, {address}, {normalized}, {admin.Id}, {now}, {hash}, {now + LinkLifetime})
                ON CONFLICT (normalized) DO UPDATE SET address = excluded.address, invited_by_id = excluded.invited_by_id,
                    created_at = excluded.created_at, link_sha256 = excluded.link_sha256, link_expires_at = excluded.link_expires_at
                """, ct);
            db.AuditEvents.Add(AuthEndpoints.Audit(http, AuditEventKind.InvitationSent, admin.UserName!));
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);
        return refusal is null ? TypedResults.NoContent() : Conflict(refusal);

        // Not a demo's guest, who has no account and may want one.
        Task<bool> IsHereAsync() => db.PersonAddresses.AnyAsync(a => a.Normalized == normalized && a.ConfirmedAt != null
            && db.Users.Any(u => u.Id == a.UserId && u.Role != UserRole.Guest), ct);
    }

    /// <summary>
    /// The invitations that somebody can still join with: in time, from somebody who is still an admin, and to an address
    /// that nobody with an account here has confirmed.
    /// </summary>
    static IQueryable<Invitation> Working(SlipwayDbContext db, DateTimeOffset now) =>
        db.Invitations.Where(i => i.LinkExpiresAt > now
            && db.Users.Any(u => u.Id == i.InvitedById && u.Role == UserRole.Admin)
            && !db.PersonAddresses.Any(a => a.Normalized == i.Normalized && a.ConfirmedAt != null
                && db.Users.Any(u => u.Id == a.UserId && u.Role != UserRole.Guest)));

    static IQueryable<Invitation> Working(SlipwayDbContext db, string hash, DateTimeOffset now) =>
        Working(db, now).Where(i => i.LinkSha256 == hash);

    static async Task<Results<ContentHttpResult, ProblemHttpResult>> Begin(
        BeginJoinRequest request, SlipwayDbContext db, SignInManager<SlipwayUser> signIn, UserManager<SlipwayUser> users,
        TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        // The link first: only somebody invited may learn which user names are taken.
        if (!await Working(db, EmailedLink.Hash(request.Secret ?? ""), clock.GetUtcNow()).AnyAsync(ct))
            return LinkRefused(http);
        return await AuthEndpoints.OptionsForNewPersonAsync(request.UserName, signIn, users);
    }

    static async Task<Results<Ok<SessionResponse>, ProblemHttpResult>> Complete(
        CompleteJoinRequest request, SlipwayDbContext db, SignInManager<SlipwayUser> signIn, UserManager<SlipwayUser> users,
        TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        var hash = EmailedLink.Hash(request.Secret ?? "");
        if (!await Working(db, hash, clock.GetUtcNow()).AnyAsync(ct))
            return LinkRefused(http);

        PasskeyAttestationResult attested;
        try
        {
            attested = await signIn.PerformPasskeyAttestationAsync(request.Credential.GetRawText());
        }
        catch (InvalidOperationException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: ProblemTitles.NoCeremony);
        }
        // The challenge may have been given to somebody who has an account, to add a passkey to it.
        if (!attested.Succeeded || await users.FindByIdAsync(attested.UserEntity.Id) is not null)
        {
            Refusals.Count(http, RefusalReason.Passkey);
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: ProblemTitles.PasskeyRefused);
        }

        SlipwayUser person = null!;
        string? refusal;
        try
        {
            refusal = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear(); // a retry begins again
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                // One new account at a time, set-up's among them, so that two cannot take one user name.
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext({AppNames.EnrollmentLock}))", ct);
                var now = clock.GetUtcNow();
                var invitation = await Working(db, hash, now).AsNoTracking().SingleOrDefaultAsync(ct);
                // Deleting it is what uses it up: of two who get this far, one finds nothing to delete.
                if (invitation is null || await Working(db, hash, now).ExecuteDeleteAsync(ct) == 0)
                    return ProblemTitles.LinkRefused;

                person = new() { Id = attested.UserEntity.Id, UserName = attested.UserEntity.Name, Role = UserRole.Member };
                var created = await users.CreateAsync(person);
                if (!created.Succeeded)
                    return created.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.DuplicateUserName))
                        ? ProblemTitles.UserNameTaken : ProblemTitles.PasskeyRefused;
                if (!(await users.AddOrUpdatePasskeyAsync(person, attested.Passkey)).Succeeded)
                    return ProblemTitles.PasskeyRefused;
                await DemoGuests.MakeWayAsync(db, invitation.Normalized, ct);
                db.PersonAddresses.Add(new()
                {
                    Id = Guid.CreateVersion7(now), UserId = person.Id, Address = invitation.Address, Normalized = invitation.Normalized,
                    CreatedAt = now, ConfirmedAt = now, IsMain = true,
                });
                db.AuditEvents.Add(AuthEndpoints.Audit(http, AuditEventKind.Joined, person.UserName!));
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return null;
            });
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Somebody with an account confirmed the address at this very moment.
            return Conflict(ProblemTitles.AddressTaken);
        }
        switch (refusal)
        {
            case null: break;
            case ProblemTitles.LinkRefused: return LinkRefused(http);
            case ProblemTitles.UserNameTaken: return TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: refusal);
            default: return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: refusal);
        }
        await signIn.SignInAsync(person, isPersistent: true);
        return TypedResults.Ok(new SessionResponse(person.UserName!, person.Role));
    }

    static ProblemHttpResult LinkRefused(HttpContext http)
    {
        Refusals.Count(http, RefusalReason.Link);
        return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: ProblemTitles.LinkRefused);
    }

    static ProblemHttpResult Conflict(string title) => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: title);
}
