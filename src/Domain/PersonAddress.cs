namespace Slipway.Domain;

/// <summary>
/// An email address that somebody says is theirs. Until <see cref="ConfirmedAt"/> is set it means nothing: it gets
/// no message but its own link, and reserves nothing, so typing in another person's address does not take it from them.
/// </summary>
/// <remarks>A table of its own, because Identity has room for one address and a person may have several.</remarks>
public class PersonAddress
{
    /// <summary>The longest address that SMTP carries.</summary>
    public const int MaxLength = 254;

    /// <summary>Confirmed or not. Plenty for a person, and an end to what one account can store.</summary>
    public const int MostPerPerson = 5;

    public Guid Id { get; set; }
    public required string UserId { get; set; }
    /// <summary>As it was typed, which is how it is shown and written to.</summary>
    public required string Address { get; set; }
    /// <summary>What makes two addresses the same one: <see cref="Normalize"/>.</summary>
    public required string Normalized { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }
    /// <summary>The one an app writes to when it writes to one. Messages about the account go to every confirmed address.</summary>
    public bool IsMain { get; set; }

    /// <summary>
    /// Only the hash of the link's secret, so a copy of the database holds no link that works. Before the address is
    /// confirmed, the link confirms it. After, it is a way back in to the account.
    /// </summary>
    public string? LinkSha256 { get; set; }
    public DateTimeOffset? LinkExpiresAt { get; set; }

    public static string Normalize(string address) => address.ToLowerInvariant();
}
