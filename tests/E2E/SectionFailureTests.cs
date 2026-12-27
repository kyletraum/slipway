using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Slipway.E2E;

/// <summary>
/// A render error in one section must not blank the page. With no error boundary, React unmounts
/// EVERYTHING when one component throws; this holds the containment, so such a bug costs one
/// section, not the page.
/// </summary>
/// <remarks>
/// The error is made real, not simulated in code: the event list's response is replaced with an
/// object where the page expects an array, so EventsSection throws while rendering.
/// </remarks>
public class SectionFailureTests(AppFixture fixture) : IClassFixture<AppFixture>
{
    [Fact]
    public async Task A_section_that_throws_is_replaced_by_a_notice_and_the_rest_of_the_page_still_works()
    {
        var context = await fixture.NewSignedInContextAsync();
        var page = await context.NewPageAsync();
        await page.RouteAsync("**/api/v1/events", route => route.Request.Method == "GET"
            ? route.FulfillAsync(new() { Status = 200, ContentType = "application/json", Body = "{}" })
            : route.ContinueAsync());

        await page.GotoAsync("/");

        var events = page.GetByRole(AriaRole.Region, new() { Name = "Events", Exact = true });
        await Expect(events.GetByRole(AriaRole.Alert)).ToContainTextAsync("This part of the page could not be shown");
        await Expect(events.GetByRole(AriaRole.Heading, new() { Name = "Events" })).ToBeVisibleAsync();

        // Everything else still renders and still works.
        await Expect(page.GetByText("API: reachable")).ToBeVisibleAsync();
        await Expect(page.GetByText("Signed in as owner")).ToBeVisibleAsync();
        var add = page.GetByRole(AriaRole.Form, new() { Name = "Add an event" });
        await add.GetByLabel("Title").FillAsync("Still works");
        await add.GetByLabel("Starts").FillAsync("2027-05-01T19:00");
        await add.GetByRole(AriaRole.Button, new() { Name = "Add event" }).ClickAsync();
        await Expect(add.GetByRole(AriaRole.Status)).ToHaveTextAsync("Added Still works.");
        await Axe.AssertCleanAsync(page, "one section failed");

        // Once the response is good again, reloading brings the section back.
        await page.UnrouteAllAsync();
        await events.GetByRole(AriaRole.Button, new() { Name = "Reload the page" }).ClickAsync();
        await Expect(events.GetByRole(AriaRole.Rowheader, new() { Name = "Still works" })).ToBeVisibleAsync();
        await Expect(events.GetByRole(AriaRole.Alert)).ToHaveCountAsync(0);
        await context.CloseAsync();
    }
}
