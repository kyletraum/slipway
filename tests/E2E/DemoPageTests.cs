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

    [Fact]
    public async Task A_visitor_comes_in_changes_a_sample_event_and_the_next_visitor_sees_it()
    {
        var (context, page) = await FrontDoorAsync();
        await Expect(page.GetByText("Slipway is a starter kit")).ToBeVisibleAsync();
        await Axe.AssertCleanAsync(page, "the demo's front door");
        await Explore(page).FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Slipway", Level = 1 })).ToBeFocusedAsync();
        await Expect(page.GetByText("Do not enter anything private.")).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "You are looking at a starter kit" })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Complementary, new() { Name = "What comes with the kit" })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Recent sign-ins" })).ToHaveCountAsync(0);
        await Axe.AssertCleanAsync(page, "the app as a visitor");

        await page.GetByRole(AriaRole.Button, new() { Name = "Edit Open evening" }).ClickAsync();
        var edit = page.GetByRole(AriaRole.Form, new() { Name = "Edit Open evening" });
        await edit.GetByLabel("Title").FillAsync("Changed by a visitor");
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.GetByRole(AriaRole.Rowheader, new() { Name = "Changed by a visitor" })).ToBeVisibleAsync();
        await page.ReloadAsync();
        await Expect(page.GetByText("Signed in as visitor-")).ToBeVisibleAsync(); // still the same visit

        var (other, next) = await VisitAsync();
        await Expect(next.GetByRole(AriaRole.Rowheader, new() { Name = "Changed by a visitor" })).ToBeVisibleAsync();
        await other.CloseAsync();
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
        await add.GetByRole(AriaRole.Button, new() { Name = "Add event" }).ClickAsync(); // what was typed is still there
        await Expect(page.GetByRole(AriaRole.Rowheader, new() { Name = "After a restart" })).ToBeVisibleAsync();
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
