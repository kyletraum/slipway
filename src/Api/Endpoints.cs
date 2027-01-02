using Microsoft.AspNetCore.Http.HttpResults;

namespace Slipway.Api;

/// <summary>The platform's routes. The app's own are mapped by App/AppApi.cs.</summary>
static class Endpoints
{
    internal const int Unprocessable422 = StatusCodes.Status422UnprocessableEntity;

    public static void MapSlipwayApi(this WebApplication app)
    {
        // Every unsafe request under /api/v1 carries a CSRF token, but for the anonymous sign-in
        // ceremonies, which are marked exempt.
        var v1 = app.MapGroup("/api/v1").RequireCsrfToken();

        v1.MapGet("/system/health", () => TypedResults.Ok(new HealthResponse("ok")))
            .WithName("GetHealth").AllowAnonymous();
        v1.MapAuthApi();
        v1.MapAddressApi();
        v1.MapPasskeyApi();
        v1.MapWayBackInApi();
        v1.MapInvitationApi();
        v1.MapDemoGuestApi();
        v1.MapGroup("").RequireRateLimiting(VisitorLimit.Policy).MapAppApi();
    }

    /// <summary>A well-formed request whose content is refused is 422, as RFC 9457.</summary>
    internal static ProblemHttpResult Unprocessable(Dictionary<string, string[]> errors) =>
        TypedResults.Problem(new HttpValidationProblemDetails(errors)
        {
            Status = StatusCodes.Status422UnprocessableEntity,
            Title = "The request was understood but refused.",
        });
}
