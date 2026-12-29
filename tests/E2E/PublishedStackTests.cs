using System.Text.Json;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Slipway.E2E;

/// <summary>
/// The PUBLISHED stack, the built bundle served by the Api itself
/// under the strict CSP, as `aspire deploy` leaves it. Run by hand against a fresh deploy; skipped unless pointed at one:
///
///     SLIPWAY_PUBLISHED_URL=http://localhost:8090
///     SLIPWAY_SETUP_CODE=&lt;SETUP_CODE from aspire-output/.env.&lt;Environment&gt;&gt;
///     SLIPWAY_STATE_OUT=&lt;optional: a file to save the signed-in browser state to&gt;
///     SLIPWAY_PASSKEY_OUT=&lt;optional: a file to save the invented owner's software passkey to&gt;
///
/// It enrolls the owner, so the stack must have none: on a re-run, `reset-owner` and a fresh code.
///
/// The second test is for the same stack after a restore: SLIPWAY_PUBLISHED_URL, with
/// SLIPWAY_STATE_IN and SLIPWAY_PASSKEY_IN naming the two files the first one saved. Both files are
/// credentials to that stack: keep them out of the repository, and delete them after.
/// </summary>
public class PublishedStackTests : IAsyncLifetime
{
    const string Csp = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; "
        + "frame-ancestors 'none'; base-uri 'none'; form-action 'self'; object-src 'none'";

    /// <summary>Records every CSP violation the page reports, from before its first script runs.</summary>
    const string ViolationRecorder = """
        window.__csp = [];
        document.addEventListener('securitypolicyviolation', e => window.__csp.push(e.violatedDirective + ' ' + e.blockedURI));
        """;

    const string EventTitle = "Published stack check";

    IPlaywright? playwright;
    IBrowser browser = null!;

    public async ValueTask InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("SLIPWAY_PUBLISHED_URL") is null) return;
        Microsoft.Playwright.Program.Main(["install", "chromium"]);
        playwright = await Playwright.CreateAsync();
        browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
    }

    public async ValueTask DisposeAsync()
    {
        if (playwright is null) return;
        await browser.DisposeAsync();
        playwright.Dispose();
    }

    [Fact]
    public async Task The_published_stack_works_under_its_CSP()
    {
        var url = Environment.GetEnvironmentVariable("SLIPWAY_PUBLISHED_URL");
        var setupCode = Environment.GetEnvironmentVariable("SLIPWAY_SETUP_CODE");
        if (url is null || setupCode is null)
            Assert.Skip("Run by hand against a deployed stack: set SLIPWAY_PUBLISHED_URL and SLIPWAY_SETUP_CODE.");

        // No BypassCSP: this context is held to the page's policy.
        var context = await browser.NewContextAsync(new() { BaseURL = url });
        var page = await context.NewPageAsync();
        await page.AddInitScriptAsync(ViolationRecorder);
        var refused = new List<string>();
        page.Console += (_, m) => { if (m.Text.Contains("Refused to", StringComparison.Ordinal)) lock (refused) refused.Add(m.Text); };
        var authenticator = await VirtualAuthenticator.AttachAsync(context, page);

        // The document's headers: the exact policy, the rest of the set, and no HSTS.
        var document = await page.GotoAsync("/");
        var headers = await document!.AllHeadersAsync();
        Assert.Equal(Csp, headers["content-security-policy"]);
        Assert.Equal("nosniff", headers["x-content-type-options"]);
        Assert.Equal("DENY", headers["x-frame-options"]);
        Assert.Equal("no-referrer", headers["referrer-policy"]);
        Assert.Contains("publickey-credentials-get=(self)", headers["permissions-policy"]);
        Assert.False(headers.ContainsKey("strict-transport-security"));

        // The positive control: an inline script is refused, and the recorder sees it, before anything
        // else is asserted against the recorder.
        try { await page.AddScriptTagAsync(new() { Content = "window.__x = 1;" }); } catch (PlaywrightException) { }
        Assert.Null(await page.EvaluateAsync<int?>("() => window.__x ?? null"));
        Assert.Equal(1, await page.EvaluateAsync<int>("() => window.__csp.length"));

        // Set-up through the page, with the deploy's code.
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Step 1 of 3: Enter the setup code" })).ToBeVisibleAsync();
        await page.GetByLabel("Setup code").FillAsync(setupCode);
        await page.GetByRole(AriaRole.Button, new() { Name = "Next" }).ClickAsync();
        await page.GetByLabel("User name").FillAsync("owner");
        await page.GetByRole(AriaRole.Button, new() { Name = "Next" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Create a passkey" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Set-up complete" })).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Open Slipway" }).ClickAsync();
        await Expect(page.GetByText("Signed in as owner")).ToBeVisibleAsync();
        await Expect(page.GetByText("starter kit")).ToHaveCountAsync(0); // somebody's real app, not a demo

        // The sample feature, through the built bundle.
        var add = page.GetByRole(AriaRole.Form, new() { Name = "Add an event" });
        await add.GetByLabel("Title").FillAsync(EventTitle);
        await add.GetByLabel("Starts").FillAsync("2027-05-01T19:00");
        await add.GetByRole(AriaRole.Button, new() { Name = "Add event" }).ClickAsync();
        await Expect(add.GetByRole(AriaRole.Status)).ToContainTextAsync("Added");
        await Expect(page.GetByRole(AriaRole.Rowheader, new() { Name = EventTitle })).ToBeVisibleAsync();

        // Nothing else the app did was refused by its own policy.
        Assert.Equal(1, await page.EvaluateAsync<int>("() => window.__csp.length"));
        lock (refused) Assert.True(refused.Count <= 1, string.Join("\n", refused)); // the control's own message

        // axe in both schemes, in contexts held to the policy too.
        var state = await context.StorageStateAsync();
        await Axe.AssertCleanAsync(page, "published, light");
        var dark = await browser.NewContextAsync(new() { BaseURL = url, ColorScheme = ColorScheme.Dark, StorageState = state });
        var darkPage = await dark.NewPageAsync();
        await darkPage.GotoAsync("/");
        await Expect(darkPage.GetByText("Signed in as owner")).ToBeVisibleAsync();
        await Axe.AssertCleanAsync(darkPage, "published, dark");
        await dark.CloseAsync();

        // Sign out, and sign in again with the passkey on the published port.
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Sign in", Level = 1 })).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in with a passkey" }).ClickAsync();
        await Expect(page.GetByText("Signed in as owner")).ToBeVisibleAsync();

        if (Environment.GetEnvironmentVariable("SLIPWAY_STATE_OUT") is { Length: > 0 } stateOut)
            await File.WriteAllTextAsync(stateOut, await context.StorageStateAsync(), TestContext.Current.CancellationToken);
        if (Environment.GetEnvironmentVariable("SLIPWAY_PASSKEY_OUT") is { Length: > 0 } passkeyOut)
            await File.WriteAllTextAsync(passkeyOut, (await authenticator.CredentialAsync()).GetRawText(), TestContext.Current.CancellationToken);
        await context.CloseAsync();
    }

    /// <summary>
    /// On the restored stack, the session saved before the backup is
    /// still signed in, the page shows the restored event, and the passkey still signs in.
    /// </summary>
    [Fact]
    public async Task The_restored_stack_keeps_the_session_the_event_and_the_passkey()
    {
        var url = Environment.GetEnvironmentVariable("SLIPWAY_PUBLISHED_URL");
        var stateIn = Environment.GetEnvironmentVariable("SLIPWAY_STATE_IN");
        var passkeyIn = Environment.GetEnvironmentVariable("SLIPWAY_PASSKEY_IN");
        if (url is null || stateIn is null || passkeyIn is null)
            Assert.Skip("Run by hand against a restored stack: set SLIPWAY_PUBLISHED_URL, SLIPWAY_STATE_IN and SLIPWAY_PASSKEY_IN.");

        var context = await browser.NewContextAsync(new() { BaseURL = url, StorageStatePath = stateIn });
        var page = await context.NewPageAsync();
        var authenticator = await VirtualAuthenticator.AttachAsync(context, page);
        using var saved = JsonDocument.Parse(await File.ReadAllTextAsync(passkeyIn, TestContext.Current.CancellationToken));
        await authenticator.AddAsync(saved.RootElement, saved.RootElement.GetProperty("signCount").GetInt32());

        await page.GotoAsync("/");
        await Expect(page.GetByText("Signed in as owner")).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Rowheader, new() { Name = EventTitle })).ToBeVisibleAsync();

        await page.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Sign in", Level = 1 })).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in with a passkey" }).ClickAsync();
        await Expect(page.GetByText("Signed in as owner")).ToBeVisibleAsync();
        await context.CloseAsync();
    }
}
