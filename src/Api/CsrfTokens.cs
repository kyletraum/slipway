using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.HttpResults;
using Slipway.Naming;

namespace Slipway.Api;

/// <summary>
/// CSRF tokens, refused by the application. ASP.NET Core's own antiforgery
/// middleware validates and never refuses a JSON or raw-body minimal API, and never checks DELETE: such a write runs. So the refusal is this endpoint filter.
/// </summary>
/// <remarks>
/// The token travels only in <see cref="HeaderName"/>, never a form body. It is bound to the signed-in
/// user, so the page fetches one after every sign-in. It is defense in depth behind layer 2
///: what it refuses on its own is a client that sends no Sec-Fetch-Site, or a write after a
/// later change removes layer 2.
/// </remarks>
public static class CsrfTokens
{
    public const string HeaderName = "X-CSRF-TOKEN";

    public static void AddCsrfTokens(this IServiceCollection services)
    {
        services.AddAntiforgery();
        services.AddOptions<AntiforgeryOptions>().Configure<AppNames.Cookies>((o, cookies) =>
        {
            o.HeaderName = HeaderName;
            o.SuppressReadingTokenFromFormBody = true;
            o.SuppressXFrameOptionsHeader = true; // SecurityHeaders owns X-Frame-Options
            o.Cookie.Name = cookies.Csrf;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.HttpOnly = true;
            // Not Always, as for the session: antiforgery then throws on plain HTTP, which a copy on localhost uses.
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        });
    }

    /// <summary>Marks an anonymous route the filter lets through: no token can exist before sign-in.</summary>
    public sealed class Exempt;

    /// <summary>Refuses an unsafe request whose token is missing, wrong, or another user's.</summary>
    public static TBuilder RequireCsrfToken<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var method = http.Request.Method;
            var safe = HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method);
            if (safe || http.GetEndpoint()?.Metadata.GetMetadata<Exempt>() is not null)
                return await next(context);
            try
            {
                await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http);
            }
            catch (AntiforgeryValidationException)
            {
                Refusals.Log(http, RefusalReason.CsrfToken);
                return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: ProblemTitles.CsrfTokenRefused);
            }
            return await next(context);
        });

    /// <summary>The page's token, for the signed-in user only.</summary>
    public static Ok<CsrfTokenResponse> Issue(HttpContext http, IAntiforgery antiforgery) =>
        TypedResults.Ok(new CsrfTokenResponse(antiforgery.GetAndStoreTokens(http).RequestToken!));
}
