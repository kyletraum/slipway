namespace Slipway.Domain;

/// <summary>
/// An address that an admin has asked to join. Whoever opens the link in its mail makes an account with it, and the row
/// goes. There is one for an address at a time, so that a newer link ends the older one.
/// </summary>
public class Invitation
{
    public Guid Id { get; set; }
    /// <summary>As it was typed, which is how it is shown and written to.</summary>
    public required string Address { get; set; }
    /// <summary>What makes two addresses the same one: <see cref="PersonAddress.Normalize"/>.</summary>
    public required string Normalized { get; set; }
    /// <summary>It is good only while they are an admin.</summary>
    public required string InvitedById { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Only the hash of the link's secret, so a copy of the database holds no link that works.</summary>
    public required string LinkSha256 { get; set; }
    public DateTimeOffset LinkExpiresAt { get; set; }
}
