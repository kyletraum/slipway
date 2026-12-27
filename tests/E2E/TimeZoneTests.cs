using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Slipway.E2E;

/// <summary>
/// The data layer is UTC; the page takes and shows the VIEWER's zone, and names it. Every other test
/// runs the browser in the machine's zone, so only these would notice a conversion going missing.
/// </summary>
public class TimeZoneTests(AppFixture fixture) : IClassFixture<AppFixture>
{
    async Task<(IBrowserContext Context, IPage Page)> PageInAsync(string zone)
    {
        var context = await fixture.NewSignedInContextAsync(new() { TimezoneId = zone, Locale = "en-US" });
        var page = await context.NewPageAsync();
        await page.GotoAsync("/");
        await Expect(page.GetByText("API: reachable")).ToBeVisibleAsync();
        return (context, page);
    }

    static ILocator Row(IPage page, string title) =>
        page.GetByRole(AriaRole.Row).Filter(new() { Has = page.GetByRole(AriaRole.Rowheader, new() { Name = title }) });

    [Theory]
    // 23:30 on the evening BEFORE the US change (CDT, UTC-5), already 1 Nov in UTC, and 23:30 on the
    // day of it, after 02:00 fell back to 01:00 (CST, UTC-6), already 2 Nov.
    [InlineData("2026-10-31T23:30", "2026-11-01T04:30:00", "Oct 31, 2026", "CDT", "2026-11-01T18:30", "Nov 1, 2026")]
    [InlineData("2026-11-01T23:30", "2026-11-02T05:30:00", "Nov 1, 2026", "CST", "2026-11-02T19:30", "Nov 2, 2026")]
    public async Task A_time_typed_in_Chicago_is_stored_in_UTC_and_shown_in_each_viewers_zone(
        string typed, string storedUtc, string chicagoDate, string chicagoZone, string kiritimati, string kiritimatiDate)
    {
        var title = $"Late show {typed}";
        var (context, page) = await PageInAsync("America/Chicago");
        var add = page.GetByRole(AriaRole.Form, new() { Name = "Add an event" });
        await add.GetByLabel("Title").FillAsync(title);
        await add.GetByLabel("Starts").FillAsync(typed);
        await add.GetByRole(AriaRole.Button, new() { Name = "Add event" }).ClickAsync();
        await Expect(add.GetByRole(AriaRole.Status)).ToHaveTextAsync($"Added {title}.");

        await using var api = await fixture.ApiAsync();
        var stored = (await api.GetJsonAsync("/api/v1/events")).EnumerateArray().Single(e => e.GetProperty("title").GetString() == title);
        Assert.Equal(DateTimeOffset.Parse(storedUtc + "Z"), stored.GetProperty("startsAt").GetDateTimeOffset());

        var when = Row(page, title).GetByRole(AriaRole.Cell).First;
        await Expect(when).ToContainTextAsync(chicagoDate);
        await Expect(when).ToContainTextAsync("11:30");
        await Expect(when).ToContainTextAsync(chicagoZone);
        await context.CloseAsync();

        // UTC+14: another day and time, and the edit form opens on that viewer's time too.
        var (far, farPage) = await PageInAsync("Pacific/Kiritimati");
        await Expect(Row(farPage, title).GetByRole(AriaRole.Cell).First).ToContainTextAsync(kiritimatiDate);
        await farPage.GetByRole(AriaRole.Button, new() { Name = $"Edit {title}" }).ClickAsync();
        await Expect(farPage.GetByRole(AriaRole.Form, new() { Name = $"Edit {title}" }).GetByLabel("Starts")).ToHaveValueAsync(kiritimati);
        await far.CloseAsync();
    }
}
