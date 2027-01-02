using Microsoft.Playwright;
using Slipway.Naming;
using static Microsoft.Playwright.Assertions;

namespace Slipway.E2E;

/// <summary>An invitation, from the admin's page to the phone of whoever joins.</summary>
public class InvitationBrowserTests(AppFixture app) : IClassFixture<AppFixture>
{
    [Fact]
    public async Task Somebody_invited_by_email_joins_from_their_phone_as_a_member()
    {
        const string Address = "guest@example.com";
        var context = await app.NewSignedInContextAsync();
        var page = await context.NewPageAsync();
        await app.OwnersPasskeyAsync(context, page);
        await page.GotoAsync("/");
        var section = page.GetByRole(AriaRole.Region, new() { Name = "Invite people" });
        await section.GetByLabel("Their email address").FillAsync(Address);
        await section.GetByRole(AriaRole.Button, new() { Name = "Send invitation" }).ClickAsync();
        await Expect(section.GetByText($"We sent an invitation to {Address}.")).ToBeVisibleAsync();
        await Expect(section.GetByRole(AriaRole.Listitem)).ToContainTextAsync("Invited by owner. Works until");
        await Expect(section.GetByLabel("Their email address")).ToHaveValueAsync("");
        await Axe.AssertCleanAsync(page, "an invitation that waits");

        var phone = await app.Browser.NewContextAsync(new() { BaseURL = app.WebUrl.ToString(), ViewportSize = new() { Width = 360, Height = 740 } });
        var opened = await phone.NewPageAsync();
        await VirtualAuthenticator.AttachAsync(phone, opened);
        var link = await app.LinkToAsync(Address);
        Assert.Contains("#join=", link);
        await opened.GotoAsync(link);
        await Expect(opened.GetByRole(AriaRole.Heading, new() { Name = $"Join {AppNames.Title}" })).ToBeVisibleAsync();
        await Axe.AssertCleanAsync(opened, "the page an invitation opens");
        // A name that is taken is said before the phone makes a passkey for it.
        await opened.GetByLabel("User name").FillAsync("owner");
        var join = opened.GetByRole(AriaRole.Button, new() { Name = "Join with a passkey" });
        await join.ClickAsync();
        await Expect(opened.GetByRole(AriaRole.Alert)).ToContainTextAsync("That user name is taken");
        await opened.GetByLabel("User name").FillAsync("guest");
        await join.ClickAsync();
        await Expect(opened.GetByRole(AriaRole.Heading, new() { Name = $"Welcome to {AppNames.Title}" })).ToBeFocusedAsync();
        Assert.DoesNotContain("#", opened.Url); // the secret is out of the address bar
        await Axe.AssertCleanAsync(opened, "somebody who just joined");
        Assert.True(await opened.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"), "the page is wider than a phone");

        // In the app as a member: their address is there, and the admin's sections are not.
        await opened.GetByRole(AriaRole.Link, new() { Name = $"Open {AppNames.Title}" }).ClickAsync();
        var theirs = opened.GetByRole(AriaRole.Region, new() { Name = "Your email addresses" });
        await Expect(theirs.GetByRole(AriaRole.Listitem)).ToContainTextAsync("Main address");
        await Expect(opened.GetByRole(AriaRole.Region, new() { Name = "Invite people" })).ToHaveCountAsync(0);

        await page.ReloadAsync();
        await Expect(section.GetByLabel("Their email address")).ToBeVisibleAsync();
        await Expect(section.GetByRole(AriaRole.Listitem)).ToHaveCountAsync(0);
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Recent sign-ins" })).ToContainTextAsync("Joined");

        await phone.CloseAsync();
        await context.CloseAsync();
    }
}
