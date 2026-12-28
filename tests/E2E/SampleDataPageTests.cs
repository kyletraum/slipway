using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Slipway.E2E;

public class SeededFixture : AppFixture
{
    protected override string[] AppHostArguments => ["--SampleData=seed"];
}

/// <summary>
/// The setting given to `aspire run` reaches the Migrator, which also has to be told that it is in
/// Development, or it would refuse and the stack would not start.
/// </summary>
public class SampleDataPageTests(SeededFixture fixture) : IClassFixture<SeededFixture>
{
    [Fact]
    public async Task A_seeded_stack_shows_the_sample_events()
    {
        var context = await fixture.NewSignedInContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/");
        await Expect(page.GetByRole(AriaRole.Rowheader, new() { Name = "Regatta day" })).ToBeVisibleAsync();
        await Expect(page.GetByRole(AriaRole.Rowheader, new() { Name = "Committee meeting" })).ToBeVisibleAsync();
        await context.CloseAsync();
    }
}
