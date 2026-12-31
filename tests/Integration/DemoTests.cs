using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Slipway.Api;
using Slipway.Domain;
using static Slipway.Integration.AuthFixture;
using static Slipway.Integration.Ceremony;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>The way in without an account: that only a demo has it, and how far it goes.</summary>
public class DemoTests(AuthFixture db) : IClassFixture<AuthFixture>, IAsyncLifetime
{
    const string WayIn = "/api/v1/auth/demo", Events = "/api/v1/events";

    public async ValueTask InitializeAsync() => await db.ExecuteAsync("DELETE FROM identity_user; DELETE FROM event;");
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    WebApplicationFactory<Program> Api(string environment = "Demo", string? setupCode = null, params (string Key, string Value)[] settings) =>
        db.Api(setupCode ?? NewSetupCode()).WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment).UseSetting("Auth:StampValidationInterval", "00:00:00");
            foreach (var (key, value) in settings) b.UseSetting(key, value);
        });

    static async Task<(HttpClient Client, SessionResponse Session)> VisitAsync(WebApplicationFactory<Program> api, string? address = null)
    {
        var client = Client(api);
        if (address is not null) client.DefaultRequestHeaders.Add("X-Forwarded-For", address);
        var entered = await client.PostAsync(WayIn, null, Ct);
        Assert.Equal(HttpStatusCode.OK, entered.StatusCode);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", (await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf-token", Ct))!.Token);
        return (client, (await entered.Content.ReadFromJsonAsync<SessionResponse>(ApiJson, Ct))!);
    }

    static async Task<string?> TitleAsync(HttpResponseMessage r) => (await r.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("title").GetString();

    /// <summary>Not mapped at all, so it answers as any made-up address does. The last is a misspelled Demo.</summary>
    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    [InlineData("Demmo")]
    public async Task Outside_a_demo_there_is_no_way_in(string environment)
    {
        await using var api = Api(environment);
        var client = Client(api);

        Assert.DoesNotContain(api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>(), e => e.RoutePattern.RawText == WayIn);
        var madeUp = await client.PostAsync("/api/v1/auth/made-up", null, Ct);
        var answer = await client.PostAsync(WayIn, null, Ct);
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized), (madeUp.StatusCode, answer.StatusCode));
        Assert.False(answer.Headers.Contains("Set-Cookie"));

        Assert.False((await client.GetFromJsonAsync<AuthStateResponse>("/api/v1/auth/state", Ct))!.Demo);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Events, Ct)).StatusCode);
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM identity_user"));
    }

    [Fact]
    public async Task A_visitor_changes_events_and_nothing_else()
    {
        await using var api = Api();
        var (visitor, session) = await VisitAsync(api);
        Assert.Equal(UserRole.Visitor, session.Role);
        Assert.StartsWith("visitor-", session.UserName);

        var added = await visitor.PostAsync(Events, Json(EventJson), Ct);
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var id = (await added.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await visitor.PutAsync($"{Events}/{id}", Json(EventJson), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync(Events, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.GetAsync("/api/v1/activity", Ct)).StatusCode);
    }

    /// <summary>
    /// Nothing deletes an audit entry, and a visit is a click away. The cookie is kept after signing out, as a
    /// script would: it still works until the next check of its stamp, and nothing limits how often it is sent.
    /// </summary>
    [Fact]
    public async Task Visitors_leave_nothing_in_the_audit_log_however_often_they_come_and_go()
    {
        await using var api = Api(settings: [("Auth:StampValidationInterval", "00:01:00")]);
        var before = await db.ScalarAsync<long>("SELECT count(*) FROM audit_event");
        var client = Client(api, cookies: false);
        var kept = new List<string>();
        async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (kept.Count > 0) request.Headers.Add("Cookie", string.Join("; ", kept));
            if (token is not null) request.Headers.Add("X-CSRF-TOKEN", token);
            return await client.SendAsync(request, Ct);
        }
        void Keep(HttpResponseMessage r) => kept.AddRange(r.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]));

        Keep(await SendAsync(HttpMethod.Post, WayIn));
        Assert.Equal(before, await db.ScalarAsync<long>("SELECT count(*) FROM audit_event"));
        var issued = await SendAsync(HttpMethod.Get, "/api/v1/auth/csrf-token");
        Keep(issued);
        var token = (await issued.Content.ReadFromJsonAsync<CsrfTokenResponse>(Ct))!.Token;

        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Post, "/api/v1/auth/sign-out", token)).StatusCode);

        Assert.Equal(before, await db.ScalarAsync<long>("SELECT count(*) FROM audit_event"));
    }

    [Fact]
    public async Task Visitors_are_separate_and_a_second_press_changes_nobody()
    {
        await using var api = Api();
        var (first, one) = await VisitAsync(api);
        var (second, two) = await VisitAsync(api);
        Assert.NotEqual(one.UserName, two.UserName);

        var again = await (await first.PostAsync(WayIn, null, Ct)).Content.ReadFromJsonAsync<SessionResponse>(ApiJson, Ct);
        Assert.Equal(one, again);
        Assert.Equal(2L, await db.ScalarAsync<long>("SELECT count(*) FROM identity_user"));

        Assert.Equal(HttpStatusCode.NoContent, (await first.PostAsync("/api/v1/auth/sign-out", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync(Events, Ct)).StatusCode);
    }

    [Fact]
    public async Task Visitors_do_not_take_the_admins_place()
    {
        var code = NewSetupCode();
        await using var api = Api(setupCode: code);
        await VisitAsync(api);
        Assert.False((await Client(api).GetFromJsonAsync<AuthStateResponse>("/api/v1/auth/state", Ct))!.Enrolled);

        var admin = Client(api);
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(admin, new SoftAuthenticator(Origin), code)).StatusCode);
        var pressed = await (await admin.PostAsync(WayIn, null, Ct)).Content.ReadFromJsonAsync<SessionResponse>(ApiJson, Ct);
        Assert.Equal(UserRole.Admin, pressed!.Role);
    }

    [Fact]
    public async Task Another_site_cannot_send_anybody_in()
    {
        await using var api = Api();
        using var request = new HttpRequestMessage(HttpMethod.Post, WayIn);
        request.Headers.Add(CrossSiteWrites.Header, "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await Client(api).SendAsync(request, Ct)).StatusCode);
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM identity_user"));
    }

    [Fact]
    public async Task Coming_in_counts_as_a_sign_in_attempt()
    {
        await using var api = Api(settings: [("RateLimits:SignIn:PermitLimit", "2"), ("RateLimits:SignIn:Window", "01:00:00")]);
        await VisitAsync(api);
        await VisitAsync(api);
        var refused = await Client(api).PostAsync(WayIn, null, Ct);
        Assert.Equal((HttpStatusCode.TooManyRequests, ProblemTitles.TooManySignInAttempts), (refused.StatusCode, await TitleAsync(refused)));
        Assert.Equal(2L, await db.ScalarAsync<long>("SELECT count(*) FROM identity_user"));
    }

    [Fact]
    public async Task A_visitor_may_change_so_much_and_coming_in_again_buys_no_more()
    {
        var code = NewSetupCode();
        await using var api = Api("Demo", code, ("Proxy:Trusted", "true"), ("RateLimits:Visitor:PermitLimit", "2"), ("RateLimits:Visitor:Window", "01:00:00"));
        var (visitor, _) = await VisitAsync(api, "203.0.113.1");
        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.Created, (await visitor.PostAsync(Events, Json(EventJson), Ct)).StatusCode);

        var (sameAddress, _) = await VisitAsync(api, "203.0.113.1");
        foreach (var client in new[] { visitor, sameAddress })
        {
            var refused = await client.PostAsync(Events, Json(EventJson), Ct);
            Assert.Equal((HttpStatusCode.TooManyRequests, ProblemTitles.TooManyChanges), (refused.StatusCode, await TitleAsync(refused)));
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Events, Ct)).StatusCode); // reading is counted apart
        }
        // Somebody else, and the admin even from the same address, are not held up by it.
        var (elsewhere, _) = await VisitAsync(api, "203.0.113.2");
        Assert.Equal(HttpStatusCode.Created, (await elsewhere.PostAsync(Events, Json(EventJson), Ct)).StatusCode);
        var admin = Client(api);
        admin.DefaultRequestHeaders.Add("X-Forwarded-For", "203.0.113.1");
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(admin, new SoftAuthenticator(Origin), code)).StatusCode);
        admin.DefaultRequestHeaders.Add("X-CSRF-TOKEN", (await admin.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf-token", Ct))!.Token);
        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.Created, (await admin.PostAsync(Events, Json(EventJson), Ct)).StatusCode);
    }

    [Fact]
    public async Task Reading_is_limited_too_but_not_for_the_admin()
    {
        var code = NewSetupCode();
        await using var api = Api("Demo", code, ("Proxy:Trusted", "true"), ("RateLimits:Visitor:ReadLimit", "10"), ("RateLimits:Visitor:ReadWindow", "01:00:00"));
        async Task<HttpResponseMessage> UntilRefusedAsync(HttpClient client, string path)
        {
            for (var i = 0; ; i++)
            {
                var response = await client.GetAsync(path, Ct);
                if (response.StatusCode != HttpStatusCode.OK || i == 10) return response;
            }
        }

        var (visitor, _) = await VisitAsync(api, "203.0.113.1");
        var refused = await UntilRefusedAsync(visitor, Events);
        Assert.Equal((HttpStatusCode.TooManyRequests, ProblemTitles.TooManyReads), (refused.StatusCode, await TitleAsync(refused)));
        // Nor does it help to come without a session. Changing something is counted apart.
        var stranger = Client(api);
        stranger.DefaultRequestHeaders.Add("X-Forwarded-For", "203.0.113.1");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await stranger.GetAsync("/api/v1/auth/state", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await visitor.PostAsync(Events, Json(EventJson), Ct)).StatusCode);

        var (elsewhere, _) = await VisitAsync(api, "203.0.113.2");
        Assert.Equal(HttpStatusCode.OK, (await elsewhere.GetAsync(Events, Ct)).StatusCode);
        var admin = Client(api);
        admin.DefaultRequestHeaders.Add("X-Forwarded-For", "203.0.113.1");
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(admin, new SoftAuthenticator(Origin), code)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await UntilRefusedAsync(admin, Events)).StatusCode);
    }

    [Fact]
    public async Task A_demo_keeps_its_latest_visitors_and_forgets_the_rest()
    {
        var code = NewSetupCode();
        await using var api = Api(setupCode: code);
        await using (var context = db.CreateSuperuserContext())
        {
            // The admin is the oldest of all, and is not a visitor to forget.
            var began = DateTimeOffset.UtcNow.AddDays(-1);
            context.Users.Add(new() { Id = Guid.CreateVersion7(began.AddDays(-1)).ToString(), UserName = "owner", NormalizedUserName = "OWNER", Role = UserRole.Admin });
            context.Users.AddRange(Enumerable.Range(1, VisitorLimit.MaxVisitors + 5).Select(i => new Infrastructure.SlipwayUser
            {
                Id = Guid.CreateVersion7(began.AddSeconds(i)).ToString(), UserName = $"visitor-{i}", NormalizedUserName = $"VISITOR-{i}", Role = UserRole.Visitor,
            }));
            await context.SaveChangesAsync(Ct);
        }

        var (visitor, _) = await VisitAsync(api);

        Assert.Equal((long)VisitorLimit.MaxVisitors, await db.ScalarAsync<long>("SELECT count(*) FROM identity_user WHERE role = 'visitor'"));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM identity_user WHERE user_name IN ('visitor-1', 'visitor-6')"));
        Assert.Equal(2L, await db.ScalarAsync<long>("SELECT count(*) FROM identity_user WHERE user_name IN ('visitor-7', 'owner')"));
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync(Events, Ct)).StatusCode);
    }

    [Fact]
    public async Task Events_added_at_the_same_moment_do_not_pass_the_limit()
    {
        await db.ExecuteAsync("INSERT INTO event (title, starts_at) SELECT 'Invented ' || g, now() FROM generate_series(1, 98) g");
        await using var api = Api();
        var (visitor, _) = await VisitAsync(api);

        // The lock lets them count the events, and not add one.
        var answers = await db.TogetherAsync("LOCK TABLE event IN SHARE MODE",
            Enumerable.Repeat(() => visitor.PostAsync(Events, Json(EventJson), Ct), 5));

        Assert.Equal(100L, await db.ScalarAsync<long>("SELECT count(*) FROM event"));
        Assert.Equal((2, 3), (answers.Count(a => a.StatusCode == HttpStatusCode.Created), answers.Count(a => a.StatusCode == HttpStatusCode.Conflict)));
    }

    [Fact]
    public async Task A_full_demo_takes_no_more_events_but_keeps_taking_changes()
    {
        await db.ExecuteAsync("INSERT INTO event (title, starts_at) SELECT 'Invented ' || g, now() FROM generate_series(1, 100) g");
        await using var api = Api();
        var (visitor, _) = await VisitAsync(api);

        var refused = await visitor.PostAsync(Events, Json(EventJson), Ct);
        Assert.Equal((HttpStatusCode.Conflict, ProblemTitles.DemoFull), (refused.StatusCode, await TitleAsync(refused)));
        Assert.Equal(100L, await db.ScalarAsync<long>("SELECT count(*) FROM event"));
        var id = await db.ScalarAsync<Guid>("SELECT id FROM event LIMIT 1");
        Assert.Equal(HttpStatusCode.OK, (await visitor.PutAsync($"{Events}/{id}", Json(EventJson), Ct)).StatusCode);
        // Every one of them is in the list the page asks for.
        Assert.Equal(100, (await visitor.GetFromJsonAsync<JsonElement>(Events, Ct)).GetArrayLength());
    }

    /// <summary>The same database and key ring, started again as something else.</summary>
    [Theory]
    [InlineData("Production", HttpStatusCode.Unauthorized)]
    [InlineData("Development", HttpStatusCode.Unauthorized)]
    [InlineData("Demo", HttpStatusCode.OK)]
    public async Task A_visit_ends_with_the_demo(string environment, HttpStatusCode expected)
    {
        await using var demo = Api();
        var entered = await Client(demo).PostAsync(WayIn, null, Ct);
        var cookie = entered.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(Naming.AppNames.Cookies.Deployed.Session + "=", StringComparison.Ordinal)).Split(';')[0];

        await using var later = Api(environment);
        using var request = new HttpRequestMessage(HttpMethod.Get, Events);
        request.Headers.Add("Cookie", cookie);
        Assert.Equal(expected, (await Client(later, cookies: false).SendAsync(request, Ct)).StatusCode);
    }

    [Fact]
    public async Task The_production_numbers_are_thirty_changes_in_ten_minutes_and_300_reads_a_minute()
    {
        await using var api = Api();
        // The route's text is what the test above looks for, so it must be what a demo maps.
        Assert.Contains(api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>(), e => e.RoutePattern.RawText == WayIn);
        var limit = api.Services.GetRequiredService<IOptions<VisitorLimit>>().Value;
        Assert.Equal((30, TimeSpan.FromMinutes(10)), (limit.PermitLimit, limit.Window));
        Assert.Equal((300, TimeSpan.FromMinutes(1)), (limit.ReadLimit, limit.ReadWindow));
    }
}
