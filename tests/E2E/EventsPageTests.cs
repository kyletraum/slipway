using Microsoft.Playwright;
using Slipway.Naming;
using static Microsoft.Playwright.Assertions;

namespace Slipway.E2E;

/// <summary>The sample feature through the real page, API and database: add, list, edit.</summary>
public class EventsPageTests(AppFixture fixture) : IClassFixture<AppFixture>
{
    async Task<(IBrowserContext Context, IPage Page)> PageAsync()
    {
        var context = await fixture.NewSignedInContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/");
        await Expect(page.GetByText("API: reachable")).ToBeVisibleAsync();
        return (context, page);
    }

    static async Task AddAsync(IPage page, string title)
    {
        var add = page.GetByRole(AriaRole.Form, new() { Name = "Add an event" });
        await add.GetByLabel("Title").FillAsync(title);
        await add.GetByLabel("Starts").FillAsync("2027-05-01T19:00");
        await add.GetByLabel("Where").FillAsync("The invented hall");
        await add.GetByRole(AriaRole.Button, new() { Name = "Add event" }).ClickAsync();
        await Expect(add.GetByRole(AriaRole.Status)).ToHaveTextAsync($"Added {title}.");
        await Expect(add.GetByLabel("Title")).ToHaveValueAsync("");
    }

    [Fact]
    public async Task An_event_is_added_and_edited_by_keyboard_and_survives_a_reload()
    {
        var (context, page) = await PageAsync();
        await AddAsync(page, "Summer social");

        await page.GetByRole(AriaRole.Button, new() { Name = "Edit Summer social" }).FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        var edit = page.GetByRole(AriaRole.Form, new() { Name = "Edit Summer social" });
        await Expect(edit.GetByLabel("Title")).ToBeFocusedAsync();
        await Expect(edit.GetByLabel("Where")).ToHaveValueAsync("The invented hall");
        await Axe.AssertCleanAsync(page, "editing an event");

        await edit.GetByLabel("Title").FillAsync("Summer picnic");
        await page.Keyboard.PressAsync("Enter");

        // The page says so, and focus is back on the button that opened the form.
        await Expect(page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Saved Summer picnic." })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Edit Summer picnic" })).ToBeFocusedAsync();

        await page.ReloadAsync();
        await Expect(page.GetByRole(AriaRole.Rowheader, new() { Name = "Summer picnic" })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Rowheader, new() { Name = "Summer social" })).ToHaveCountAsync(0);
        await context.CloseAsync();
    }

    /// <summary>What one visitor types, everybody else's browser shows.</summary>
    [Fact]
    public async Task A_script_typed_into_an_event_is_only_text()
    {
        const string attack = "<img src=x onerror=\"document.title='taken over'\">";
        var (context, page) = await PageAsync();
        await AddAsync(page, attack);
        await page.ReloadAsync();

        await Expect(page.GetByRole(AriaRole.Rowheader, new() { Name = attack })).ToBeVisibleAsync();
        await Expect(page.Locator("img[src=x]")).ToHaveCountAsync(0);
        Assert.NotEqual("taken over", await page.TitleAsync());
        await context.CloseAsync();
    }

    /// <summary>Whoever is developing sees it too, not only a demo's visitors.</summary>
    [Fact]
    public async Task The_run_copy_says_it_is_a_starter_kit()
    {
        var (context, page) = await PageAsync();
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "You are looking at a starter kit" })).ToBeVisibleAsync();
        await Expect(page.GetByText("Passkeys, with visitor, member and admin roles.")).ToBeVisibleAsync();
        await context.CloseAsync();
    }

    [Fact]
    public async Task The_admin_sees_recent_sign_ins()
    {
        var (context, page) = await PageAsync();
        var section = page.GetByRole(AriaRole.Region, new() { Name = "Recent sign-ins" });
        await Expect(section.GetByRole(AriaRole.Cell, new() { Name = "Enrolled" })).ToBeVisibleAsync();
        await Axe.AssertCleanAsync(page, "the admin's page");
        await context.CloseAsync();
    }

    [Fact]
    public async Task The_admin_sees_how_many_requests_were_refused()
    {
        var (context, page) = await PageAsync();
        var refused = await context.APIRequest.PostAsync("/api/v1/events", new() { Headers = new Dictionary<string, string> { ["Sec-Fetch-Site"] = "cross-site" } });
        Assert.Equal(403, refused.Status);
        await page.ReloadAsync();

        var row = page.GetByRole(AriaRole.Region, new() { Name = "Refused requests" })
            .GetByRole(AriaRole.Row).Filter(new() { HasText = "Sent by another website" });
        await Expect(row.GetByRole(AriaRole.Cell).First).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("^[1-9][0-9]*$"));
        await Axe.AssertCleanAsync(page, "the refused requests");
        await context.CloseAsync();
    }

    [Fact]
    public async Task A_session_that_ends_as_they_load_opens_sign_in()
    {
        var context = await fixture.NewSignedInContextAsync();
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/v1/activity", route => route.FulfillAsync(new() { Status = 401 }));
        await page.GotoAsync("/");
        await Expect(page.GetByRole(AriaRole.Dialog, new() { Name = "Signed out" })).ToBeVisibleAsync();
        await context.CloseAsync();
    }

    /// <summary>The page only. That the API refuses them is EndpointRolesTests'.</summary>
    [Theory]
    [InlineData("visitor")]
    [InlineData("guest")]
    [InlineData("member")]
    public async Task Anybody_else_is_not_offered_them(string role)
    {
        var context = await fixture.NewSignedInContextAsync();
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/v1/auth/session", route => route.FulfillAsync(new() { Json = new { userName = "somebody", role } }));
        var asked = false;
        page.Request += (_, r) => asked |= r.Url.EndsWith("/api/v1/activity", StringComparison.Ordinal) || r.Url.EndsWith("/api/v1/refusals", StringComparison.Ordinal);
        await page.GotoAsync("/");
        await Expect(page.GetByText("Signed in as somebody")).ToBeVisibleAsync();
        // A visitor changes nothing, and has the reason in its place.
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = role == "visitor" ? "Want to change something?" : "New event" })).ToBeVisibleAsync();
        await Expect(page.GetByText("API: reachable")).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Recent sign-ins" })).ToHaveCountAsync(0);
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Refused requests" })).ToHaveCountAsync(0);
        Assert.False(asked);
        await context.CloseAsync();
    }

    [Fact]
    public async Task Canceling_an_edit_changes_nothing_and_returns_focus()
    {
        var (context, page) = await PageAsync();
        await AddAsync(page, "Quiz night");

        await page.GetByRole(AriaRole.Button, new() { Name = "Edit Quiz night" }).ClickAsync();
        var edit = page.GetByRole(AriaRole.Form, new() { Name = "Edit Quiz night" });
        await edit.GetByLabel("Title").FillAsync("Not this");
        await edit.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();

        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Edit Quiz night" })).ToBeFocusedAsync();
        await Expect(page.GetByText("Not this")).ToHaveCountAsync(0);
        await context.CloseAsync();
    }

    [Fact]
    public async Task A_refused_event_says_why_beside_the_field_and_keeps_what_was_typed()
    {
        var (context, page) = await PageAsync();
        var add = page.GetByRole(AriaRole.Form, new() { Name = "Add an event" });
        await add.GetByLabel("Title").FillAsync("   "); // passes the browser's own `required`
        await add.GetByLabel("Starts").FillAsync("2027-05-01T19:00");
        await add.GetByLabel("Where").FillAsync("Kept");
        await add.GetByRole(AriaRole.Button, new() { Name = "Add event" }).ClickAsync();

        await Expect(add.GetByRole(AriaRole.Alert)).ToBeVisibleAsync();
        await Expect(add.GetByLabel("Title")).ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(add.GetByLabel("Where")).ToHaveValueAsync("Kept");
        await Axe.AssertCleanAsync(page, "a refused event");
        await context.CloseAsync();
    }

    /// <summary>The running Api, not only the app model: the login its open connections belong to.</summary>
    [Fact]
    public async Task The_running_Api_holds_its_connections_as_its_own_login()
    {
        await using var api = await fixture.ApiAsync();
        await api.GetJsonAsync("/api/v1/events");
        var logins = await fixture.LoginsConnectedAsync();
        Assert.Contains(AppNames.Database.ApiLogin, logins);
        Assert.DoesNotContain("postgres", logins);
    }
}
