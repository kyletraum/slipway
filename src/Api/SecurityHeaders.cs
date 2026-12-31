using System.Net;

namespace Slipway.Api;

/// <summary>
/// The headers on every response the Api
/// produces, refusals and errors included.
/// </summary>
/// <remarks>
/// Written in <c>Response.OnStarting</c>, not before <c>next()</c>: the exception handler clears the
/// response's headers before writing a 500. And registered first, so
/// every later middleware's response carries them. The one response without them is host filtering's
/// 400, which wraps the whole pipeline and refuses before any application code runs.
/// </remarks>
static class SecurityHeaders
{
    /// <summary>
    /// The published page's policy, which the built bundle runs under with no
    /// violation. On every response: a JSON body ignores it,
    /// and frame-ancestors works only as a header, never in a meta tag.
    /// </summary>
    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; "
        + "frame-ancestors 'none'; base-uri 'none'; form-action 'self'; object-src 'none'";

    /// <summary>
    /// Everything off but WebAuthn for this origin: a deny-all policy would switch passkeys off for
    /// the app itself.
    /// </summary>
    public const string PermissionsPolicy =
        "accelerometer=(), autoplay=(), camera=(), display-capture=(), encrypted-media=(), fullscreen=(), "
        + "geolocation=(), gyroscope=(), magnetometer=(), microphone=(), midi=(), payment=(), "
        + "picture-in-picture=(), screen-wake-lock=(), usb=(), xr-spatial-tracking=(), "
        + "publickey-credentials-get=(self), publickey-credentials-create=(self)";

    /// <summary>How long a browser remembers to use only HTTPS for this host: a year.</summary>
    static readonly string InsistOnHttps = $"max-age={(long)TimeSpan.FromDays(365).TotalSeconds}";

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers["Content-Security-Policy"] = ContentSecurityPolicy;
                headers["X-Content-Type-Options"] = "nosniff";
                headers["Referrer-Policy"] = "no-referrer";
                headers["X-Frame-Options"] = "DENY";
                headers["Permissions-Policy"] = PermissionsPolicy;
                if (context.Request.IsHttps && !IsThisMachine(context.Request.Host.Host))
                    headers.StrictTransportSecurity = InsistOnHttps;
                return Task.CompletedTask;
            });
            await next(context);
        });

    /// <summary>
    /// A name for the browser's own machine, which must never be told to insist on HTTPS: the browser would
    /// remember it for every port, and each other app on the machine would stop answering.
    /// </summary>
    static bool IsThisMachine(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
        || IPAddress.TryParse(host, out _);
}
