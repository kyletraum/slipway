using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Slipway.Api;
using Slipway.Domain;
using static Slipway.Integration.AuthFixture;
using static Slipway.Integration.Ceremony;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>The ways in without an account: that only a demo has them, and how far each goes.</summary>
public class DemoTests(AuthFixture db) : IClassFixture<AuthFixture>, IAsyncLifetime
{
    const string WayIn = "/api/v1/auth/demo", Ask = "/api/v1/demo/link", Confirm = "/api/v1/auth/demo/confirm", Events = "/api/v1/events";
    const string Owner = "owner@example.com";

    readonly FakeMailer mail = new();

    public async ValueTask InitializeAsync() => await db.ExecuteAsync("DELETE FROM identity_user; DELETE FROM event;");
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    WebApplicationFactory<Program> Api(string environment = "Demo", string? setupCode = null, params (string Key, string Value)[] settings) =>
        db.Api(setupCode ?? NewSetupCode()).WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment).UseSetting("Auth:StampValidationInterval", "00:00:00").UseSetting("Demo:TellAddress", Owner)
             .ConfigureTestServices(s => s.AddSingleton<IMailer>(mail));
            foreach (var (key, value) in settings) b.UseSetting(key, value);
        });

    static async Task<(HttpClient Client, SessionResponse Session)> VisitAsync(WebApplicationFactory<Program> api, string? address = null)
    {
        var client = Client(api);
        if (address is not null) client.DefaultRequestHeaders.Add("X-Forwarded-For", address);
        var entered = await client.PostAsync(WayIn, null, Ct);
        Assert.Equal(HttpStatusCode.OK, entered.StatusCode);
        await NewTokenAsync(client);
        return (client, (await entered.Content.ReadFromJsonAsync<SessionResponse>(ApiJson, Ct))!);
    }

    static async Task NewTokenAsync(HttpClient client)
    {
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", (await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf-token", Ct))!.Token);
    }

    static Task<HttpResponseMessage> AskAsync(HttpClient visitor, string email) => visitor.PostAsJsonAsync(Ask, new { address = email }, Ct);

    static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, string secret) => client.PostAsJsonAsync(Confirm, new { secret }, Ct);

    async Task<string> LinkAsync(HttpClient visitor, string email)
    {
        Assert.Equal(HttpStatusCode.NoContent, (await AskAsync(visitor, email)).StatusCode);
        return mail.LinkTo(email);
    }

    /// <summary>A visitor who confirmed an address, in the same browser.</summary>
    async Task<HttpClient> GuestAsync(WebApplicationFactory<Program> api, string? from = null, string email = "guest@example.com")
    {
        var (client, _) = await VisitAsync(api, from);
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(client, await LinkAsync(client, email))).StatusCode);
        await NewTokenAsync(client);
        return client;
    }

    static async Task RefusedAsync(HttpStatusCode status, string title, HttpResponseMessage response) =>
        Assert.Equal((status, title), (response.StatusCode, await TitleAsync(response)));

    Task<long> GuestsAsync() => db.ScalarAsync<long>("SELECT count(*) FROM identity_user WHERE role = 'guest'");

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

        Assert.DoesNotContain(api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>(),
            e => e.RoutePattern.RawText is WayIn or Ask or Confirm);
        var madeUp = await client.PostAsync("/api/v1/auth/made-up", null, Ct);
        var answer = await client.PostAsync(WayIn, null, Ct);
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized), (madeUp.StatusCode, answer.StatusCode));
        Assert.False(answer.Headers.Contains("Set-Cookie"));

        Assert.False((await client.GetFromJsonAsync<AuthStateResponse>("/api/v1/auth/state", Ct))!.Demo);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Events, Ct)).StatusCode);
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM identity_user"));
    }

    [Fact]
    public async Task A_visitor_only_looks_and_a_guest_changes_events_and_nothing_else()
    {
        await using var api = Api();
        var (visitor, session) = await VisitAsync(api);
        Assert.Equal(UserRole.Visitor, session.Role);
        Assert.StartsWith("visitor-", session.UserName);

        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync(Events, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.PostAsync(Events, Json(EventJson), Ct)).StatusCode);
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM event"));

        var guest = await GuestAsync(api);
        var added = await guest.PostAsync(Events, Json(EventJson), Ct);
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var id = (await added.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.PutAsync($"{Events}/{id}", Json(EventJson), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await guest.PutAsync($"{Events}/{id}", Json(EventJson), Ct)).StatusCode);
        foreach (var client in new[] { visitor, guest })
            foreach (var path in new[] { "/api/v1/activity", "/api/v1/addresses", "/api/v1/passkeys" })
                Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path, Ct)).StatusCode);
    }

    [Fact]
    public async Task Confirming_lets_in_only_the_browser_that_pressed_the_button_and_tells_the_owner()
    {
        await using var api = Api();
        var (asker, _) = await VisitAsync(api);
        var secret = await LinkAsync(asker, "Guest@example.com");
        Assert.DoesNotContain(secret, await db.ScalarAsync<string>("SELECT string_agg(a::text, ' ') FROM person_address a"));
        Assert.Equal((0L, 1), (await GuestsAsync(), mail.Sent.Count)); // asking makes no guest, and tells nobody

        var reader = Client(api);
        var session = await (await ConfirmAsync(reader, secret)).Content.ReadFromJsonAsync<SessionResponse>(ApiJson, Ct);
        Assert.Equal(UserRole.Guest, session!.Role);
        Assert.StartsWith("guest-", session.UserName);
        Assert.Equal("Guest@example.com", Assert.Single(mail.Sent, m => m.To == Owner).Text.Split(' ')[0]);
        // Or whoever typed the address would act in the name of whoever reads its mail.
        Assert.Equal(UserRole.Visitor, (await asker.GetFromJsonAsync<SessionResponse>("/api/v1/auth/session", ApiJson, Ct))!.Role);
        Assert.Equal(HttpStatusCode.Forbidden, (await asker.PostAsync(Events, Json(EventJson), Ct)).StatusCode);

        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await ConfirmAsync(Client(api), secret)); // once
        // Somebody who comes back is the same guest, and the owner knows already.
        var later = Client(api);
        var again = await (await ConfirmAsync(later, await LinkAsync(asker, "guest@EXAMPLE.com"))).Content.ReadFromJsonAsync<SessionResponse>(ApiJson, Ct);
        Assert.Equal(session, again);
        Assert.Single(mail.Sent, m => m.To == Owner);
    }

    [Fact]
    public async Task A_guests_link_ends_after_an_hour_or_when_a_newer_one_is_sent()
    {
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        await using var api = Api().WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<TimeProvider>(clock)));
        var (visitor, _) = await VisitAsync(api);
        var first = await LinkAsync(visitor, "guest@example.com");
        var second = await LinkAsync(visitor, "guest@example.com");
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await ConfirmAsync(Client(api), first));
        clock.Now += TimeSpan.FromHours(1);
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await ConfirmAsync(Client(api), second));
        Assert.Equal(0L, await GuestsAsync());
    }

    /// <summary>A hosted demo stops minutes after its last visitor, and its database goes with it.</summary>
    [Fact]
    public async Task A_guests_link_outlives_a_restart_and_still_works_once_and_for_an_hour()
    {
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        WebApplicationFactory<Program> Start(string key) => Api(settings: [("Demo:LinkKey", key)])
            .WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<TimeProvider>(clock)));
        const string key = "an invented key of this test alone, and long enough";
        string secret, late;
        await using (var before = Start(key))
        {
            secret = await LinkAsync((await VisitAsync(before)).Client, "guest@example.com");
            late = await LinkAsync((await VisitAsync(before)).Client, "late@example.com");
        }
        await db.ExecuteAsync("DELETE FROM identity_user");

        await using (var otherKey = Start("another invented key, which is also long enough"))
            await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await ConfirmAsync(Client(otherKey), secret));
        await using (var noKey = Start(""))
            await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await ConfirmAsync(Client(noKey), secret));

        await using var after = Start(key);
        // Somebody cannot put another address in a link of their own.
        var (mine, theirs) = (secret.Split('.'), late.Split('.'));
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await ConfirmAsync(Client(after), $"{mine[0]}.{theirs[1]}.{mine[2]}"));
        Assert.Equal(0L, await GuestsAsync());

        var answers = await Task.WhenAll(ConfirmAsync(Client(after), secret), ConfirmAsync(Client(after), secret));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest], answers.Select(a => a.StatusCode).Order());
        Assert.Equal("guest@example.com", Assert.Single(mail.Sent, m => m.To == Owner).Text.Split(' ')[0]);

        clock.Now += TimeSpan.FromHours(1);
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await ConfirmAsync(Client(after), late));
        Assert.Equal(1L, await GuestsAsync());
    }

    [Fact]
    public async Task A_link_changes_nothing_for_somebody_signed_in_to_an_account()
    {
        var code = NewSetupCode();
        await using var api = Api(setupCode: code);
        var admin = Client(api);
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(admin, new SoftAuthenticator(Origin), code)).StatusCode);
        var secret = await LinkAsync((await VisitAsync(api)).Client, "guest@example.com");

        await RefusedAsync(HttpStatusCode.Conflict, ProblemTitles.SignedInAlready, await ConfirmAsync(admin, secret));
        Assert.Equal(UserRole.Admin, (await admin.GetFromJsonAsync<SessionResponse>("/api/v1/auth/session", ApiJson, Ct))!.Role);
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(Client(api), secret)).StatusCode); // it is not used up
    }

    [Fact]
    public async Task The_owner_is_told_later_if_the_email_cannot_be_sent_at_once()
    {
        await using var api = Api(settings: [("Demo:TellAgainAfter", "00:00:00.1")]);
        var (visitor, _) = await VisitAsync(api);
        var secret = await LinkAsync(visitor, "guest@example.com");
        mail.Outcome = MailOutcome.Failed;
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(Client(api), secret)).StatusCode); // let in all the same
        await UntilAsync(() => mail.Tried >= 4); // the link, the first try, and again more than once
        Assert.DoesNotContain(mail.Sent, m => m.To == Owner);

        mail.Outcome = MailOutcome.Sent;
        await UntilAsync(() => mail.Sent.Any(m => m.To == Owner));
        await Task.Delay(500, Ct);
        Assert.Equal("guest@example.com", Assert.Single(mail.Sent, m => m.To == Owner).Text.Split(' ')[0]); // and only once
    }

    static async Task UntilAsync(Func<bool> happened)
    {
        for (var began = DateTime.UtcNow; !happened(); await Task.Delay(50, Ct))
            Assert.True(DateTime.UtcNow - began < TimeSpan.FromSeconds(15), "it never happened");
    }

    [Fact]
    public async Task Becoming_a_guest_leaves_an_invitation_as_it_was()
    {
        var code = NewSetupCode();
        await using var api = Api(setupCode: code);
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(Client(api), new SoftAuthenticator(Origin), code)).StatusCode);
        await db.ExecuteAsync($"INSERT INTO invitation (id, address, normalized, invited_by_id, created_at, link_sha256, link_expires_at) SELECT gen_random_uuid(), 'guest@example.com', 'guest@example.com', id, now(), '{EmailedLink.Hash("invented")}', now() + interval '1 day' FROM identity_user");
        await GuestAsync(api);

        var options = await Client(api).PostAsJsonAsync("/api/v1/auth/join/options", new { secret = "invented", userName = "somebody" }, Ct);
        Assert.Equal(HttpStatusCode.OK, options.StatusCode);
    }

    [Fact]
    public async Task Two_links_to_one_address_pressed_at_the_same_moment_make_one_guest()
    {
        await using var api = Api();
        var ((one, _), (two, _)) = (await VisitAsync(api), await VisitAsync(api));
        var (first, second) = (await LinkAsync(one, "guest@example.com"), await LinkAsync(two, "guest@example.com"));
        var answers = await Task.WhenAll(ConfirmAsync(Client(api), first), ConfirmAsync(Client(api), second));
        Assert.All(answers, a => Assert.Equal(HttpStatusCode.OK, a.StatusCode));
        Assert.Equal(1L, await GuestsAsync());
    }

    /// <summary>A guest has no passkey and nothing to get back in to. An account is reached by its passkey alone.</summary>
    [Fact]
    public async Task A_guests_link_lets_nobody_in_as_somebody_else_and_no_other_link_makes_a_guest()
    {
        var code = NewSetupCode();
        await using var api = Api(setupCode: code);
        var admin = Client(api);
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(admin, new SoftAuthenticator(Origin), code)).StatusCode);
        await db.ExecuteAsync("INSERT INTO person_address (id, user_id, address, normalized, created_at, confirmed_at, is_main) SELECT gen_random_uuid(), id, 'boss@example.com', 'boss@example.com', now(), now(), true FROM identity_user");

        var (visitor, _) = await VisitAsync(api);
        await RefusedAsync(HttpStatusCode.Conflict, ProblemTitles.AddressTaken, await ConfirmAsync(Client(api), await LinkAsync(visitor, "boss@example.com")));
        // Not as an address of the visitor's own, and not as a way back in.
        var secret = await LinkAsync(visitor, "guest@example.com");
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await Client(api).PostAsJsonAsync("/api/v1/addresses/confirm", new { secret }, Ct));
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await Client(api).PostAsJsonAsync("/api/v1/auth/way-back-in/options", new { secret }, Ct));
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(Client(api), secret)).StatusCode);

        // A guest gets no way back in. They are answered in turn, so once the admin's is sent, the guest's was passed over.
        foreach (var email in new[] { "guest@example.com", "boss@example.com" })
            Assert.Equal(HttpStatusCode.Accepted, (await Client(api).PostAsJsonAsync("/api/v1/auth/way-back-in/link", new { address = email }, Ct)).StatusCode);
        for (var began = DateTime.UtcNow; !WayBack("boss@example.com"); await Task.Delay(50, Ct))
            Assert.True(DateTime.UtcNow - began < TimeSpan.FromSeconds(15), "the admin's way back in was never sent");
        Assert.False(WayBack("guest@example.com"));
        bool WayBack(string to) => mail.Sent.Any(m => m.To == to && m.Text.Contains("way back in"));

        // Another person's links, of both kinds.
        await db.ExecuteAsync($"UPDATE person_address SET link_sha256 = '{EmailedLink.Hash("invented")}', link_expires_at = now() + interval '1 hour' WHERE normalized = 'boss@example.com'");
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await ConfirmAsync(Client(api), "invented"));
        await db.ExecuteAsync("UPDATE person_address SET confirmed_at = NULL, is_main = false WHERE normalized = 'boss@example.com'");
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await ConfirmAsync(Client(api), "invented"));
    }

    [Theory]
    [InlineData("RateLimits:DemoLink:PerCallerAnHour", "203.0.113.1", "other@example.com")]
    [InlineData("RateLimits:DemoLink:PerAddressADay", "203.0.113.2", "guest@example.com")]
    [InlineData("RateLimits:DemoLink:InAllADay", "203.0.113.2", "other@example.com")]
    public async Task Only_so_many_links_are_sent(string limit, string thenFrom, string thenTo)
    {
        await using var api = Api(settings: [("Proxy:Trusted", "true"), (limit, "1")]);
        var (first, _) = await VisitAsync(api, "203.0.113.1");
        await LinkAsync(first, "guest@example.com");
        var (next, _) = await VisitAsync(api, thenFrom);
        await RefusedAsync(HttpStatusCode.TooManyRequests, ProblemTitles.TooManyEmails, await AskAsync(next, thenTo));
        Assert.Single(mail.Sent);
    }

    [Fact]
    public async Task Without_email_a_demo_is_for_looking_only()
    {
        mail.IsOn = false;
        await using var api = Api();
        var (visitor, _) = await VisitAsync(api);
        await RefusedAsync(HttpStatusCode.Conflict, ProblemTitles.EmailIsOff, await AskAsync(visitor, "guest@example.com"));
        mail.IsOn = true;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await AskAsync(visitor, "a@example.com, b@example.com")).StatusCode);
        mail.Outcome = MailOutcome.Failed;
        await RefusedAsync(HttpStatusCode.ServiceUnavailable, ProblemTitles.EmailFailed, await AskAsync(visitor, "guest@example.com"));
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM person_address"));
    }

    [Fact]
    public async Task A_guest_is_forgotten_after_six_months_with_their_address()
    {
        await using var api = Api();
        await GuestAsync(api, email: "old@example.com");
        await db.ExecuteAsync("UPDATE person_address SET confirmed_at = now() - interval '6 months 1 day'");
        await GuestAsync(api, email: "new@example.com");
        Assert.Equal("new@example.com", await db.ScalarAsync<string>("SELECT string_agg(address, ' ') FROM person_address"));
        Assert.Equal(1L, await GuestsAsync());
    }

    [Fact]
    public async Task An_address_that_nobody_confirms_is_forgotten_once_its_link_has_ended()
    {
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        await using var api = Api().WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<TimeProvider>(clock)));
        await LinkAsync((await VisitAsync(api)).Client, "typed@example.com");
        clock.Now += TimeSpan.FromMinutes(59);
        await LinkAsync((await VisitAsync(api)).Client, "newer@example.com");
        Assert.Equal(2L, await db.ScalarAsync<long>("SELECT count(*) FROM person_address"));
        clock.Now += TimeSpan.FromMinutes(1);
        await VisitAsync(api);
        Assert.Equal("newer@example.com", await db.ScalarAsync<string>("SELECT string_agg(address, ' ') FROM person_address"));
    }

    [Fact]
    public async Task A_guests_address_and_link_are_in_no_log()
    {
        using var logs = new LogCapture();
        await using var api = Api(settings: [("Logging:LogLevel:Default", "Trace")]).WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(logs)));
        var (visitor, _) = await VisitAsync(api);
        var secret = await LinkAsync(visitor, "private.guest@example.com");
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(visitor, secret)).StatusCode);
        Assert.Contains(logs.Entries, e => e.Text.Contains("INSERT INTO person_address", StringComparison.Ordinal)); // the capture saw the writes
        Assert.DoesNotContain(logs.Entries, e => e.Text.Contains("private.", StringComparison.OrdinalIgnoreCase) || e.Text.Contains(secret, StringComparison.Ordinal));
    }

    /// <summary>Otherwise nobody would learn who came, which is why the demo asks.</summary>
    [Fact]
    public async Task A_demo_that_sends_email_does_not_start_without_somebody_to_tell()
    {
        (string, string)[] email = [("Email:Host", "smtp.example.com"), ("Email:From", "app@example.com"), ("Demo:TellAddress", "")];
        await using var demo = Api(settings: email);
        Assert.Contains("Demo:TellAddress", Assert.ThrowsAny<Exception>(() => demo.Services.GetRequiredService<IStartupValidator>().Validate()).ToString());
        await using var app = Api("Production", settings: email);
        app.Services.GetRequiredService<IStartupValidator>().Validate();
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
    public async Task A_guest_may_change_so_much_and_another_email_address_buys_no_more()
    {
        var code = NewSetupCode();
        await using var api = Api("Demo", code, ("Proxy:Trusted", "true"), ("RateLimits:Visitor:PermitLimit", "2"), ("RateLimits:Visitor:Window", "01:00:00"));
        var visitor = await GuestAsync(api, "203.0.113.1");
        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.Created, (await visitor.PostAsync(Events, Json(EventJson), Ct)).StatusCode);

        var sameAddress = await GuestAsync(api, "203.0.113.1", "second@example.com");
        foreach (var client in new[] { visitor, sameAddress })
        {
            var refused = await client.PostAsync(Events, Json(EventJson), Ct);
            Assert.Equal((HttpStatusCode.TooManyRequests, ProblemTitles.TooManyChanges), (refused.StatusCode, await TitleAsync(refused)));
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Events, Ct)).StatusCode); // reading is counted apart
        }
        // Somebody else, and the admin even from the same address, are not held up by it.
        var elsewhere = await GuestAsync(api, "203.0.113.2", "third@example.com");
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

        var visitor = await GuestAsync(api, "203.0.113.1");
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
        var visitor = await GuestAsync(api);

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
        var visitor = await GuestAsync(api);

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
    [InlineData("Production", "visitor", HttpStatusCode.Unauthorized)]
    [InlineData("Development", "visitor", HttpStatusCode.Unauthorized)]
    [InlineData("Production", "guest", HttpStatusCode.Unauthorized)]
    [InlineData("Demo", "visitor", HttpStatusCode.OK)]
    [InlineData("Demo", "guest", HttpStatusCode.OK)]
    public async Task A_visit_ends_with_the_demo(string environment, string role, HttpStatusCode expected)
    {
        await using var demo = Api();
        var entered = await Client(demo).PostAsync(WayIn, null, Ct);
        var cookie = entered.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(Naming.AppNames.Cookies.Deployed.Session + "=", StringComparison.Ordinal)).Split(';')[0];

        await db.ExecuteAsync($"UPDATE identity_user SET role = '{role}'");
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
