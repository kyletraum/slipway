using System.Buffers.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Slipway.Domain;
using Slipway.Infrastructure;

namespace Slipway.Api;

/// <summary>A person's own passkeys: one for each device that does not share them, and none for a device that is gone.</summary>
public static class PasskeyEndpoints
{
    /// <summary>Plenty for a person, and an end to what one account can store.</summary>
    public const int MostPerPerson = 10;
    public const int MaxName = 64;

    public static void MapPasskeyApi(this RouteGroupBuilder v1)
    {
        // Not visitors: a demo's visitor has no account to keep.
        var mine = v1.MapGroup("/passkeys").WithTags("Passkeys").AllowRoles(UserRole.Member, UserRole.Admin);
        mine.MapGet("/", List).WithName("ListPasskeys");
        mine.MapPost("/options", BeginAdd).WithName("BeginAddPasskey")
            .WithDescription("Takes an answer from a passkey the person has, and gives what the browser needs to make another.")
            .Produces(StatusCodes.Status200OK, contentType: "application/json")
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesValidationProblem(Endpoints.Unprocessable422);
        mine.MapPost("/", CompleteAdd).WithName("AddPasskey")
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesValidationProblem(Endpoints.Unprocessable422);
        mine.MapPost("/{id}/name", Rename).WithName("RenamePasskey")
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesValidationProblem(Endpoints.Unprocessable422);
        mine.MapPost("/{id}/remove", Remove).WithName("RemovePasskey")
            .WithDescription("Ends every other session of this person too, because the device that is gone may have one.")
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    static async Task<Results<Ok<List<PasskeyResponse>>, UnauthorizedHttpResult>> List(UserManager<SlipwayUser> users, HttpContext http) =>
        await users.GetUserAsync(http.User) is { } person
            ? TypedResults.Ok((await users.GetPasskeysAsync(person)).OrderBy(p => p.CreatedAt)
                .Select(p => new PasskeyResponse(Base64Url.EncodeToString(p.CredentialId), p.Name, p.CreatedAt)).ToList())
            : TypedResults.Unauthorized();

    static async Task<Results<ContentHttpResult, ProblemHttpResult>> BeginAdd(
        BeginAddPasskeyRequest request, SignInManager<SlipwayUser> signIn, UserManager<SlipwayUser> users, HttpContext http)
    {
        // Before the browser makes one: refused at the finish, it would leave the device a passkey that opens nothing.
        if (NameFrom(request.Name) is null)
            return NameRefused();
        var (person, refused) = await PasskeyCheck.VerifyAsync(request.Credential, signIn, users, http);
        if (person is null)
            return refused!;
        if ((await users.GetPasskeysAsync(person)).Count >= MostPerPerson)
            return Conflict(ProblemTitles.TooManyPasskeys);
        return TypedResults.Text(await CreationOptionsAsync(signIn, person), "application/json");
    }

    static async Task<Results<NoContent, ProblemHttpResult>> CompleteAdd(
        AddPasskeyRequest request, SlipwayDbContext db, SignInManager<SlipwayUser> signIn, UserManager<SlipwayUser> users,
        IMailer mailer, HttpContext http, CancellationToken ct)
    {
        if (NameFrom(request.Name) is not { } name)
            return NameRefused();
        // The challenge was given for one person, after a passkey of theirs answered. That is what allows this.
        var me = users.GetUserId(http.User)!;
        var (made, refused) = await AttestAsync(request.Credential, me, signIn, http);
        if (made is null)
            return refused!;
        made.Name = name;
        string? userName = null;
        var refusal = await Account.OneAtATimeAsync(db, me, async () =>
        {
            if (await users.FindByIdAsync(me) is not { } person)
                return ProblemTitles.PasskeyRefused;
            if ((await users.GetPasskeysAsync(person)).Count >= MostPerPerson)
                return ProblemTitles.TooManyPasskeys;
            if (!(await users.AddOrUpdatePasskeyAsync(person, made)).Succeeded)
                return ProblemTitles.PasskeyRefused;
            userName = person.UserName!;
            db.AuditEvents.Add(AuthEndpoints.Audit(http, AuditEventKind.PasskeyAdded, userName));
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);
        if (refusal is not null)
            return Conflict(refusal);
        await Account.TellAsync(mailer, await Account.ConfirmedAddressesAsync(db, me, ct), userName!, $"A passkey named \"{name}\" was added to your account.");
        return TypedResults.NoContent();
    }

    static async Task<Results<NoContent, NotFound, ProblemHttpResult>> Rename(
        string id, RenamePasskeyRequest request, SlipwayDbContext db, UserManager<SlipwayUser> users, HttpContext http, CancellationToken ct)
    {
        if (NameFrom(request.Name) is not { } name)
            return NameRefused();
        var me = users.GetUserId(http.User)!;
        var refusal = await Account.OneAtATimeAsync(db, me, async () =>
        {
            if (await FindAsync(users, me, id) is not ({ } person, { } passkey))
                return NotThere;
            passkey.Name = name;
            return (await users.AddOrUpdatePasskeyAsync(person, passkey)).Succeeded ? null : ProblemTitles.PasskeyRefused;
        }, ct);
        return refusal switch { null => TypedResults.NoContent(), NotThere => TypedResults.NotFound(), _ => Conflict(refusal) };
    }

    static async Task<Results<NoContent, NotFound, ProblemHttpResult>> Remove(
        string id, RemovePasskeyRequest request, SlipwayDbContext db, SignInManager<SlipwayUser> signIn, UserManager<SlipwayUser> users,
        IMailer mailer, HttpContext http, CancellationToken ct)
    {
        var (verified, refused) = await PasskeyCheck.VerifyAsync(request.Credential, signIn, users, http);
        if (verified is null)
            return refused!;
        SlipwayUser? person = null;
        string? name = null;
        var refusal = await Account.OneAtATimeAsync(db, verified.Id, async () =>
        {
            (person, var passkey) = await FindAsync(users, verified.Id, id);
            if (person is null || passkey is null)
                return NotThere;
            if ((await users.GetPasskeysAsync(person)).Count == 1)
                return ProblemTitles.LastPasskey;
            name = passkey.Name;
            // The stamp too: a lost phone is signed in, and its session would outlive its passkey.
            if (!(await users.RemovePasskeyAsync(person, passkey.CredentialId)).Succeeded || !(await users.UpdateSecurityStampAsync(person)).Succeeded)
                return ProblemTitles.PasskeyRefused;
            db.AuditEvents.Add(AuthEndpoints.Audit(http, AuditEventKind.PasskeyRemoved, person.UserName!));
            await db.SaveChangesAsync(ct);
            return null;
        }, ct);
        if (refusal is not null)
            return refusal == NotThere ? TypedResults.NotFound() : Conflict(refusal);
        await signIn.SignInAsync(person!, isPersistent: true); // this browser stays
        await Account.TellAsync(mailer, await Account.ConfirmedAddressesAsync(db, person!.Id, ct), person.UserName!,
            $"A passkey{(name is null ? "" : $" named \"{name}\"")} was removed from your account, and every other browser was signed out.");
        return TypedResults.NoContent();
    }

    const string NotThere = "not there";

    static async Task<(SlipwayUser? Person, UserPasskeyInfo? Passkey)> FindAsync(UserManager<SlipwayUser> users, string userId, string id) =>
        Base64Url.IsValid(id) && await users.FindByIdAsync(userId) is { } person
            ? (person, await users.GetPasskeyAsync(person, Base64Url.DecodeFromChars(id)))
            : (null, null);

    /// <summary>What the browser needs to make a passkey for somebody who has an account.</summary>
    public static Task<string> CreationOptionsAsync(SignInManager<SlipwayUser> signIn, SlipwayUser person) =>
        signIn.MakePasskeyCreationOptionsAsync(new() { Id = person.Id, Name = person.UserName!, DisplayName = person.UserName! });

    /// <summary>The new passkey, if it was made for this person's challenge.</summary>
    public static async Task<(UserPasskeyInfo? Passkey, ProblemHttpResult? Refused)> AttestAsync(
        JsonElement credential, string userId, SignInManager<SlipwayUser> signIn, HttpContext http)
    {
        PasskeyAttestationResult attested;
        try
        {
            attested = await signIn.PerformPasskeyAttestationAsync(credential.GetRawText());
        }
        catch (InvalidOperationException)
        {
            return (null, TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: ProblemTitles.NoCeremony));
        }
        if (attested.Succeeded && attested.UserEntity.Id == userId)
            return (attested.Passkey, null);
        Refusals.Count(http, RefusalReason.Passkey);
        return (null, TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: ProblemTitles.PasskeyRefused));
    }

    /// <summary>It goes into an email, so no line break that could add a paragraph to it.</summary>
    static string? NameFrom(string? text) =>
        text?.Trim() is { Length: > 0 and <= MaxName } name && !name.Any(char.IsControl) ? name : null;

    static ProblemHttpResult NameRefused() =>
        Endpoints.Unprocessable(new() { ["name"] = [$"Enter a name of at most {MaxName} characters, such as Work laptop."] });

    static ProblemHttpResult Conflict(string title) => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: title);
}
