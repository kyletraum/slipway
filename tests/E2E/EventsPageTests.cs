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

    [Fact]
    public async Task Cancelling_an_edit_changes_nothing_and_returns_focus()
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
