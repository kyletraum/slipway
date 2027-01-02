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
    bool Demo,
    [property: Description("Whether somebody who lost their passkey can ask for a link by email. It says nothing about any one person.")]
    bool WayBackIn);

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

public sealed record AddressesResponse(
    [property: Description("Whether this copy can send email. Without it no address can be added.")]
    bool EmailIsOn,
    List<AddressResponse> Addresses);

public sealed record AddressResponse(
    Guid Id,
    string Address,
    [property: Description("Until it is confirmed it gets no message but its own link, and does nothing else.")]
    bool Confirmed,
    bool IsMain);

public sealed record AddAddressRequest(
    string Address,
    [property: Description("The passkey's answer to the options from /auth/passkey-check/options, as PublicKeyCredential.toJSON() gives it.")]
    System.Text.Json.JsonElement Credential);

public sealed record RemoveAddressRequest(
    [property: Description("The passkey's answer, as for adding an address.")]
    System.Text.Json.JsonElement Credential);

public sealed record ConfirmAddressRequest(
    [property: Description("What follows the = in the emailed link.")]
    string Secret);

public sealed record PasskeyResponse(
    string Id,
    [property: Description("What the person calls it. Null for one made before it could be named.")]
    string? Name,
    [property: Description("UTC. Display it in the viewer's time zone.")]
    DateTimeOffset CreatedAt);

public sealed record BeginAddPasskeyRequest(
    string Name,
    [property: Description("The answer of a passkey the person has, as for adding an address.")]
    System.Text.Json.JsonElement Credential);

public sealed record AddPasskeyRequest(
    [property: Description("What the person calls it, such as the device that keeps it. At most 64 characters.")]
    string Name,
    [property: Description("The browser's PublicKeyCredential.toJSON() from navigator.credentials.create().")]
    System.Text.Json.JsonElement Credential);

public sealed record RenamePasskeyRequest(string Name);

public sealed record RemovePasskeyRequest(
    [property: Description("The answer of any passkey the person has, the one to remove included.")]
    System.Text.Json.JsonElement Credential);

public sealed record AskForWayBackInRequest(
    [property: Description("An address that the person confirmed.")]
    string Address);

public sealed record BeginWayBackInRequest(
    [property: Description("What follows the = in the emailed link.")]
    string Secret);

public sealed record CompleteWayBackInRequest(
    [property: Description("The same secret, presented again with the new passkey.")]
    string Secret,
    [property: Description("The browser's PublicKeyCredential.toJSON() from navigator.credentials.create().")]
    System.Text.Json.JsonElement Credential);

public sealed record InvitationsResponse(
    [property: Description("Whether this copy can send email. Without it nobody can be invited.")]
    bool EmailIsOn,
    List<InvitationResponse> Invitations);

public sealed record InvitationResponse(
    Guid Id,
    string Address,
    [property: Description("The user name of the admin who sent it.")]
    string InvitedBy,
    [property: Description("UTC. Display it in the viewer's time zone.")]
    DateTimeOffset ExpiresAt,
    [property: Description("False once it is too old, or whoever sent it is no longer an admin. Inviting the address again makes a new one.")]
    bool Works);

public sealed record InviteRequest(
    string Address,
    [property: Description("The admin's passkey's answer, as for adding an address.")]
    System.Text.Json.JsonElement Credential);

public sealed record BeginJoinRequest(
    [property: Description("What follows the = in the emailed link.")]
    string Secret,
    [property: Description("Unaccented letters, digits and - . _ @ +, at most 256 characters.")]
    string UserName);

public sealed record CompleteJoinRequest(
    [property: Description("The same secret, presented again with the new passkey.")]
    string Secret,
    [property: Description("The browser's PublicKeyCredential.toJSON() from navigator.credentials.create().")]
    System.Text.Json.JsonElement Credential);

public sealed record AddressConfirmedResponse(string UserName, string Address);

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
    public const string EmailIsOff = "This copy of the app sends no email, so it cannot send you a link.";
    public const string EmailFailed = "The email could not be sent, and nothing has changed. Try again in a few minutes.";
    public const string TooManyEmails = "Too many emails have been asked for. Try again later.";
    public const string TooManyAddresses = "You have as many addresses as one person may have. Remove one first.";
    public const string AddressConfirmedAlready = "That address is already confirmed.";
    public const string AddressNotConfirmed = "Confirm the address first.";
    public const string AddressTaken = "This address belongs to another account.";
    public const string AlreadyHere = "Somebody here already has that address.";
    public const string LastAddress = "This is your only confirmed address. Add and confirm another one before you remove it.";
    public const string TooManyPasskeys = "You have as many passkeys as one person may have. Remove one first.";
    public const string LastPasskey = "This is your only passkey. Add another one before you remove it.";
    public const string LinkRefused = "This link no longer works. It may be used already, or too old, or replaced by a newer one.";
    public const string SignedInAlready = "You are signed in to an account in this browser. To try the demo as a guest, sign out first, or open the link in another browser.";
    public const string DemoFull = "The demo is full. You can still change the events that are here.";
}
