using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Slipway.E2E;

/// <summary>`Demo=true aspire run`, with nobody enrolled.</summary>
public class DemoFixture : AppFixture
{
    protected override string[] AppHostArguments => ["--Demo=true"];
    protected override bool EnrollOwner => false;
}

/// <summary>A public demo as a visitor meets it, through the real page, API and database.</summary>
public class DemoPageTests(DemoFixture fixture) : IClassFixture<DemoFixture>
{
    static ILocator Explore(IPage page) => page.GetByRole(AriaRole.Button, new() { Name = "Explore the demo" });

    async Task<(IBrowserContext Context, IPage Page)> FrontDoorAsync()
    {
        var context = await fixture.Browser.NewContextAsync(new() { BaseURL = fixture.WebUrl.ToString() });
        var page = await context.NewPageAsync();
        await page.GotoAsync("/");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Slipway demo", Level = 1 })).ToBeVisibleAsync();
        return (context, page);
    }

    async Task<(IBrowserContext Context, IPage Page)> VisitAsync()
    {
        var (context, page) = await FrontDoorAsync();
        await Explore(page).ClickAsync();
        await Expect(page.GetByText("Signed in as visitor-")).ToBeVisibleAsync();
        return (context, page);
    }

    static ILocator AskForm(IPage page) => page.GetByRole(AriaRole.Form, new() { Name = "Confirm your email address" });

    /// <summary>From the page's question to the emailed link, pressed in this browser.</summary>
    async Task BecomeGuestAsync(IPage page, string address)
    {
        await AskForm(page).GetByLabel("Your email address").FillAsync(address);
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.GetByText($"We sent a link to {address}.")).ToBeVisibleAsync();
        var link = await fixture.LinkToAsync(address);
        Assert.Contains("#try-demo=", link);
        await page.GotoAsync(link); // only what follows the # differs, so the page reloads itself
        await page.GetByRole(AriaRole.Button, new() { Name = "Confirm and open the demo" }).ClickAsync();
        await Expect(page.GetByText("Signed in as guest-")).ToBeVisibleAsync();
        Assert.DoesNotContain("#", page.Url); // the secret is out of the address bar
    }

    [Fact]
    public async Task A_visitor_looks_confirms_an_address_changes_an_event_and_the_next_visitor_sees_it()
    {
        var (context, page) = await FrontDoorAsync();
        await Expect(page.GetByText("Slipway is a starter kit")).ToBeVisibleAsync();
        await Axe.AssertCleanAsync(page, "the demo's front door");
        await Explore(page).FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Slipway", Level = 1 })).ToBeFocusedAsync();
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "You are looking at a starter kit" })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Complementary, new() { Name = "What comes with the kit" })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Recent sign-ins" })).ToHaveCountAsync(0);
        // Nothing to change, and the reason why not.
        await Expect(page.GetByRole(AriaRole.Rowheader, new() { Name = "Open evening" })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Edit Open evening" })).ToHaveCountAsync(0);
        await Expect(page.GetByRole(AriaRole.Form, new() { Name = "Add an event" })).ToHaveCountAsync(0);
        await Expect(AskForm(page)).ToContainTextAsync("deleted after six months at most");
        await Axe.AssertCleanAsync(page, "the app as a visitor");

        await BecomeGuestAsync(page, "guest@example.com");
        await Expect(page.GetByText("Do not enter anything private.")).ToBeVisibleAsync();
        await Expect(AskForm(page)).ToHaveCountAsync(0);
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Your passkeys" })).ToHaveCountAsync(0);
        await Axe.AssertCleanAsync(page, "the app as a guest");

        await page.GetByRole(AriaRole.Button, new() { Name = "Edit Open evening" }).ClickAsync();
        var edit = page.GetByRole(AriaRole.Form, new() { Name = "Edit Open evening" });
        await edit.GetByLabel("Title").FillAsync("Changed by a guest");
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.GetByRole(AriaRole.Rowheader, new() { Name = "Changed by a guest" })).ToBeVisibleAsync();
        await page.ReloadAsync();
        await Expect(page.GetByText("Signed in as guest-")).ToBeVisibleAsync(); // still the same visit

        var (other, next) = await VisitAsync();
        await Expect(next.GetByRole(AriaRole.Rowheader, new() { Name = "Changed by a guest" })).ToBeVisibleAsync();
        await other.CloseAsync();
        await context.CloseAsync();
    }

    [Fact]
    public async Task An_emailed_link_opened_on_a_phone_changes_nothing_until_the_button_is_pressed_and_works_once()
    {
        const string Address = "phone@example.com";
        var (context, page) = await VisitAsync();
        await AskForm(page).GetByLabel("Your email address").FillAsync(Address);
        await AskForm(page).GetByRole(AriaRole.Button, new() { Name = "Send me the link" }).ClickAsync();
        await Expect(page.GetByText($"We sent a link to {Address}.")).ToBeVisibleAsync();
        await Axe.AssertCleanAsync(page, "a link that was sent");
        var link = await fixture.LinkToAsync(Address);

        var phone = await fixture.Browser.NewContextAsync(new() { BaseURL = fixture.WebUrl.ToString(), ViewportSize = new() { Width = 360, Height = 740 } });
        var opened = await phone.NewPageAsync();
        await opened.GotoAsync(link);
        var confirm = opened.GetByRole(AriaRole.Button, new() { Name = "Confirm and open the demo" });
        await Expect(confirm).ToBeVisibleAsync();
        await Axe.AssertCleanAsync(opened, "the page a demo's link opens");
        Assert.True(await opened.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"), "the page is wider than a phone");
        await opened.ReloadAsync(); // as a mail filter that looked first
        await confirm.ClickAsync();
        await Expect(opened.GetByText("Signed in as guest-")).ToBeVisibleAsync();

        // The browser that asked is not let in by it, and the link is used up.
        await page.ReloadAsync();
        await Expect(page.GetByText("Signed in as visitor-")).ToBeVisibleAsync();
        await page.GotoAsync(link);
        await page.GetByRole(AriaRole.Button, new() { Name = "Confirm and open the demo" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("This link no longer works");
        await phone.CloseAsync();
        await context.CloseAsync();
    }

    [Fact]
    public async Task Leaving_goes_back_to_the_front_door()
    {
        var (context, page) = await VisitAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "You are signed out." })).ToBeVisibleAsync();
        await Expect(Explore(page)).ToBeVisibleAsync();
        await context.CloseAsync();
    }

    /// <summary>What a visitor meets when the demo stopped and started again behind an open page.</summary>
    [Fact]
    public async Task A_visit_that_ended_offers_the_way_in_again()
    {
        var (context, page) = await VisitAsync();
        await BecomeGuestAsync(page, "restarted@example.com");
        // Every response renews the session here, so one still on its way would put the cookie back.
        await page.ReloadAsync(new() { WaitUntil = WaitUntilState.NetworkIdle });
        await context.ClearCookiesAsync();
        var add = page.GetByRole(AriaRole.Form, new() { Name = "Add an event" });
        await add.GetByLabel("Title").FillAsync("After a restart");
        await add.GetByLabel("Starts").FillAsync("2027-05-01T19:00");
        await add.GetByRole(AriaRole.Button, new() { Name = "Add event" }).ClickAsync();

        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Signed out" });
        await Expect(dialog).ToContainTextAsync("its data has started again too");
        await Axe.AssertCleanAsync(page, "the ended visit");
        await Explore(page).ClickAsync();

        await Expect(dialog).ToHaveCountAsync(0);
        // A demo that restarted has forgotten its guests too, so it asks again.
        await Expect(page.GetByText("Signed in as visitor-")).ToBeVisibleAsync();
        await Expect(AskForm(page)).ToBeVisibleAsync();
        await context.CloseAsync();
    }

    /// <summary>A visitor could never save it.</summary>
    [Fact]
    public async Task An_event_left_open_by_a_guest_is_closed_for_the_visitor_they_come_back_as()
    {
        var (context, page) = await VisitAsync();
        await BecomeGuestAsync(page, "editing@example.com");
        await page.ReloadAsync(new() { WaitUntil = WaitUntilState.NetworkIdle });
        await page.GetByRole(AriaRole.Button, new() { NameRegex = new("^Edit ") }).First.ClickAsync();
        var edit = page.GetByRole(AriaRole.Form, new() { NameRegex = new("^Edit ") });
        await Expect(edit).ToBeVisibleAsync();
        await context.ClearCookiesAsync();
        await edit.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Explore(page).ClickAsync();

        await Expect(page.GetByText("Signed in as visitor-")).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Table)).ToBeVisibleAsync();
        await Expect(edit).ToHaveCountAsync(0);
        await context.CloseAsync();
    }

    [Fact]
    public async Task Whoever_runs_the_demo_can_still_set_up()
    {
        var (context, page) = await FrontDoorAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "I run this demo" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Step 1 of 3: Enter the setup code" })).ToBeFocusedAsync();
        await Expect(page.GetByText("Environment:")).ToContainTextAsync("DEMO (run)");
        await context.CloseAsync();
    }
}
