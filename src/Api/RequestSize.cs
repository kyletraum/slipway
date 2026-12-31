namespace Slipway.Api;

/// <summary>
/// The largest request body the Api reads. The web server's own limit is about 28 MB, and JSON is read into
/// memory whole, before any endpoint can refuse it.
/// </summary>
/// <remarks>
/// A feature that needs more, such as an upload, raises it on its own endpoint, with
/// <c>.WithMetadata(new RequestSizeLimitAttribute(bytes))</c>. It should not be one that anybody can call.
/// </remarks>
public static class RequestSize
{
    /// <summary>Several times the longest event or passkey, and small enough that many at once do no harm.</summary>
    public const long Limit = 64 * 1024;

    public static void LimitRequestSize(this WebApplicationBuilder builder) =>
        builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = Limit);
}
