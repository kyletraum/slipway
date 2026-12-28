using Microsoft.EntityFrameworkCore;
using Slipway.Domain;

namespace Slipway.Infrastructure;

/// <summary>
/// The app's invented data. A new feature adds its rows to all three methods. The platform's tables are
/// not the app's to clear: people, passkeys and the audit log outlive a reset.
/// </summary>
public static class AppSampleData
{
    /// <summary>Whether the app holds any data, sample or not.</summary>
    public static Task<bool> ExistsAsync(SlipwayDbContext db, CancellationToken ct) => db.Events.AnyAsync(ct);

    public static Task ClearAsync(SlipwayDbContext db, CancellationToken ct) => db.Events.ExecuteDeleteAsync(ct);

    /// <summary>Dated from today, so a demo always has events behind it and ahead of it.</summary>
    public static void Add(SlipwayDbContext db, DateTimeOffset now)
    {
        var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        db.Events.AddRange(
            Event(-45, 18, "Autumn lecture: how tides are predicted", "Harbor Hall", "Doors open half an hour before."),
            Event(-20, 17, "Committee meeting", "The Boathouse, upstairs", "Budget, the spring program and the leaking roof."),
            Event(-6, 15, "Knot-tying workshop", "The Boathouse", "Rope is provided. Beginners welcome."),
            Event(3, 17, "Open evening", "Harbor Hall", "Meet the members and see the workshop."),
            Event(10, 14, "Guided walk along the old quay", "Meet at the lighthouse", "About three miles, mostly flat. Bring a coat."),
            Event(24, 18, "Model boat building", "The Boathouse", null),
            Event(52, 16, "Annual general meeting", "Harbor Hall", "Reports, elections and cake."),
            Event(90, 13, "Regatta day", null, "The place is still to be agreed."));

        Event Event(int days, int hour, string title, string? location, string? description) => new()
        {
            Title = title, StartsAt = today.AddDays(days).AddHours(hour), Location = location, Description = description,
        };
    }
}
