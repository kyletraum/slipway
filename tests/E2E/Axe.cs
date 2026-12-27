using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace Slipway.E2E;

/// <summary>
/// axe at WCAG 2.2 AA, run on every view, in both colour
/// schemes. axe cannot see focus, live regions or timing: the
/// tests assert those themselves.
/// </summary>
public static class Axe
{
    public static async Task AssertCleanAsync(IPage page, string what)
    {
        var result = await page.RunAxe(new AxeRunOptions
        {
            RunOnly = new RunOnlyOptions { Type = "tag", Values = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"] },
        });
        Assert.True(result.Violations.Length == 0, $"{what}: " +
            string.Join("\n", result.Violations.Select(v => $"{v.Id} ({v.Impact}): {v.Nodes.Length} node(s), e.g. {v.Nodes[0].Target}")));
    }
}
