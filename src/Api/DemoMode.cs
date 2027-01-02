using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Slipway.Domain;
using Slipway.Infrastructure;

namespace Slipway.Api;

/// <summary>
/// A public demo: anybody may come in as a visitor, with no account, and look. <see cref="DemoGuests"/> is how they come to
/// change something. Only the environment named Demo is
/// one. Everywhere else the way in is not mapped at all, so there is nothing to refuse, or to forget to.
/// </summary>
static class DemoMode
{
    public static bool IsOn(IHostEnvironment environment) => environment.IsEnvironment(SampleData.Demo);

    /// <summary>Here for the demo, without an account: their session ends with it.</summary>
    public static bool IsVisiting(ClaimsPrincipal user) => user.IsInRole(nameof(UserRole.Visitor)) || user.IsInRole(nameof(UserRole.Guest));

    /// <summary>The build-time OpenAPI tool runs the app to describe it, and serves nobody.</summary>
    static bool IsBeingDescribed => System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider";

    public static bool MapsTheWayIn(IServiceProvider services) =>
        IsOn(services.GetRequiredService<IHostEnvironment>()) || IsBeingDescribed;

    /// <summary>
    /// Forgets all but the latest visitors. Somebody forgotten who is still there is shown the way in again.
    /// </summary>
    public static async Task ForgetOldVisitorsAsync(SlipwayDbContext db, CancellationToken ct)
    {
        var visitors = db.Users.Where(u => u.Role == UserRole.Visitor);
        var oldestKept = await visitors.OrderByDescending(u => u.Id).Select(u => u.Id).Skip(VisitorLimit.MaxVisitors - 1).FirstOrDefaultAsync(ct);
        if (oldestKept is not null)
            await visitors.Where(u => string.Compare(u.Id, oldestKept) < 0).ExecuteDeleteAsync(ct);
    }

    /// <summary>A user of their own for each visitor: with a shared one, signing out would end everybody's session.</summary>
    /// <remarks>The id begins with the time, so that the order of the ids is the order they came in.</remarks>
    public static SlipwayUser NewVisitor(DateTimeOffset now) =>
        new() { Id = Guid.CreateVersion7(now).ToString(), UserName = "visitor-" + RandomNumberGenerator.GetHexString(10, lowercase: true), Role = UserRole.Visitor };
}

/// <summary>
/// How much one guest of a demo may change, on the whole of the app's API, and how much anybody may read who is not a
/// member or an admin, on every route. A new feature is covered without asking for it.
/// </summary>
public sealed class VisitorLimit
{
    public const string Policy = "visitor-changes";

    /// <summary>
    /// How many visitors a demo remembers. Each is a user, and a new one is a click away, so without an end to
    /// them a script could fill the database.
    /// </summary>
    public const int MaxVisitors = 1000;

    /// <summary>Plenty for a person trying things out, and slow for a script.</summary>
    public int PermitLimit { get; set; } = 30;
    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>The page reads a few times for each thing a person does, and several people may share an address.</summary>
    public int ReadLimit { get; set; } = 300;
    public TimeSpan ReadWindow { get; set; } = TimeSpan.FromMinutes(1);

    /// <param name="address">Not the guest's user name: another email address gets a new one.</param>
    internal static RateLimitPartition<string> Partition(HttpContext http, string address, VisitorLimit limits) =>
        IsRead(http) || !DemoMode.IsVisiting(http.User)
            ? RateLimitPartition.GetNoLimiter("unlimited")
            : RateLimitPartition.GetFixedWindowLimiter("visitor " + address, _ => new()
            {
                PermitLimit = limits.PermitLimit,
                Window = limits.Window,
                QueueLimit = 0,
            });

    /// <summary>Strangers too, because the few things they may read also ask the database.</summary>
    internal static RateLimitPartition<string> ReadPartition(HttpContext http, string address, VisitorLimit limits) =>
        !IsRead(http) || http.User.IsInRole(nameof(UserRole.Member)) || http.User.IsInRole(nameof(UserRole.Admin))
            ? RateLimitPartition.GetNoLimiter("unlimited")
            : RateLimitPartition.GetFixedWindowLimiter("reader " + address, _ => new()
            {
                PermitLimit = limits.ReadLimit,
                Window = limits.ReadWindow,
                QueueLimit = 0,
            });

    internal static bool IsRead(HttpContext http) => HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method);
}
