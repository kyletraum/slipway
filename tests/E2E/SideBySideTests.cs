using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Slipway.E2E;

/// <summary>
/// Two apps from this kit, or two copies of one, on one machine and in ONE browser: localhost's cookies ignore the
/// port, so a shared name would sign the person out of the first when they signed in to the second.
/// Run by hand against two fresh stacks; skipped unless pointed at them:
///
///     SIDE_A_URL, SIDE_A_SETUP_CODE   one app
///     SIDE_B_URL, SIDE_B_SETUP_CODE   the other
///
/// It enrolls an invented owner in each, so neither stack may have one.
/// </summary>
public class SideBySideTests
{
    [Fact]
    public async Task Signing_in_and_out_of_one_app_leaves_the_other_signed_in()
    {
        string? Setting(string name) => Environment.GetEnvironmentVariable(name);
        var (aUrl, aCode, bUrl, bCode) = (Setting("SIDE_A_URL"), Setting("SIDE_A_SETUP_CODE"), Setting("SIDE_B_URL"), Setting("SIDE_B_SETUP_CODE"));
        if (aUrl is null || aCode is null || bUrl is null || bCode is null)
            Assert.Skip("Run by hand against two deployed stacks: set SIDE_A_URL, SIDE_A_SETUP_CODE, SIDE_B_URL and SIDE_B_SETUP_CODE.");

        Microsoft.Playwright.Program.Main(["install", "chromium"]);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
        var context = await browser.NewContextAsync();

        var a = await EnrollAsync(context, aUrl, aCode);
        var ofA = await CookieNamesAsync(context);
        var b = await EnrollAsync(context, bUrl, bCode);
        var both = await CookieNamesAsync(context);

        // The second app added cookies of its own and took none of the first's.
        Assert.NotEmpty(ofA);
        Assert.Superset(ofA, both);
        Assert.True(both.Count > ofA.Count, "the second app set no cookie of its own: " + string.Join(", ", both));
        await AssertSignedInAsync(a);
        await AssertSignedInAsync(b);

        await a.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();
        await Expect(a.GetByRole(AriaRole.Heading, new() { Name = "Sign in", Level = 1 })).ToBeVisibleAsync();
        await AssertSignedInAsync(b);
    }

    static async Task<IPage> EnrollAsync(IBrowserContext context, string url, string setupCode)
    {
        var page = await context.NewPageAsync();
        await VirtualAuthenticator.AttachAsync(context, page);
        await page.GotoAsync(url);
        await page.GetByLabel("Setup code").FillAsync(setupCode);
        await page.GetByRole(AriaRole.Button, new() { Name = "Next" }).ClickAsync();
        await page.GetByLabel("User name").FillAsync("owner");
        await page.GetByRole(AriaRole.Button, new() { Name = "Next" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Create a passkey" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Set-up complete" })).ToBeVisibleAsync();
        await AssertSignedInAsync(page);
        return page;
    }

    static async Task AssertSignedInAsync(IPage page)
    {
        await page.ReloadAsync();
        await Expect(page.GetByText("Signed in as owner")).ToBeVisibleAsync();
    }

    static async Task<HashSet<string>> CookieNamesAsync(IBrowserContext context) =>
        [.. (await context.CookiesAsync()).Select(c => c.Name)];
}
