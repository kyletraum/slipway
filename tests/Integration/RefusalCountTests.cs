using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Slipway.Api;
using static Slipway.Integration.Ceremony;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>How the owner learns of an attack: each kind of refusal is counted, and nothing about who caused it.</summary>
public class RefusalCountTests(AuthFixture db) : IClassFixture<AuthFixture>
{
    [Fact]
    public async Task Each_refusal_is_counted_once_under_its_reason()
    {
        // A demo, whose visitor has a real session. Five anonymous requests are allowed, and used below.
        await using var api = db.Api(AuthFixture.NewSetupCode()).WithWebHostBuilder(b => b
            .UseEnvironment("Demo")
            .UseSetting("RateLimits:SignIn:PermitLimit", "5")
            .UseSetting("RateLimits:SignIn:Window", "01:00:00")
            .WithTestAuth());
        var (stranger, visitor, admin) = (AuthFixture.Client(api), AuthFixture.Client(api), AuthFixture.Client(api));
        admin.DefaultRequestHeaders.Add(TestAuth.Header, "owner");
        (await visitor.PostAsync("/api/v1/auth/demo", Json("{}"), Ct)).EnsureSuccessStatusCode();
        var expected = Enum.GetValues<RefusalReason>().ToDictionary(r => r, _ => 0L);
        await AssertCountsAsync(); // what was allowed is not counted

        async Task Refused(RefusalReason reason, HttpStatusCode status, Task<HttpResponseMessage> request)
        {
            Assert.Equal(status, (await request).StatusCode);
            expected[reason]++;
            await AssertCountsAsync();
        }
        async Task AssertCountsAsync()
        {
            var counts = (await admin.GetFromJsonAsync<JsonElement>("/api/v1/refusals", Ct)).GetProperty("counts").EnumerateArray();
            Assert.Equal(expected.Select(e => $"{e.Key} {e.Value} {e.Value}"), counts.Select(c =>
                $"{Enum.Parse<RefusalReason>(c.GetProperty("reason").GetString()!, ignoreCase: true)} {c.GetProperty("lastHour")} {c.GetProperty("lastDay")}"));
        }

        await Refused(RefusalReason.NoSession, HttpStatusCode.Unauthorized, stranger.GetAsync("/api/v1/events", Ct));
        await Refused(RefusalReason.Role, HttpStatusCode.Forbidden, visitor.GetAsync("/api/v1/activity", Ct));
        await Refused(RefusalReason.CsrfToken, HttpStatusCode.Forbidden, visitor.PostAsync("/api/v1/auth/sign-out", Json("{}"), Ct));
        using var crossSite = new HttpRequestMessage(HttpMethod.Post, "/api/v1/events") { Content = Json(EventJson), Headers = { { "Sec-Fetch-Site", "cross-site" } } };
        await Refused(RefusalReason.CrossSite, HttpStatusCode.Forbidden, visitor.SendAsync(crossSite, Ct));
        await Refused(RefusalReason.SetupCode, HttpStatusCode.Forbidden,
            stranger.PostAsJsonAsync("/api/v1/auth/enrollment/options", new { setupCode = "wrong", userName = "x" }, Ct));
        await Refused(RefusalReason.Passkey, HttpStatusCode.Unauthorized,
            SignInAsync(stranger, new SoftAuthenticator(AuthFixture.Origin, registeredElsewhere: SoftAuthenticator.ForeignUserHandle())));
        await Refused(RefusalReason.Link, HttpStatusCode.BadRequest,
            stranger.PostAsJsonAsync("/api/v1/addresses/confirm", new { secret = "invented" }, Ct));
        await Refused(RefusalReason.TooMany, HttpStatusCode.TooManyRequests, stranger.PostAsync("/api/v1/auth/sign-in/options", null, Ct));
    }

    [Fact]
    public void A_count_leaves_the_hour_and_then_the_day()
    {
        var clock = new FixedClock(DateTimeOffset.Parse("2026-11-02T05:30:00Z"));
        var start = clock.Now;
        var counts = new RefusalCounts(clock);
        (long Hour, long Day) Roles() => counts.Read().Where(c => c.Reason == RefusalReason.Role).Select(c => (c.LastHour, c.LastDay)).Single();

        counts.Add(RefusalReason.Role);
        clock.Now = start.AddMinutes(49);
        Assert.Equal((1, 1), Roles());
        clock.Now = start.AddMinutes(60);
        Assert.Equal((0, 1), Roles());
        clock.Now = start.AddHours(24);
        Assert.Equal((0, 0), Roles());

        // The same place in the ring, a day later: it begins again, for every reason.
        counts.Add(RefusalReason.NoSession);
        Assert.Equal((0, 0), Roles());
        Assert.Equal(start, counts.Since);
    }

    /// <summary>Exact on purpose: a new property could say who somebody is.</summary>
    [Fact]
    public async Task The_answer_holds_numbers_and_nothing_about_who()
    {
        await using var api = db.Api(AuthFixture.NewSetupCode()).WithWebHostBuilder(b => b.WithTestAuth());
        var admin = AuthFixture.Client(api);
        admin.DefaultRequestHeaders.Add(TestAuth.Header, "owner");

        var answer = await admin.GetFromJsonAsync<JsonElement>("/api/v1/refusals", Ct);

        Assert.Equal(["countedSince", "counts"], answer.EnumerateObject().Select(p => p.Name));
        Assert.All(answer.GetProperty("counts").EnumerateArray(),
            c => Assert.Equal(["reason", "lastHour", "lastDay"], c.EnumerateObject().Select(p => p.Name)));
    }
}
