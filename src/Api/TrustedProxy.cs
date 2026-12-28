using Microsoft.AspNetCore.HttpOverrides;

namespace Slipway.Api;

/// <summary>
/// The visitor's own address and scheme, when a hosting platform's proxy stands in front of the app.
/// Off unless <c>Proxy:Trusted</c> is true: with no proxy, any caller could write the headers itself.
/// </summary>
/// <remarks>
/// Turn it on only where the proxy is the one way in. Then the last X-Forwarded-For entry is the proxy's
/// own, and everything before it is whatever the caller sent, so exactly one entry is read.
/// </remarks>
static class TrustedProxy
{
    public static bool IsConfigured(IConfiguration config) => config.GetValue("Proxy:Trusted", false);

    public static void UseTrustedProxy(this WebApplication app)
    {
        if (!IsConfigured(app.Configuration))
            return;
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1,
        };
        // The defaults accept loopback only, and a platform's proxy has no fixed address to list.
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        app.UseForwardedHeaders(options);
    }
}
