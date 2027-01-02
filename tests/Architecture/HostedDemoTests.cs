using System.Text.RegularExpressions;

namespace Slipway.Architecture;

/// <summary>The hosted demo's settings pass through three files, and a name that is wrong in one fails without an error.</summary>
public class HostedDemoTests
{
    static string Read(string file) => File.ReadAllText(Path.Combine(Repository.Root, file)).ReplaceLineEndings("\n");

    static string Template => Read("deploy/azure/app.bicep");

    static string[] Found(string text, string pattern) => [.. Regex.Matches(text, pattern, RegexOptions.Multiline).Select(m => m.Groups[1].Value)];

    [Fact]
    public void Each_email_setting_is_one_the_app_reads()
    {
        var settings = Regex.Match(Read("src/Api/Mail.cs"), @"class MailSettings\n\{.*?\n\}", RegexOptions.Singleline).Value;
        var read = Found(settings, @"^    public \w+ (\w+) \{ get; set; \}");
        var given = Found(Template, @"name: 'Email__(\w+)'");

        Assert.NotEmpty(given);
        Assert.Empty(given.Except(read));
    }

    [Fact]
    public void The_deployment_gives_the_template_every_setting_of_the_address_and_of_email()
    {
        var wanted = Found(Template, @"^param (customDomainName|email\w+) ");
        var deploy = Read(".github/workflows/deploy-demo.yml");

        Assert.Equal(8, wanted.Length);
        Assert.All(wanted, name => Assert.Contains($" {name}=\"$", deploy));
    }

    [Fact]
    public void The_mail_servers_password_is_a_secret_all_the_way()
    {
        Assert.Contains("@secure()\nparam emailPassword string", Template);
        Assert.Contains("{ name: 'Email__Password', secretRef: 'email-password' }", Template);
        Assert.Contains("EMAIL_PASSWORD: ${{ secrets.EMAIL_PASSWORD }}", Read(".github/workflows/deploy-demo.yml"));
    }

    /// <summary>Without the key the demo starts all the same, and its links end whenever it stops.</summary>
    [Fact]
    public void Each_demo_setting_is_one_the_app_reads_and_the_key_of_its_links_is_a_secret()
    {
        var settings = Regex.Match(Read("src/Api/DemoGuests.cs"), @"class Settings\n    \{.*?\n    \}", RegexOptions.Singleline).Value;
        var given = Found(Template, @"name: 'Demo__(\w+)'");

        Assert.Equal(["TellAddress", "LinkKey"], given);
        Assert.Empty(given.Except(Found(settings, @"^        public \w+ (\w+) \{ get; set; \}")));
        Assert.Contains("@secure()\nparam demoLinkKey string", Template);
        Assert.Contains("{ name: 'Demo__LinkKey', secretRef: 'demo-link-key' }", Template);
    }

    /// <summary>If they differed, nobody could sign in, or a link in an email would lead to the wrong place.</summary>
    [Fact]
    public void The_address_is_the_same_in_all_three_settings_that_hold_it()
    {
        Assert.Contains("name: 'AllowedHosts', value: '${host};localhost'", Template);
        Assert.Contains("name: 'Auth__AllowedOrigins', value: 'https://${host}'", Template);
        Assert.Contains("name: 'Auth__PasskeyDomain', value: host }", Template);
    }
}
