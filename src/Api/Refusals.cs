using Slipway.Naming;

namespace Slipway.Api;

/// <summary>
/// One line per refused request, naming the layer that refused it. A browser test
/// cannot read the answer to a request its attacking page cannot read, nor see the cookie Chromium
/// sent on it; this line is where both are read instead.
/// </summary>
/// <remarks>
/// No secret: the path without its query string, the Sec-Fetch-Site value (cut short: a non-browser
/// client sets it to anything), and whether the session cookie ARRIVED, never its value. Nor can the
/// caller forge a line: the path is written as a URL carries it, and the method and the header without control
/// characters.
/// </remarks>
public static class Refusals
{
    public const string Category = nameof(Slipway) + ".Api.Refusals";

    /// <summary>Counted, and not written down: a script can cause these as fast as it can ask.</summary>
    public static void Count(HttpContext http, RefusalReason reason) =>
        http.RequestServices.GetRequiredService<RefusalCounts>().Add(reason);

    /// <summary>Written down, and counted.</summary>
    public static void Log(HttpContext http, RefusalReason reason)
    {
        Count(http, reason);
        var layer = reason switch
        {
            RefusalReason.CrossSite => "cross-site",
            RefusalReason.CsrfToken => "csrf-token",
            RefusalReason.NoSession => "no-session",
            _ => "role",
        };
        var site = http.Request.Headers[CrossSiteWrites.Header].ToString();
        if (site.Length > 32) site = site[..32];
        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(Category).LogInformation(
            "Refused by {Layer}: {Method} {Path} Sec-Fetch-Site={Site} session-cookie={SessionCookie}",
            layer, Printable(http.Request.Method), http.Request.Path.ToUriComponent(), site.Length > 0 ? Printable(site) : "-",
            http.Request.Cookies.ContainsKey(http.RequestServices.GetRequiredService<AppNames.Cookies>().Session) ? "arrived" : "absent");
    }

    static string Printable(string text) => string.Concat(text.Select(c => c is >= ' ' and <= '~' ? c : '?'));
}
