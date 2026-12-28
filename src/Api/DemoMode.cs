using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Slipway.Domain;
using Slipway.Infrastructure;

namespace Slipway.Api;

/// <summary>
/// A public demo: anybody may come in as a visitor, with no account. Only the environment named Demo is
/// one. Everywhere else the way in is not mapped at all, so there is nothing to refuse, or to forget to.
/// </summary>
static class DemoMode
{
    public static bool IsOn(IHostEnvironment environment) => environment.IsEnvironment(SampleData.Demo);

    /// <summary>The build-time OpenAPI tool runs the app to describe it, and serves nobody.</summary>
    static bool IsBeingDescribed => System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider";

    public static bool MapsTheWayIn(IServiceProvider services) =>
        IsOn(services.GetRequiredService<IHostEnvironment>()) || IsBeingDescribed;

    /// <summary>A user of their own for each visitor: with a shared one, signing out would end everybody's session.</summary>
    public static SlipwayUser NewVisitor() =>
        new() { UserName = "visitor-" + RandomNumberGenerator.GetHexString(10, lowercase: true), Role = UserRole.Visitor };
}

/// <summary>
/// How much one visitor may change. On the whole of the app's API, so a new feature is covered without
/// asking for it. Members and admins are not limited, and neither is reading.
/// </summary>
public sealed class VisitorLimit
{
    public const string Policy = "visitor-changes";

    /// <summary>Plenty for a person trying things out, and slow for a script.</summary>
    public int PermitLimit { get; set; } = 30;
    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(10);

    /// <param name="address">Not the visitor's user name: a new one is a click away.</param>
    internal static RateLimitPartition<string> Partition(HttpContext http, string address, VisitorLimit limits) =>
        HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method) || !http.User.IsInRole(nameof(UserRole.Visitor))
            ? RateLimitPartition.GetNoLimiter("unlimited")
            : RateLimitPartition.GetFixedWindowLimiter("visitor " + address, _ => new()
            {
                PermitLimit = limits.PermitLimit,
                Window = limits.Window,
                QueueLimit = 0,
            });
}
