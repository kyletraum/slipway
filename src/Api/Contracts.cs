using System.ComponentModel;
using Slipway.Domain;

namespace Slipway.Api;

// Explicit request and response records in BOTH directions, and no entity is ever bound from a
// request: a bound entity would let a caller set any of its columns. The app's own are in App/.

public sealed record HealthResponse(string Status);

// Authentication. No response carries a credential: the passkey options are Identity's own WebAuthn
// JSON, which holds a challenge and public identifiers only.

public sealed record AuthStateResponse(
    [property: Description("Whether an owner, who is the admin, has enrolled. Before that, the page offers set-up instead of sign-in.")]
    bool Enrolled,
    [property: Description("The environment's name, shown on the sign-in page before authentication.")]
    string Environment,
    [property: Description("The host name passkeys belong to. At any other address the page says where to go instead.")]
    string PasskeyDomain,
    [property: Description("Whether this is a public demo, which anybody may enter without an account.")]
    bool Demo);

public sealed record BeginEnrollmentRequest(
    [property: Description("The first-run setup code. Spaces, hyphens and case are ignored.")]
    string SetupCode,
    [property: Description("Unaccented letters, digits and - . _ @ +, at most 256 characters.")]
    string UserName);

public sealed record CompleteEnrollmentRequest(
    [property: Description("The same setup code, presented again with the passkey.")]
    string SetupCode,
    [property: Description("The browser's PublicKeyCredential.toJSON() from navigator.credentials.create().")]
    System.Text.Json.JsonElement Credential);

public sealed record SessionResponse(
    string UserName,
    [property: Description("What the page offers this person. The API checks it again on every request.")]
    UserRole Role);

public sealed record ActivityResponse(
    [property: Description("UTC. Display it in the viewer's time zone.")]
    DateTimeOffset OccurredAt,
    AuditEventKind Kind,
    [property: Description("The user name it is about, or \"unknown\" for a passkey that is not registered here.")]
    string Actor);

public sealed record RefusalsResponse(
    [property: Description("When the app last started, and the counts began. UTC. Display it in the viewer's time zone.")]
    DateTimeOffset CountedSince,
    List<RefusalCountResponse> Counts);

public sealed record RefusalCountResponse(
    RefusalReason Reason,
    long LastHour,
    [property: Description("The last 24 hours, the last one among them.")]
    long LastDay);

public sealed record CsrfTokenResponse(
    [property: Description("Send it as the X-CSRF-TOKEN header on every unsafe request. Bound to the signed-in user: fetch a new one after every sign-in.")]
    string Token);

/// <summary>
/// The ProblemDetails titles the authentication routes answer with. Part of the contract: the page
/// tells one refusal from another by its title, never its status.
/// </summary>
public static class ProblemTitles
{
    public const string SetupCodeRefused = "Setup code not accepted";
    public const string AlreadyEnrolled = "An owner is already enrolled";
    public const string UserNameRefused = "Use only unaccented letters, digits and - . _ @ + in the user name, and at most 256 characters.";
    public const string UserNameTaken = "That user name is taken. Choose another.";
    public const string NoCeremony = "No passkey ceremony is underway";
    public const string PasskeyRefused = "Passkey not accepted";
    public const string NotRegisteredHere = "This passkey isn't registered with this app";
    public const string CsrfTokenRefused = "CSRF token missing or invalid";
    public const string TooManySignInAttempts = "Too many sign-in attempts. Try again in about a minute.";
    public const string TooManyChanges = "You have made a lot of changes. Try again in about ten minutes.";
    public const string TooManyReads = "Too many requests. Try again in about a minute.";
    public const string DemoFull = "The demo is full. You can still change the events that are here.";
}
