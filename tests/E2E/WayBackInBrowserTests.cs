using Microsoft.Playwright;
using Slipway.Naming;
using static Microsoft.Playwright.Assertions;

namespace Slipway.E2E;

/// <summary>A lost passkey, in a browser. In a class of its own, because it removes the passkey that the other tests sign in with.</summary>
public class WayBackInBrowserTests(AppFixture app) : IClassFixture<AppFixture>
{
    [Fact]
    public async Task Somebody_who_lost_their_passkey_gets_back_in_from_another_device_and_removes_the_lost_one()
    {
        // An address to get back in by, confirmed.
        const string Address = "way-back@example.com";
        var context = await app.NewSignedInContextAsync();
        var page = await context.NewPageAsync();
        await app.OwnersPasskeyAsync(context, page);
        await page.GotoAsync("/");
        var form = page.GetByRole(AriaRole.Form, new() { Name = "Add an email address" });
        await form.GetByLabel("Email address").FillAsync(Address);
        await form.GetByRole(AriaRole.Button, new() { Name = "Add address" }).ClickAsync();
        await Expect(page.GetByText($"We sent a link to {Address}.")).ToBeVisibleAsync();
        await page.GotoAsync(await app.LinkToAsync(Address));
        await page.GetByRole(AriaRole.Button, new() { Name = "Confirm this address" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Address confirmed" })).ToBeVisibleAsync();

        // A new phone, which has never signed in and holds no passkey.
        var phone = await app.Browser.NewContextAsync(new() { BaseURL = app.WebUrl.ToString(), ViewportSize = new() { Width = 360, Height = 740 } });
        var opened = await phone.NewPageAsync();
        await VirtualAuthenticator.AttachAsync(phone, opened);
        await opened.GotoAsync("/");
        await opened.GetByRole(AriaRole.Button, new() { Name = "I lost my passkey" }).ClickAsync();
        await Expect(opened.GetByLabel("Your email address")).ToBeFocusedAsync();
        await opened.GetByLabel("Your email address").FillAsync(Address);
        await opened.GetByRole(AriaRole.Button, new() { Name = "Send me a link" }).ClickAsync();
        await Expect(opened.GetByText($"If {Address} is a confirmed address here")).ToBeVisibleAsync();
        await Axe.AssertCleanAsync(opened, "asking for a way back in");
        var link = "";
        for (var i = 0; i < 60 && !link.Contains("#way-back-in="); i++)
        {
            await Task.Delay(250, TestContext.Current.CancellationToken);
            link = await app.LinkToAsync(Address);
        }
        await opened.EvaluateAsync("link => { location.href = link; }", link);
        await Expect(opened.GetByRole(AriaRole.Heading, new() { Name = "Get back in" })).ToBeVisibleAsync();
        await Axe.AssertCleanAsync(opened, "the page a way back in opens");
        await opened.GetByRole(AriaRole.Button, new() { Name = "Make a new passkey" }).ClickAsync();
        await Expect(opened.GetByRole(AriaRole.Heading, new() { Name = "You are back in" })).ToBeFocusedAsync();
        Assert.DoesNotContain("#", opened.Url); // the secret is out of the address bar
        await Axe.AssertCleanAsync(opened, "somebody just back in");
        Assert.True(await opened.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"), "the page is wider than a phone");

        // In the app: name the new one, and remove the lost one.
        await opened.GetByRole(AriaRole.Link, new() { Name = $"Open {AppNames.Title}" }).ClickAsync();
        var section = opened.GetByRole(AriaRole.Region, new() { Name = "Your passkeys" });
        var rows = section.GetByRole(AriaRole.Listitem);
        await Expect(rows).ToHaveCountAsync(2);
        await rows.Nth(1).GetByRole(AriaRole.Button, new() { Name = "Rename" }).ClickAsync();
        await section.GetByLabel("New name").FillAsync("New phone");
        await Axe.AssertCleanAsync(opened, "a passkey being renamed");
        await section.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(rows.Nth(1)).ToContainTextAsync("New phone");
        await rows.Nth(0).GetByRole(AriaRole.Button, new() { Name = "Remove" }).ClickAsync();
        await Expect(rows).ToHaveCountAsync(1);
        await Expect(section.GetByRole(AriaRole.Heading)).ToBeFocusedAsync();
        await Expect(rows).ToContainTextAsync("New phone");
        // The only one left cannot be removed, and another can be added beside it: on this authenticator, which already
        // holds one, the browser says so.
        await Expect(section.GetByRole(AriaRole.Button, new() { Name = "Remove" })).ToHaveCountAsync(0);
        await section.GetByLabel("Name for a new passkey").FillAsync("Second");
        await section.GetByRole(AriaRole.Button, new() { Name = "Add passkey" }).ClickAsync();
        await Expect(section.GetByRole(AriaRole.Alert)).ToContainTextAsync("This device already holds a passkey");
        Assert.True(await opened.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"), "the page is wider than a phone");

        await phone.CloseAsync();
        await context.CloseAsync();
    }
}
