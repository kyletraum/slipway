namespace Slipway.AppHost;

public static class ComposeValue
{
    /// <summary>
    /// Compose replaces <c>$name</c> in the .env file too, so a provider's password with a dollar sign in it would
    /// reach the app with a piece missing. Two of them stand for one.
    /// </summary>
    public static string Escape(string value) => value.Replace("$", "$$", StringComparison.Ordinal);
}
