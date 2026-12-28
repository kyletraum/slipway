namespace Slipway.Api;

/// <summary>
/// The app's half of the API; Endpoints.cs is the platform's. A new feature maps its routes here.
/// The group already requires a session and, on every unsafe request, a CSRF token. Each endpoint also
/// names the roles it accepts, with AllowRoles; one that does not is for the admin alone.
/// </summary>
static class AppApi
{
    public const string Description = "A list of events. Times are UTC.";

    public static void MapAppApi(this RouteGroupBuilder v1)
    {
        v1.MapEventApi();
    }
}
