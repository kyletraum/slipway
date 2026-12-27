namespace Slipway.Api;

/// <summary>
/// The app's half of the API; Endpoints.cs is the platform's. A new feature maps its routes here.
/// The group already requires a session and, on every unsafe request, a CSRF token.
/// </summary>
static class AppApi
{
    public const string Description = "A list of events. Times are UTC.";

    public static void MapAppApi(this RouteGroupBuilder v1)
    {
        v1.MapEventApi();
    }
}
