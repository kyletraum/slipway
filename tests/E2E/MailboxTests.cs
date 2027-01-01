using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Slipway.Naming;
using static Microsoft.Playwright.Assertions;

namespace Slipway.E2E;

/// <summary>Under `aspire run`, what the app sends can be read in the local mailbox.</summary>
public class MailboxTests(AppFixture app) : IClassFixture<AppFixture>
{
    /// <summary>The API's own command, with the settings that the running API was given.</summary>
    [Fact]
    public async Task An_email_the_app_sends_arrives_in_the_local_mailbox()
    {
        var ct = TestContext.Current.CancellationToken;
        var start = new ProcessStartInfo("dotnet", [ApiPath(), "test-email", "somebody@example.com"]) { RedirectStandardOutput = true };
        start.Environment["ConnectionStrings__app"] = "Host=unused.invalid"; // the command opens no connection
        foreach (var (key, value) in await app.MailSettingsAsync())
            start.Environment[key] = value;
        using var command = Process.Start(start)!;
        var said = await command.StandardOutput.ReadToEndAsync(ct);
        await command.WaitForExitAsync(ct);
        Assert.True(command.ExitCode == 0, said);

        using var http = new HttpClient { BaseAddress = app.MailboxUrl };
        Assert.Contains("somebody@example.com", await http.GetStringAsync("/api/v1/messages", ct));

        // A web page that points a name of its own at this machine cannot read them.
        using var foreign = new HttpRequestMessage(HttpMethod.Get, "/api/v1/messages");
        foreign.Headers.Host = "elsewhere.example";
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(foreign, ct)).StatusCode);
    }

    /// <summary>The link in the newest email to this address, as the local mailbox shows it.</summary>
    async Task<string> LinkToAsync(string address)
    {
        using var http = new HttpClient { BaseAddress = app.MailboxUrl };
        var found = await http.GetFromJsonAsync<JsonElement>($"/api/v1/search?query=to:{address}", TestContext.Current.CancellationToken);
        var id = found.GetProperty("messages")[0].GetProperty("ID").GetString();
        var message = await http.GetFromJsonAsync<JsonElement>($"/api/v1/message/{id}", TestContext.Current.CancellationToken);
        return Regex.Match(message.GetProperty("Text").GetString()!, @"http\S+#confirm-address=\S+").Value;
    }

    static ILocator Row(IPage page, string address) => page.GetByRole(AriaRole.Listitem).Filter(new() { HasText = address });

    [Fact]
    public async Task An_address_is_added_with_the_passkey_and_confirmed_from_another_device()
    {
        var context = await app.NewSignedInContextAsync();
        var page = await context.NewPageAsync();
        await app.OwnersPasskeyAsync(context, page);
        await page.GotoAsync("/");
        var form = page.GetByRole(AriaRole.Form, new() { Name = "Add an email address" });
        await form.GetByLabel("Email address").FillAsync("first@example.com");
        await form.GetByRole(AriaRole.Button, new() { Name = "Add address" }).ClickAsync();
        await Expect(page.GetByText("We sent a link to first@example.com.")).ToBeVisibleAsync();
        await Expect(Row(page, "first@example.com")).ToContainTextAsync("Not confirmed yet");
        await Expect(form.GetByLabel("Email address")).ToHaveValueAsync("");
        await Axe.AssertCleanAsync(page, "an address that waits for its link");

        // A phone that has never signed in. Opening the link is all that a mail filter does, and confirms nothing.
        var link = await LinkToAsync("first@example.com");
        Assert.StartsWith(app.WebUrl.ToString(), link);
        var phone = await app.Browser.NewContextAsync(new() { ViewportSize = new() { Width = 360, Height = 740 } });
        var opened = await phone.NewPageAsync();
        await opened.GotoAsync(link);
        await Expect(opened.GetByRole(AriaRole.Heading, new() { Name = "Confirm your email address" })).ToBeVisibleAsync();
        await Axe.AssertCleanAsync(opened, "the page an emailed link opens");
        await page.ReloadAsync();
        await Expect(Row(page, "first@example.com")).ToContainTextAsync("Not confirmed yet");

        await opened.GetByRole(AriaRole.Button, new() { Name = "Confirm this address" }).ClickAsync();
        await Expect(opened.GetByRole(AriaRole.Heading, new() { Name = "Address confirmed" })).ToBeFocusedAsync();
        Assert.DoesNotContain("#", opened.Url); // the secret is out of the address bar
        await Axe.AssertCleanAsync(opened, "an address just confirmed");
        Assert.True(await opened.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"), "the page is wider than a phone");
        await page.ReloadAsync();
        await Expect(Row(page, "first@example.com")).ToContainTextAsync("Main address");

        // Used again, it says so.
        await opened.GotoAsync(link);
        await opened.GetByRole(AriaRole.Button, new() { Name = "Confirm this address" }).ClickAsync();
        await Expect(opened.GetByRole(AriaRole.Alert)).ToContainTextAsync("This link no longer works.");

        // The second one is confirmed in the tab that shows the app already, and then removed.
        await form.GetByLabel("Email address").FillAsync("second@example.com");
        await form.GetByRole(AriaRole.Button, new() { Name = "Add address" }).ClickAsync();
        await Expect(page.GetByText("We sent a link to second@example.com.")).ToBeVisibleAsync();
        var second = await LinkToAsync("second@example.com");
        await page.EvaluateAsync("link => { location.href = link; }", second);
        await page.GetByRole(AriaRole.Button, new() { Name = "Confirm this address" }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = $"Open {AppNames.Title}" }).ClickAsync();
        await Expect(Row(page, "second@example.com")).ToContainTextAsync("Confirmed");
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove second@example.com" }).ClickAsync();
        await Expect(Row(page, "second@example.com")).ToHaveCountAsync(0);
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Your email addresses" })).ToBeFocusedAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove first@example.com" }).ClickAsync();
        await Expect(page.GetByText("This is your only confirmed address.")).ToBeVisibleAsync();

        await phone.CloseAsync();
        await context.CloseAsync();
    }

    /// <summary>The API that Aspire built and runs, beside this project.</summary>
    static string ApiPath([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "../../src/Api/bin/Debug/net10.0/Api.dll"));
}
