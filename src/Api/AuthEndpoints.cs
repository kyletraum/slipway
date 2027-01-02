using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Slipway.Domain;
using Slipway.Infrastructure;
using Slipway.Naming;

namespace Slipway.Api;

/// <summary>
/// First-run enrollment by setup code, passkey sign-in, sign-out. Every route is
/// under /api/v1/auth, so the group's CSRF filter covers sign-out. The anonymous ones carry
/// AllowAnonymous, so the FallbackPolicy leaves them open, and are exempt from the filter.
/// </summary>
static class AuthEndpoints
{
    /// <summary>The length of Identity's user name column.</summary>
    const int MaxUserName = 256;

    public static void MapAuthApi(this RouteGroupBuilder v1)
    {
        var auth = v1.MapGroup("/auth").WithTags("Authentication");

        auth.MapGet("/state", GetState).WithName("GetAuthState").AllowAnonymous();

        // The anonymous ceremonies: no token can exist before sign-in, so they are exempt from the
        // CSRF filter, and are covered instead by layers 1 and 2, ValidateOrigin, the Strict
        // challenge cookie and the sign-in limiter.
        var ceremonies = auth.MapGroup("").AllowAnonymous()
            .WithMetadata(new CsrfTokens.Exempt())
            .RequireRateLimiting(SignInRateLimit.Policy)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        ceremonies.MapPost("/enrollment/options", BeginEnrollment).WithName("BeginEnrollment")
            .Produces(StatusCodes.Status200OK, contentType: "application/json")
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        ceremonies.MapPost("/enrollment", CompleteEnrollment).WithName("CompleteEnrollment")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status409Conflict);
        ceremonies.MapPost("/sign-in/options", BeginSignIn).WithName("BeginSignIn")
            .Produces(StatusCodes.Status200OK, contentType: "application/json");
        ceremonies.MapPost("/sign-in", CompleteSignIn).WithName("CompleteSignIn")
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized);

        if (DemoMode.MapsTheWayIn(((IEndpointRouteBuilder)v1).ServiceProvider))
            ceremonies.MapPost("/demo", ExploreDemo).WithName("ExploreDemo")
                .WithDescription("Signs a visitor in without an account, to look and change nothing. Only a demo has this route.");

        auth.MapGet("/csrf-token", CsrfTokens.Issue).WithName("GetCsrfToken").AllowRoles(Access.AnyRole);
        auth.MapPost("/sign-out", SignOut).WithName("SignOut").AllowRoles(Access.AnyRole)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        auth.MapGet("/session", GetSession).WithName("GetSession").AllowRoles(Access.AnyRole);
        auth.MapPost("/passkey-check/options", PasskeyCheck.Begin).WithName("BeginPasskeyCheck").AllowRoles(UserRole.Member, UserRole.Admin)
            .WithDescription("What the browser needs to ask for the passkey again. Its answer goes with the change that needs it.")
            .Produces(StatusCodes.Status200OK, contentType: "application/json");
        // Not under /auth: the page takes a 401 from anywhere else as the session's end, and says so.
        v1.MapGet("/activity", ListActivity).WithTags("Activity").WithName("ListActivity").AllowRoles(UserRole.Admin)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        v1.MapGet("/refusals", GetRefusals).WithTags("Activity").WithName("GetRefusals").AllowRoles(UserRole.Admin)
            .ProducesProblem(StatusCodes.Status403Forbidden);
    }

    // The AppHost's label ("DEV (run)", "DEV (deployed)"); the host's environment name where none is set.
    static async Task<Ok<AuthStateResponse>> GetState(SlipwayDbContext db, IHostEnvironment env, IConfiguration config, IMailer mailer, CancellationToken ct) =>
        TypedResults.Ok(new AuthStateResponse(await db.Users.AnyAsync(u => u.Role == UserRole.Admin, ct), config["App:EnvironmentLabel"] is { Length: > 0 } label ? label : env.EnvironmentName,
            AuthServices.PasskeyDomain(config), DemoMode.IsOn(env), mailer.IsOn));

    static async Task<Results<Ok<SessionResponse>, ProblemHttpResult>> ExploreDemo(
        SlipwayDbContext db, SignInManager<SlipwayUser> signIn, UserManager<SlipwayUser> users, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        // Whoever is signed in stays who they are: a second press must not swap an admin for a visitor.
        if (http.User.Identity?.IsAuthenticated is true)
            return TypedResults.Ok(Session(http));
        var visitor = DemoMode.NewVisitor(clock.GetUtcNow());
        // Not in the audit log, and neither is signing out: nothing deletes an entry, and a script could add them
        // without end, which would also push the sign-ins that matter off the admin's page.
        var created = await users.CreateAsync(visitor);
        if (!created.Succeeded)
            return TypedResults.Problem(statusCode: StatusCodes.Status500InternalServerError, title: "The demo could not be opened. Try again.");
        await DemoMode.ForgetOldVisitorsAsync(db, ct);
        await DemoGuests.ForgetOldAddressesAsync(db, clock.GetUtcNow(), ct);
        await signIn.SignInAsync(visitor, isPersistent: true);
        return TypedResults.Ok(new SessionResponse(visitor.UserName!, visitor.Role));
    }

    static async Task<Results<ContentHttpResult, ProblemHttpResult>> BeginEnrollment(
        BeginEnrollmentRequest request, SlipwayDbContext db, SignInManager<SlipwayUser> signIn,
        UserManager<SlipwayUser> users, IConfiguration config, HttpContext http, CancellationToken ct)
    {
        if (await EnrollmentRefusalAsync(request.SetupCode, db, config, http, ct) is { } refused)
            return refused;

        return await OptionsForNewPersonAsync(request.UserName, signIn, users);
    }

    /// <summary>For whoever is about to get an account, by set-up or by joining. Whether they may is asked before this.</summary>
    internal static async Task<Results<ContentHttpResult, ProblemHttpResult>> OptionsForNewPersonAsync(
        string? userName, SignInManager<SlipwayUser> signIn, UserManager<SlipwayUser> users)
    {
        // Before the browser makes a passkey: refused at the finish, it would leave the device one that
        // signs in to nothing. Identity's own rule, and the column's length.
        var allowed = users.Options.User.AllowedUserNameCharacters;
        if (userName is not { Length: > 0 and <= MaxUserName } name || !name.All(allowed.Contains))
            return TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: ProblemTitles.UserNameRefused);
        if (await users.FindByNameAsync(name) is not null)
            return TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: ProblemTitles.UserNameTaken);

        // Nothing exists before the ceremony succeeds. The options are made for a user who
        // does not exist yet; the finish creates them with the passkey, in one transaction.
        var options = await signIn.MakePasskeyCreationOptionsAsync(new PasskeyUserEntity
        {
            Id = Guid.CreateVersion7().ToString(),
            Name = name,
            DisplayName = name,
        });
        return TypedResults.Text(options, "application/json");
    }

    static async Task<Results<Ok<SessionResponse>, ProblemHttpResult>> CompleteEnrollment(
        CompleteEnrollmentRequest request, SlipwayDbContext db, SignInManager<SlipwayUser> signIn,
        UserManager<SlipwayUser> users, IConfiguration config, HttpContext http, CancellationToken ct)
    {
        if (await EnrollmentRefusalAsync(request.SetupCode, db, config, http, ct) is { } refused)
            return refused;

        PasskeyAttestationResult attested;
        try
        {
            attested = await signIn.PerformPasskeyAttestationAsync(request.Credential.GetRawText());
        }
        catch (InvalidOperationException)
        {
            // The challenge cookie is missing, expired or already spent: the framework
            // throws, which would otherwise be a 500.
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: ProblemTitles.NoCeremony);
        }
        // No detail: Identity's failure message can echo what the client sent ("got '<type>'"), and a
        // secret pasted into the wrong field must not come back in an error body.
        if (!attested.Succeeded)
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: ProblemTitles.PasskeyRefused);

        var user = new SlipwayUser { Id = attested.UserEntity.Id, UserName = attested.UserEntity.Name, Role = UserRole.Admin };
        var spent = SetupCode.Sha256Hex(request.SetupCode);
        var outcome = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // One enrollment at a time, and the checks repeated inside the transaction: two concurrent
            // finishes cannot both create an owner.
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext({AppNames.EnrollmentLock}))", ct);
            if (await db.Users.AnyAsync(u => u.Role == UserRole.Admin, ct))
                return ProblemTitles.AlreadyEnrolled;
            if (await db.UsedSetupCodes.AnyAsync(c => c.Sha256 == spent, ct))
                return ProblemTitles.SetupCodeRefused;

            var created = await users.CreateAsync(user);
            var stored = created.Succeeded ? await users.AddOrUpdatePasskeyAsync(user, attested.Passkey) : created;
            if (!stored.Succeeded)
                return string.Join("; ", stored.Errors.Select(e => e.Description));

            db.UsedSetupCodes.Add(new UsedSetupCode { Sha256 = spent });
            db.AuditEvents.Add(Audit(http, AuditEventKind.Enrollment, user.UserName!));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return null;
        });
        switch (outcome)
        {
            case null: break;
            case ProblemTitles.AlreadyEnrolled: return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: ProblemTitles.AlreadyEnrolled);
            case ProblemTitles.SetupCodeRefused: return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: ProblemTitles.SetupCodeRefused);
            default: return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Enrollment refused");
        }

        await signIn.SignInAsync(user, isPersistent: true);
        return TypedResults.Ok(new SessionResponse(user.UserName!, user.Role));
    }

    static async Task<ContentHttpResult> BeginSignIn(SignInManager<SlipwayUser> signIn) =>
        TypedResults.Text(await signIn.MakePasskeyRequestOptionsAsync(user: null), "application/json");

    static async Task<Results<Ok<SessionResponse>, ProblemHttpResult>> CompleteSignIn(
        JsonDocument credential, SignInManager<SlipwayUser> signIn, UserManager<SlipwayUser> users,
        SlipwayDbContext db, HttpContext http, CancellationToken ct)
    {
        // A document and not an element: the framework answers 500 to an empty body when it must bind a struct.
        using var presented = credential;

        // The assertion, then the sign-in, rather than PasskeySignInAsync: that returns a bare
        // Failed, and the page needs to tell "not registered here" from other refusals.
        PasskeyAssertionResult<SlipwayUser> asserted;
        try
        {
            asserted = await signIn.PerformPasskeyAssertionAsync(presented.RootElement.GetRawText());
        }
        catch (InvalidOperationException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: ProblemTitles.NoCeremony);
        }
        if (!asserted.Succeeded)
        {
            Refusals.Count(http, RefusalReason.Passkey);
            db.AuditEvents.Add(Audit(http, AuditEventKind.SignInFailed, AuditEvent.UnknownActor));
            await db.SaveChangesAsync(ct);
            // Identity's CredentialDoesNotBelongToUser: the passkey, or its user, is unknown here
            // [SOURCE@dotnet/aspnetcore@v10.0.13 src/Identity/Core/src/PasskeyHandler.cs:404-468].
            var unknown = asserted.Failure.Message.Contains("does not belong to the specified user", StringComparison.Ordinal);
            return TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized,
                title: unknown ? ProblemTitles.NotRegisteredHere : ProblemTitles.PasskeyRefused);
        }

        // As PasskeySignInAsync does: store the new sign count, then sign in.
        if (!(await users.AddOrUpdatePasskeyAsync(asserted.User, asserted.Passkey)).Succeeded)
        {
            // Another request changed this user in the meantime, as the same sign-in sent twice at once does.
            Refusals.Count(http, RefusalReason.Passkey);
            return TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized, title: ProblemTitles.PasskeyRefused);
        }
        await signIn.SignInAsync(asserted.User, isPersistent: true);
        db.AuditEvents.Add(Audit(http, AuditEventKind.SignInSucceeded, asserted.User.UserName!));
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new SessionResponse(asserted.User.UserName!, asserted.User.Role));
    }

    static async Task<NoContent> SignOut(
        SignInManager<SlipwayUser> signIn, UserManager<SlipwayUser> users, SlipwayDbContext db, AppNames.Cookies cookies, HttpContext http, CancellationToken ct)
    {
        // SignOutAsync deletes this browser's cookie only. Rotating the stamp refuses every copy of
        // it at its next check, at most one validation interval away.
        // A copy that was refused already changes nothing, or it could be sent again and again to fill the audit log.
        if (await signIn.ValidateSecurityStampAsync(http.User) is { } user
            && (await users.UpdateSecurityStampAsync(user)).Succeeded
            && user.Role != UserRole.Visitor)
        {
            db.AuditEvents.Add(Audit(http, AuditEventKind.SignOut, user.UserName!));
            await db.SaveChangesAsync(ct);
        }
        await signIn.SignOutAsync();
        // The token belongs to this user; a fresh one comes with the next sign-in.
        http.Response.Cookies.Delete(cookies.Csrf);
        return TypedResults.NoContent();
    }

    static Ok<SessionResponse> GetSession(HttpContext http) => TypedResults.Ok(Session(http));

    static SessionResponse Session(HttpContext http) =>
        new(http.User.Identity!.Name!, Enum.Parse<UserRole>(http.User.FindFirstValue(ClaimTypes.Role)!));

    const int ActivityShown = 20;

    /// <summary>The latest of the audit log. Without the addresses, which the database keeps for an incident.</summary>
    static async Task<Ok<List<ActivityResponse>>> ListActivity(SlipwayDbContext db, CancellationToken ct) =>
        TypedResults.Ok(await db.AuditEvents.AsNoTracking()
            .OrderByDescending(e => e.OccurredAt).ThenBy(e => e.Id).Take(ActivityShown)
            .Select(e => new ActivityResponse(e.OccurredAt, e.Kind, e.Actor)).ToListAsync(ct));

    static Ok<RefusalsResponse> GetRefusals(RefusalCounts counts) => TypedResults.Ok(new RefusalsResponse(counts.Since, counts.Read()));

    /// <summary>
    /// Null when enrollment may proceed: no owner yet, a setup code is configured, the presented one
    /// matches it, and it has not been spent. A spent code reads as any wrong one.
    /// </summary>
    static async Task<ProblemHttpResult?> EnrollmentRefusalAsync(string presented, SlipwayDbContext db, IConfiguration config, HttpContext http, CancellationToken ct)
    {
        if (await db.Users.AnyAsync(u => u.Role == UserRole.Admin, ct))
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: ProblemTitles.AlreadyEnrolled);
        var configured = config["Enrollment:SetupCode"] ?? "";
        // Matched first: a request without a code has nothing to hash.
        if (SetupCode.Matches(configured, presented))
        {
            var spent = SetupCode.Sha256Hex(presented);
            if (!await db.UsedSetupCodes.AnyAsync(c => c.Sha256 == spent, ct))
                return null;
        }
        Refusals.Count(http, RefusalReason.SetupCode);
        return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: ProblemTitles.SetupCodeRefused);
    }

    internal static AuditEvent Audit(HttpContext http, AuditEventKind kind, string actor) => new()
    {
        Kind = kind,
        Actor = actor,
        Environment = http.RequestServices.GetRequiredService<IHostEnvironment>().EnvironmentName,
        ConnectionAddress = http.Connection.RemoteIpAddress?.ToString(),
        OccurredAt = http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow(),
    };
}
