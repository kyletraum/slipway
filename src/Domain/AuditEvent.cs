namespace Slipway.Domain;

/// <summary>
/// One authentication event. APPEND-ONLY: a trigger refuses UPDATE, DELETE and TRUNCATE. The API's
/// login holds no such grant either, and cannot remove the trigger.
/// </summary>
/// <remarks>
/// <see cref="Actor"/> is a value, never a foreign key into Identity's user table, so
/// <c>reset-owner</c> can remove the user without rewriting history. No column ever holds a secret:
/// not the setup code, not a passkey assertion, not a cookie or a token.
/// </remarks>
public class AuditEvent
{
    public Guid Id { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public AuditEventKind Kind { get; set; }
    /// <summary>The user name the event is about, or <see cref="UnknownActor"/>.</summary>
    public required string Actor { get; set; }
    /// <summary>What was acted on, where the kind has a subject; null where it does not.</summary>
    public string? Subject { get; set; }
    /// <summary>The environment the event happened in, e.g. "Development".</summary>
    public required string Environment { get; set; }
    /// <summary>The connection's remote address as the API saw it.</summary>
    public string? ConnectionAddress { get; set; }

    /// <summary>A failed sign-in whose passkey names no user here.</summary>
    public const string UnknownActor = "unknown";
}

/// <summary>The kinds of authentication event recorded.</summary>
public enum AuditEventKind
{
    Enrollment,
    SignInSucceeded,
    SignInFailed,
    SignOut,
    SessionsRevoked,
    OwnerReset,
    AddressConfirmed,
    AddressRemoved,
    PasskeyAdded,
    PasskeyRemoved,
    WayBackUsed,
    InvitationSent,
    Joined,
}
