using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Slipway.Api;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>
/// The trip test owns its window, an hour long, so no boundary falls
/// inside it; the production numbers are pinned separately. The reset is never
/// asserted: that would be the suite's one timing-dependent test.
/// </summary>
public class SignInRateLimitTests(AuthFixture db) : IClassFixture<AuthFixture>
{
    [Fact]
    public async Task The_sign_in_endpoints_share_one_window_and_refuse_with_429()
    {
        await using var api = db.Api(AuthFixture.NewSetupCode()).WithWebHostBuilder(b => b
            .UseSetting("RateLimits:SignIn:PermitLimit", "3")
            .UseSetting("RateLimits:SignIn:Window", "01:00:00"));
        var client = AuthFixture.Client(api);

        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/v1/auth/sign-in/options", null, Ct)).StatusCode);
        var refused = await client.PostAsync("/api/v1/auth/sign-in/options", null, Ct);
        var enrollmentToo = await client.PostAsJsonAsync("/api/v1/auth/enrollment/options", new { setupCode = "x", userName = "x" }, Ct);

        foreach (var response in new[] { refused, enrollmentToo })
        {
            // Only OnRejected writes this title: the 429 is the limiter's, so no handler ran.
            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.Equal(ProblemTitles.TooManySignInAttempts, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("title").GetString());
            Assert.Equal("3600", Assert.Single(response.Headers.GetValues("Retry-After")));
        }
        // Not every anonymous route: the state check is not a sign-in attempt.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/state", Ct)).StatusCode);
    }

    [Fact]
    public async Task Behind_a_trusted_proxy_each_visitor_has_their_own_window()
    {
        await using var api = OneAttempt(proxy: true);
        var client = AuthFixture.Client(api);

        Assert.Equal(HttpStatusCode.OK, await AttemptAsync(client, "203.0.113.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await AttemptAsync(client, "203.0.113.1"));
        Assert.Equal(HttpStatusCode.OK, await AttemptAsync(client, "203.0.113.2"));
        // What the caller sent comes before what the proxy added, and buys nothing.
        Assert.Equal(HttpStatusCode.TooManyRequests, await AttemptAsync(client, "198.51.100.7, 203.0.113.1"));
        // One IPv6 connection holds a whole /64.
        Assert.Equal(HttpStatusCode.OK, await AttemptAsync(client, "2001:db8:0:1::1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await AttemptAsync(client, "2001:db8:0:1::2"));
        Assert.Equal(HttpStatusCode.OK, await AttemptAsync(client, "2001:db8:0:2::1"));
    }

    [Fact]
    public async Task With_no_trusted_proxy_a_claimed_address_is_ignored()
    {
        await using var api = OneAttempt(proxy: false);
        var client = AuthFixture.Client(api);

        Assert.Equal(HttpStatusCode.OK, await AttemptAsync(client, "203.0.113.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await AttemptAsync(client, "203.0.113.2"));
    }

    WebApplicationFactory<Program> OneAttempt(bool proxy) =>
        db.Api(AuthFixture.NewSetupCode()).WithWebHostBuilder(b => b
            .UseSetting("Proxy:Trusted", proxy.ToString())
            .UseSetting("RateLimits:SignIn:PermitLimit", "1")
            .UseSetting("RateLimits:SignIn:Window", "01:00:00"));

    static async Task<HttpStatusCode> AttemptAsync(HttpClient client, string forwardedFor)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/sign-in/options");
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return (await client.SendAsync(request, Ct)).StatusCode;
    }

    [Fact]
    public async Task The_production_numbers_are_ten_a_minute()
    {
        await using var api = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.UseEnvironment("Production").UseSetting("ConnectionStrings:app", "Host=never-contacted"));
        var limits = api.Services.GetRequiredService<IOptions<SignInRateLimit>>().Value;

        Assert.Equal((10, TimeSpan.FromMinutes(1)), (limits.PermitLimit, limits.Window));
    }
}
