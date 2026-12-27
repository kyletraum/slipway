using System.ComponentModel;

namespace Slipway.Api;

public sealed record EventRequest(
    [property: Description("At most 200 characters.")]
    string Title,
    [property: Description("A moment, with its offset from UTC.")]
    DateTimeOffset StartsAt,
    [property: Description("At most 200 characters.")]
    string? Location,
    [property: Description("At most 2,000 characters.")]
    string? Description);

public sealed record EventResponse(
    Guid Id,
    string Title,
    [property: Description("UTC. Display it in the viewer's time zone.")]
    DateTimeOffset StartsAt,
    string? Location,
    string? Description,
    DateTimeOffset UpdatedAt);
