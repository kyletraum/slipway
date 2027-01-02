using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Slipway.Api;

/// <summary>
/// A fixed window over the anonymous authentication endpoints. There is
/// no password to guess and no lockout; this bounds the setup-code checks and the
/// failed-sign-in audit rows any local process can cause.
/// </summary>
/// <remarks>
/// A named policy, so that only these endpoints use it up. On loopback every
/// caller has the same address, so they share one window. Behind a trusted proxy
/// (<see cref="TrustedProxy"/>) each visitor has their own, or one of them could keep everybody else
/// from signing in.
/// </remarks>
public sealed class SignInRateLimit
{
    public const string Policy = "sign-in";

    /// <summary>
    /// A sign-in or an enrollment is two requests (options, then
    /// finish), so ten a minute is five attempts: room for a person retrying, none for a loop.
    /// </summary>
    public int PermitLimit { get; set; } = 10;
    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);

    public static void AddSignInRateLimit(IServiceCollection services, IConfiguration config)
    {
        services.Configure<SignInRateLimit>(config.GetSection("RateLimits:SignIn"));
        services.Configure<VisitorLimit>(config.GetSection("RateLimits:Visitor"));
        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>().Configure<IOptions<SignInRateLimit>, IOptions<VisitorLimit>>((o, limits, visitor) =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests; // the in-box default is 503
            o.AddPolicy(Policy, http => RateLimitPartition.GetFixedWindowLimiter(
                Caller(http, config), _ => new()
                {
                    PermitLimit = limits.Value.PermitLimit,
                    Window = limits.Value.Window,
                    QueueLimit = 0,
                }));
            o.AddPolicy(VisitorLimit.Policy, http => VisitorLimit.Partition(
                http, Caller(http, config), visitor.Value));
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http => VisitorLimit.ReadPartition(
                http, Caller(http, config), visitor.Value));
            // The response and a count, and nothing logged: no partition key, no body.
            o.OnRejected = async (context, ct) =>
            {
                Refusals.Count(context.HttpContext, RefusalReason.TooMany);
                // The lease's RetryAfter is the window's length, not the time left in it.
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                    context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
                var changes = context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == VisitorLimit.Policy;
                await TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests,
                        title: VisitorLimit.IsRead(context.HttpContext) ? ProblemTitles.TooManyReads
                            : changes ? ProblemTitles.TooManyChanges : ProblemTitles.TooManySignInAttempts)
                    .ExecuteAsync(context.HttpContext);
            };
        });
    }

    /// <summary>Whose window it is. Everybody's, where no proxy says who is asking.</summary>
    internal static string Caller(HttpContext http, IConfiguration config) =>
        TrustedProxy.IsConfigured(config) ? Visitor(http.Connection.RemoteIpAddress) : "";

    /// <summary>
    /// The address, or for IPv6 its /64: one connection is handed at least that many addresses, and
    /// could otherwise take a new window with each.
    /// </summary>
    static string Visitor(IPAddress? address)
    {
        if (address is null)
            return "";
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        return address.AddressFamily == AddressFamily.InterNetworkV6
            ? Convert.ToHexString(address.GetAddressBytes().AsSpan(0, 8))
            : address.ToString();
    }
}
