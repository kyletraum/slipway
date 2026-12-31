using System.Net;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;
using Slipway.Api;
using Slipway.Naming;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>
/// Each refusing layer writes one line naming itself, and whether the session
/// cookie arrived, so the browser test can read from the API what the browser hides from it. The line
/// carries the path and never the query string.
/// </summary>
public class RefusalLogTests
{
    static (WebApplicationFactory<Program> Api, LogCapture Logs) Api()
    {
        var logs = new LogCapture();
        var api = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b
            .UseEnvironment("Production")
            .UseSetting("ConnectionStrings:app", "Host=never-contacted")
            .ConfigureLogging(l => l.AddProvider(logs))
            .WithTestAuth());
        return (api, logs);
    }

    static async Task<string> RefusalAfterAsync(Action<HttpRequestMessage> shape, string path = "/api/v1/events?secret=QUERY")
    {
        var (api, logs) = Api();
        await using var _ = api;
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        shape(request);
        var response = await api.CreateClient().SendAsync(request, Ct);
        Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, $"{response.StatusCode}");
        return Assert.Single(logs.Entries, e => e.Category == Refusals.Category).Text;
    }

    [Fact]
    public async Task Layer_2_names_itself_and_says_the_cookie_arrived()
    {
        var line = await RefusalAfterAsync(r =>
        {
            r.Headers.Add("Sec-Fetch-Site", "same-site");
            r.Headers.Add("Cookie", AppNames.Cookies.Deployed.Session + "=anything");
        });

        Assert.StartsWith("Refused by cross-site: POST /api/v1/events Sec-Fetch-Site=same-site session-cookie=arrived", line);
        Assert.DoesNotContain("QUERY", line);
        Assert.DoesNotContain("anything", line); // that the cookie arrived, never its value
    }

    [Fact]
    public async Task The_CSRF_filter_names_itself()
    {
        var line = await RefusalAfterAsync(r => r.Headers.Add(TestAuth.Header, "owner"));

        Assert.StartsWith("Refused by csrf-token: POST /api/v1/events Sec-Fetch-Site=- session-cookie=absent", line);
    }

    /// <summary>A line break in the path would start what looks like an entry of its own, and an escape code can recolor or hide text.</summary>
    [Fact]
    public async Task What_the_caller_sent_cannot_forge_a_line()
    {
        var line = await RefusalAfterAsync(r => r.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "\u001b[2Knone"),
            "/api/v1/events/x%0D%0Ainfo:%20forged%1B[31m%E2%80%A8%C2%85");

        Assert.StartsWith("Refused by no-session: POST /api/v1/events/x", line);
        Assert.Contains("forged", line); // still there to read, on the same line
        Assert.All(line, c => Assert.InRange(c, ' ', '~'));
    }

    [Fact]
    public async Task No_session_names_itself()
    {
        var line = await RefusalAfterAsync(_ => { });

        Assert.StartsWith("Refused by no-session: POST /api/v1/events", line);
    }
}
