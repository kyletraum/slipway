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
    /// The two copies of this app on one machine: "run" is the stack started from source, and
    /// "deployed" is the published one. They are separate, so trying a deployment cannot touch the
    /// data in daily use, and signing in to one does not sign the person out of the other.
    /// </summary>
    public static class Instances
    {
        public const string Run = Slug + "-dev-run";
        public const string Deployed = Slug + "-dev-deployed";
    }

    public static class Volumes
    {
        public const string RunDatabase = Instances.Run + "-pgdata";
        public const string DeployedDatabase = Instances.Deployed + "-pgdata";
        public const string DeployedKeys = Instances.Deployed + "-keys";
    }

    /// <summary>
    /// How Docker Desktop groups this app's containers, so that each shows whose it is. A deployed copy has a
    /// group already: Aspire names it <c>aspire-</c>, the slug, and a code for the folder it was deployed from.
    /// </summary>
    public static class Groups
    {
        public const string Run = Slug + "-run";
        public const string Demo = Slug + "-demo";
        public const string Test = Slug + "-test";
    }

    /// <summary>
    /// One copy's cookies. Browsers share <c>localhost</c> cookies across ports, so two copies with one
    /// set of names would overwrite each other's session.
    /// </summary>
    public sealed class Cookies(string instance)
    {
        public static readonly Cookies Run = new(Instances.Run);
        public static readonly Cookies Deployed = new(Instances.Deployed);

        /// <summary>__Host- makes the browser insist on Secure, Path=/ and no Domain.</summary>
        public string Session { get; } = "__Host-" + instance;
        public string PasskeyChallenge => Session + "-challenge";
        public string External => Session + "-external";
        public string RememberMe => Session + "-remember";

        /// <summary>Not __Host-, which must always be Secure: antiforgery throws on plain HTTP when its cookie is.</summary>
        public string Csrf { get; } = instance + "-csrf";

        public IReadOnlyList<string> All => [Session, PasskeyChallenge, External, RememberMe, Csrf];
    }

    /// <summary>Data Protection's application name. Keys made under one name do not work under another.</summary>
    public const string KeyRing = Slug;

    /// <summary>The advisory lock that lets one enrollment run at a time.</summary>
    public const string EnrollmentLock = Slug + "-enrollment";
}
