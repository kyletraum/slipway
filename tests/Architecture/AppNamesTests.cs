using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Slipway.AppHost;
using Slipway.Naming;

namespace Slipway.Architecture;

public class AppNamesTests
{
    [Fact]
    public void The_slug_is_safe_everywhere_it_is_used() =>
        // PostgreSQL cuts an identifier at 63 characters without an error; 30 leaves room for suffixes.
        Assert.Matches("^[a-z][a-z0-9]{0,29}$", AppNames.Slug);

    [Fact]
    public void Every_shared_name_carries_the_slug()
    {
        var names = new[] { typeof(AppNames.Database), typeof(AppNames.Volumes), typeof(AppNames.Instances), typeof(AppNames.Groups) }
            .SelectMany(Constants).Concat(AllCookies).Append(AppNames.KeyRing).ToArray();

        Assert.NotEmpty(names);
        Assert.All(names, name => Assert.Contains(AppNames.Slug, name));
    }

    [Fact]
    public void No_two_volumes_or_cookies_share_a_name_in_or_between_the_two_copies()
    {
        Assert.Distinct(Constants(typeof(AppNames.Volumes)));
        Assert.Distinct(AllCookies);
    }

    static IEnumerable<string> AllCookies => AppNames.Cookies.Run.All.Concat(AppNames.Cookies.Deployed.All);

    [Fact]
    public void The_namespace_matches_the_build() =>
        Assert.Equal(AppNames.Namespace,
            XDocument.Load(Path.Combine(Repository.Root, "Directory.Build.props")).Descendants("AppNamespace").Single().Value);

    /// <summary>The files that cannot read AppNames, so a rename that misses one fails here and says which.</summary>
    public static TheoryData<string, string> Copies => new()
    {
        { "web/src/appName.ts", $"APP_NAME = '{AppNames.Title}'" },
        { "web/src/appName.ts", $"APP_SLUG = '{AppNames.Slug}'" },
        { "web/index.html", $"<title>{AppNames.Title}</title>" },
        { ".vscode/launch.json", $"http://localhost:{AppNames.PublishedPort}" },
        { ".vscode/launch.json", AppNames.Volumes.RunDatabase },
        { "README.md", $"http://localhost:{AppNames.PublishedPort}" },
        { "README.md", $"`aspire-{AppNames.Slug}-" },
        { "README.md", $"aspire do prepare-{AppNames.Slug} " },
        { "deploy/azure/demo.bicep", $"param slug string = '{AppNames.Slug}'" },
        { "deploy/azure/app.bicep", $"param slug string = '{AppNames.Slug}'" },
        { "deploy/azure/app.bicep", $"Database={AppNames.Database.Name.Replace(AppNames.Slug, "${slug}")}'" },
        { "deploy/azure/app.bicep", $"Username={AppNames.Database.ApiLogin.Replace(AppNames.Slug, "${slug}")};" },
        { "deploy/postgres/Dockerfile", $"\nFROM {PostgresImage.Reference}" },
        { "deploy/mailbox/Dockerfile", $"\nFROM {MailboxImage.Reference}" },
        { "deploy/azure/app.bicep", $"name: 'POSTGRES_HOST_AUTH_METHOD', value: '{PostgresImage.HostAuthMethod}'" },
        { "deploy/azure/app.bicep", $"name: 'POSTGRES_INITDB_ARGS', value: '{PostgresImage.InitDbArgs}'" },
    };

    [Theory]
    [MemberData(nameof(Copies))]
    public void A_file_that_cannot_read_the_names_agrees_with_them(string file, string expected) =>
        Assert.Contains(expected, File.ReadAllText(Path.Combine(Repository.Root, file)));

    /// <summary>
    /// A deploy from VS Code must take the environment a terminal's takes. Another has other passwords,
    /// which the deployed database refuses, and the API then does not start.
    /// </summary>
    [Theory]
    [InlineData("DOTNET_ENVIRONMENT")]
    [InlineData("ASPNETCORE_ENVIRONMENT")]
    public void VS_Code_deploys_as_the_terminal_does(string variable) =>
        Assert.Matches($"\"apphost\": \\{{ \"env\": \\{{[^}}]*\"{variable}\": \"Production\"", File.ReadAllText(Path.Combine(Repository.Root, ".vscode/launch.json")));

    [Fact]
    public void No_other_source_file_spells_the_name_out()
    {
        var offending = Repository.Files("src", "*.cs")
            .Where(path => Path.GetFileName(path) != "AppNames.cs")
            // EF writes type names, namespace and all, into its generated migrations as strings.
            .Where(path => !Path.GetRelativePath(Repository.Root, path).Replace('\\', '/').Contains("/Migrations/"))
            .SelectMany(path => SpelledOut(File.ReadAllText(path)).Select(text => $"{Path.GetRelativePath(Repository.Root, path)}: {text}"));

        Assert.Empty(offending);
    }

    [Theory]
    [InlineData("o.Cookie.Name = \"@-csrf\";", true)]
    [InlineData("var volume = $\"{prefix}-@-pgdata\";", true)]
    [InlineData("o.Cookie.Name = cookies.Csrf;", false)]
    [InlineData("namespace @.Api;", false)]
    public void The_search_finds_strings_and_ignores_code(string line, bool found) =>
        Assert.Equal(found, SpelledOut(line.Replace("@", AppNames.Slug)).Any());

    static IEnumerable<string> SpelledOut(string source) =>
        source.Split('\n').SelectMany(line => Regex.Matches(line, "\"[^\"]*\""))
            .Select(match => match.Value)
            .Where(text => text.Contains(AppNames.Slug, StringComparison.OrdinalIgnoreCase));

    static IEnumerable<string> Constants(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!);
}
