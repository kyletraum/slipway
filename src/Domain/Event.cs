namespace Slipway.Domain;

/// <summary>The sample feature: something that happens at a time, that a person can add and edit.</summary>
public class Event
{
    public Guid Id { get; set; }
    public required string Title { get; set; }
    /// <summary>A moment, kept as UTC. The page shows it in the viewer's own time zone.</summary>
    public DateTimeOffset StartsAt { get; set; }
    public string? Location { get; set; }
    public string? Description { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public const int MaxTitle = 200, MaxLocation = 200, MaxDescription = 2000;
}
