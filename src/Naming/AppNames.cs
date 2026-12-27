namespace Slipway.Naming;

/// <summary>
/// Every name that belongs to this app rather than to the platform. Two apps made from this
/// platform can run on one machine only if these differ, so nothing else spells them out:
/// a shared volume would attach one app to the other's database, and browsers share
/// <c>localhost</c> cookies across ports.
/// </summary>
public static class AppNames
{
    /// <summary>The name people see: page titles, the API document and the passkey prompt.</summary>
    public const string Title = "Slipway";

    /// <summary>The first part of every namespace, as in Directory.Build.props.</summary>
    public const string Namespace = "Slipway";

    /// <summary>
    /// The name machines see, and the start of every name below. Lower-case letters and digits
    /// only, because it becomes a PostgreSQL identifier, a Docker volume and a cookie name.
    /// </summary>
    public const string Slug = "slipway";

    /// <summary>Where the deployed stack answers, on loopback. Two deployed apps need two ports.</summary>
    public const int PublishedPort = 8090;

    public static class Database
    {
        public const string Name = Slug + "_dev";

        /// <summary>The API's own login, which owns nothing.</summary>
        public const string ApiLogin = Slug + "_api";
    }

    /// <summary>
    /// "Run" is the stack started from source, and "deployed" is the published one. They are
    /// separate, so trying a deployment cannot touch the data in daily use.
    /// </summary>
    public static class Volumes
    {
        public const string RunDatabase = Slug + "-dev-run-pgdata";
        public const string DeployedDatabase = Slug + "-dev-deployed-pgdata";
        public const string DeployedKeys = Slug + "-dev-deployed-keys";
    }

    /// <summary>__Host- makes the browser insist on Secure, Path=/ and no Domain.</summary>
    public static class Cookies
    {
        public const string Session = "__Host-" + Slug;
        public const string PasskeyChallenge = Session + "-challenge";
        public const string External = Session + "-external";
        public const string RememberMe = Session + "-remember";

        /// <summary>Not __Host-: antiforgery throws on plain HTTP when its cookie is Secure.</summary>
        public const string Csrf = Slug + "-csrf";
    }

    /// <summary>Data Protection's application name. Keys made under one name do not work under another.</summary>
    public const string KeyRing = Slug;

    /// <summary>The advisory lock that lets one enrollment run at a time.</summary>
    public const string EnrollmentLock = Slug + "-enrollment";
}
