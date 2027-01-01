using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Slipway.Api;
using Slipway.Domain;
using Slipway.Naming;
using static Slipway.Integration.AuthFixture;
using static Slipway.Integration.Ceremony;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>
/// Enrollment by setup code, passkey sign-in and sign-out, through the real Api and
/// Identity, driven by <see cref="SoftAuthenticator"/>. Tests in a class run in turn, and each starts
/// from no owner, with a setup code of its own.
/// </summary>
public class AuthApiTests(AuthFixture db) : IClassFixture<AuthFixture>, IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await db.ResetOwnerAsync();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ---- Enrollment ----

    [Fact]
    public async Task Before_enrollment_the_state_says_so_and_names_the_environment()
    {
        await using var api = db.Api(NewSetupCode());
        var state = await Client(api).GetFromJsonAsync<AuthStateResponse>("/api/v1/auth/state", Ct);

        Assert.Equal(new AuthStateResponse(false, "Production", "localhost", Demo: false, WayBackIn: false), state);
    }

    [Fact]
    public async Task Enrollment_creates_the_owner_with_a_passkey_spends_the_code_and_signs_in()
    {
        // Identity accepts the software authenticator's "none" attestation.
        var code = NewSetupCode();
        await using var api = db.Api(code);
        var client = Client(api);

        var audited = await AuditCountAsync("enrollment", "owner");
        var (seen, from) = (await db.AuditIdsAsync(), DateTimeOffset.UtcNow);
        var enrolled = await EnrollAsync(client, new SoftAuthenticator(Origin), code, "owner");

        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
        Assert.Equal("owner", (await enrolled.Content.ReadFromJsonAsync<SessionResponse>(ApiJson, Ct))!.UserName);
        Assert.Equal("owner", (await client.GetFromJsonAsync<SessionResponse>("/api/v1/auth/session", ApiJson, Ct))!.UserName);
        Assert.True((await client.GetFromJsonAsync<AuthStateResponse>("/api/v1/auth/state", Ct))!.Enrolled);
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM identity_user_passkey"));
        Assert.Equal(1L, await db.ScalarAsync<long>($"SELECT count(*) FROM used_setup_code WHERE sha256 = '{SetupCode.Sha256Hex(code)}'"));
        Assert.Equal(audited + 1, await AuditCountAsync("enrollment", "owner"));
        AuditShape.Ceremony(await db.NewAuditEventAsync(seen), AuditEventKind.Enrollment, "owner", from, DateTimeOffset.UtcNow);
    }

    [Theory]
    [InlineData("wrong")]
    [InlineData("")]
    public async Task A_wrong_setup_code_is_refused_and_nothing_is_created(string presented)
    {
        await using var api = db.Api(NewSetupCode());
        var response = await Client(api).PostAsJsonAsync("/api/v1/auth/enrollment/options", new { setupCode = presented, userName = "owner" }, Ct);

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, ProblemTitles.SetupCodeRefused);
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM identity_user"));
    }

    [Theory]
    [InlineData("""{"userName":"owner"}""")]
    [InlineData("""{"setupCode":null,"userName":"owner"}""")]
    public async Task A_missing_setup_code_is_refused_as_a_wrong_one(string body)
    {
        await using var api = db.Api(NewSetupCode());
        foreach (var path in new[] { "/api/v1/auth/enrollment/options", "/api/v1/auth/enrollment" })
            await AssertProblemAsync(await Client(api).PostAsync(path, Json(body), Ct), HttpStatusCode.Forbidden, ProblemTitles.SetupCodeRefused);
    }

    /// <summary>
    /// Refused before the browser is asked for a passkey. Refused after, it would leave the device a
    /// passkey that signs in to nothing.
    /// </summary>
    [Theory]
    [InlineData("Ann Example")]
    [InlineData("Zoë")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("257 long")]
    public async Task A_user_name_that_cannot_be_kept_is_refused_before_a_passkey_is_made(string? userName)
    {
        if (userName == "257 long") userName = new string('a', 257);
        var code = NewSetupCode();
        await using var api = db.Api(code);
        var response = await Client(api).PostAsJsonAsync("/api/v1/auth/enrollment/options", new { setupCode = code, userName }, Ct);

        await AssertProblemAsync(response, HttpStatusCode.UnprocessableEntity, "Use only unaccented letters, digits and - . _ @ + in the user name, and at most 256 characters.");
    }

    [Theory]
    [InlineData("Ann.Example-1_a+b@example.org")]
    [InlineData("256 long")]
    public async Task A_user_name_the_first_step_accepts_enrolls(string userName)
    {
        if (userName == "256 long") userName = new string('a', 256);
        var code = NewSetupCode();
        await using var api = db.Api(code);

        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(Client(api), new SoftAuthenticator(Origin), code, userName)).StatusCode);
    }

    [Fact]
    public async Task The_run_copy_sets_no_cookie_the_deployed_copy_sets()
    {
        async Task<string[]> CookiesOf(string instance)
        {
            await db.ResetOwnerAsync();
            var code = NewSetupCode();
            await using var api = db.Api(code).WithWebHostBuilder(b => b.UseSetting("App:Instance", instance));
            var client = Client(api);
            var options = await client.PostAsJsonAsync("/api/v1/auth/enrollment/options", new { setupCode = code, userName = "owner" }, Ct);
            var enrolled = await EnrollAsync(client, new SoftAuthenticator(Origin), code);
            var token = await client.GetAsync("/api/v1/auth/csrf-token", Ct);
            return [.. new[] { options, enrolled, token }.SelectMany(r => r.Headers.GetValues("Set-Cookie")).Select(c => c.Split('=')[0]).Distinct().Order()];
        }

        static string[] Expected(AppNames.Cookies names) => [.. new[] { names.Session, names.PasskeyChallenge, names.Csrf }.Order()];

        Assert.Equal(Expected(AppNames.Cookies.Run), await CookiesOf(AppNames.Instances.Run));
        Assert.Equal(Expected(AppNames.Cookies.Deployed), await CookiesOf(AppNames.Instances.Deployed));
    }

    [Fact]
    public async Task No_setup_code_configured_accepts_none()
    {
        await using var api = db.Api("");
        var response = await Client(api).PostAsJsonAsync("/api/v1/auth/enrollment/options", new { setupCode = "", userName = "owner" }, Ct);

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, ProblemTitles.SetupCodeRefused);
    }

    [Fact]
    public async Task Once_an_owner_exists_enrollment_answers_409()
    {
        var code = NewSetupCode();
        await using var api = db.Api(code);
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(Client(api), new SoftAuthenticator(Origin), code)).StatusCode);

        var again = await EnrollAsync(Client(api), new SoftAuthenticator(Origin), code, "second");

        await AssertProblemAsync(again, HttpStatusCode.Conflict, ProblemTitles.AlreadyEnrolled);
    }

    [Fact]
    public async Task A_spent_code_is_refused_after_the_owner_is_reset_and_a_fresh_one_enrolls()
    {
        // What reset-owner does to the rows; the command itself is OwnerCommandsTests' subject.
        var spent = NewSetupCode();
        await using (var first = db.Api(spent))
            Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(Client(first), new SoftAuthenticator(Origin), spent)).StatusCode);
        await db.ResetOwnerAsync();

        await using (var reused = db.Api(spent))
            await AssertProblemAsync(await EnrollAsync(Client(reused), new SoftAuthenticator(Origin), spent), HttpStatusCode.Forbidden, ProblemTitles.SetupCodeRefused);
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM identity_user"));

        var fresh = NewSetupCode();
        await using var api = db.Api(fresh);
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(Client(api), new SoftAuthenticator(Origin), fresh)).StatusCode);
    }

    public static TheoryData<string, SoftAuthenticator.Variant> HostileRegistrations => new()
    {
        { "a foreign origin", new() { Origin = "http://localhost:6666" } },
        { "crossOrigin", new() { CrossOrigin = true } },
        { "user not verified", new() { UserVerified = false } },
        { "malformed CBOR", new() { MalformedCbor = true } },
    };

    [Theory]
    [MemberData(nameof(HostileRegistrations))]
    public async Task A_refused_registration_creates_nothing_and_leaves_the_code_unspent(string _, SoftAuthenticator.Variant variant)
    {
        // Nothing exists before the ceremony succeeds.
        var code = NewSetupCode();
        await using var api = db.Api(code);

        var response = await EnrollAsync(Client(api), new SoftAuthenticator(Origin), code, variant: variant);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, ProblemTitles.PasskeyRefused);
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM identity_user"));
        Assert.Equal(0L, await db.ScalarAsync<long>($"SELECT count(*) FROM used_setup_code WHERE sha256 = '{SetupCode.Sha256Hex(code)}'"));
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(Client(api), new SoftAuthenticator(Origin), code)).StatusCode);
    }

    [Fact]
    public async Task The_rp_id_is_localhost_whatever_the_Host_header_says()
    {
        // Without ServerDomain the RP ID is the Host header, and 127.0.0.1 is admitted.
        var code = NewSetupCode();
        await using var api = db.Api(code);
        foreach (var host in new[] { "localhost", "127.0.0.1", "[::1]" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/enrollment/options")
            {
                Content = JsonContent.Create(new { setupCode = code, userName = "owner" }),
            };
            request.Headers.Host = host;
            var options = JsonNode.Parse(await (await Client(api).SendAsync(request, Ct)).EnsureSuccessStatusCode().Content.ReadAsStringAsync(Ct))!;

            Assert.Equal("localhost", options["rp"]!["id"]!.GetValue<string>());
            Assert.Equal("required", options["authenticatorSelection"]!["userVerification"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task A_hosted_copy_enrolls_and_signs_in_under_its_own_domain()
    {
        const string domain = "demo.example", origin = "https://demo.example";
        var code = NewSetupCode();
        await using var api = db.Api(code).WithWebHostBuilder(b => b
            .UseSetting("AllowedHosts", domain)
            .UseSetting("Auth:PasskeyDomain", domain)
            .UseSetting("Auth:AllowedOrigins", origin));
        HttpClient Visitor() => api.CreateClient(new() { BaseAddress = new Uri(origin) });
        var authenticator = new SoftAuthenticator(origin);

        Assert.Equal(domain, (await Visitor().GetFromJsonAsync<AuthStateResponse>("/api/v1/auth/state", Ct))!.PasskeyDomain);
        // The stand-in authenticator takes any RP ID it is given. A browser refuses one that is not the page's.
        var options = JsonNode.Parse(await (await Visitor().PostAsJsonAsync("/api/v1/auth/enrollment/options", new { setupCode = code, userName = "owner" }, Ct)).Content.ReadAsStringAsync(Ct))!;
        Assert.Equal(domain, options["rp"]!["id"]!.GetValue<string>());
        Assert.Equal(domain, JsonNode.Parse(await SignInOptionsAsync(Visitor()))!["rpId"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(Visitor(), authenticator, code)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(Visitor(), authenticator)).StatusCode);
    }

    [Fact]
    public async Task Finishing_with_no_ceremony_underway_is_a_400_not_a_500()
    {
        // An expired, missing or spent challenge cookie makes Identity throw.
        var code = NewSetupCode();
        await using var api = db.Api(code);
        var withoutOptions = Json("""{"setupCode":"CODE","credential":{"id":"AA","rawId":"AA","type":"public-key","clientExtensionResults":{},"response":{"clientDataJSON":"AA","attestationObject":"AA"}}}""".Replace("CODE", code));

        await AssertProblemAsync(await Client(api).PostAsync("/api/v1/auth/enrollment", withoutOptions, Ct), HttpStatusCode.BadRequest, ProblemTitles.NoCeremony);
        await AssertProblemAsync(await Client(api).PostAsync("/api/v1/auth/sign-in", Json("""{"id":"AA","rawId":"AA","type":"public-key","clientExtensionResults":{},"response":{"clientDataJSON":"AA","authenticatorData":"AA","signature":"AA"}}"""), Ct),
            HttpStatusCode.BadRequest, ProblemTitles.NoCeremony);
    }

    [Fact]
    public async Task Finishing_a_sign_in_with_no_body_is_a_400_not_a_500()
    {
        await using var api = db.Api(NewSetupCode());
        var client = Client(api);
        await SignInOptionsAsync(client);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/v1/auth/sign-in", Json(""), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/v1/auth/sign-in", null, Ct)).StatusCode);
    }

    // ---- Sign-in ----

    [Fact]
    public async Task The_owners_passkey_signs_in_from_a_fresh_browser()
    {
        var (api, authenticator) = await EnrolledAsync();
        await using var _ = api;
        var browser = Client(api);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/v1/auth/session", Ct)).StatusCode);
        var audited = await AuditCountAsync("sign_in_succeeded", "owner");
        var (seen, from) = (await db.AuditIdsAsync(), DateTimeOffset.UtcNow);

        var signedIn = await SignInAsync(browser, authenticator);

        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        Assert.Equal("owner", (await browser.GetFromJsonAsync<SessionResponse>("/api/v1/auth/session", ApiJson, Ct))!.UserName);
        Assert.Equal(audited + 1, await AuditCountAsync("sign_in_succeeded", "owner"));
        AuditShape.Ceremony(await db.NewAuditEventAsync(seen), AuditEventKind.SignInSucceeded, "owner", from, DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task A_passkey_this_app_does_not_know_is_told_so()
    {
        var (api, _) = await EnrolledAsync();
        await using var __ = api;
        var audited = await AuditCountAsync("sign_in_failed", AuditEvent.UnknownActor);
        var (seen, from) = (await db.AuditIdsAsync(), DateTimeOffset.UtcNow);

        var stranger = await SignInAsync(Client(api), new SoftAuthenticator(Origin, registeredElsewhere: SoftAuthenticator.ForeignUserHandle()));

        await AssertProblemAsync(stranger, HttpStatusCode.Unauthorized, ProblemTitles.NotRegisteredHere);
        Assert.Equal(audited + 1, await AuditCountAsync("sign_in_failed", AuditEvent.UnknownActor));
        AuditShape.Ceremony(await db.NewAuditEventAsync(seen), AuditEventKind.SignInFailed, AuditEvent.UnknownActor, from, DateTimeOffset.UtcNow);
    }

    public static TheoryData<string, SoftAuthenticator.Variant> HostileAssertions => new()
    {
        { "a foreign origin", new() { Origin = "http://localhost:6666" } },
        { "crossOrigin", new() { CrossOrigin = true } },
        { "user not verified", new() { UserVerified = false } },
        { "a counter that did not advance", new() { SignCount = 0 } },
        { "truncated authenticator data", new() { MalformedCbor = true } },
    };

    [Theory]
    [MemberData(nameof(HostileAssertions))]
    public async Task A_hostile_assertion_is_refused(string _, SoftAuthenticator.Variant variant)
    {
        var (api, authenticator) = await EnrolledAsync();
        await using var __ = api;
        var browser = Client(api);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(browser, authenticator)).StatusCode); // the counter is now 1

        var hostile = await SignInAsync(Client(api), authenticator, variant);

        Assert.Equal(HttpStatusCode.Unauthorized, hostile.StatusCode);
    }

    [Fact]
    public async Task A_replayed_sign_in_is_refused()
    {
        var (api, authenticator) = await EnrolledAsync();
        await using var _ = api;
        var browser = Client(api, cookies: false);
        var options = await browser.PostAsync("/api/v1/auth/sign-in/options", null, Ct);
        var challengeCookie = SetCookie(options, AppNames.Cookies.Deployed.PasskeyChallenge);
        var assertion = authenticator.Assert(await options.Content.ReadAsStringAsync(Ct));

        Assert.Equal(HttpStatusCode.OK, (await PostWithCookie(browser, "/api/v1/auth/sign-in", assertion, challengeCookie)).StatusCode);
        // The same exchange again, challenge cookie and all: caught by the sign counter.
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostWithCookie(browser, "/api/v1/auth/sign-in", assertion, challengeCookie)).StatusCode);
    }

    /// <summary>Each reads the counter before any has stored it, so the counter refuses none of them.</summary>
    [Fact]
    public async Task One_sign_in_sent_several_times_at_once_succeeds_once_and_is_refused_otherwise()
    {
        var (api, authenticator) = await EnrolledAsync();
        await using var _ = api;
        var browser = Client(api, cookies: false);
        var options = await browser.PostAsync("/api/v1/auth/sign-in/options", null, Ct);
        var challengeCookie = SetCookie(options, AppNames.Cookies.Deployed.PasskeyChallenge);
        var assertion = authenticator.Assert(await options.Content.ReadAsStringAsync(Ct));
        var audited = await AuditCountAsync("sign_in_succeeded", "owner");

        var answers = await db.TogetherAsync("SELECT 1 FROM identity_user FOR UPDATE",
            Enumerable.Repeat(() => PostWithCookie(browser, "/api/v1/auth/sign-in", assertion, challengeCookie), 4));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized], answers.Select(a => a.StatusCode).Order());
        Assert.Equal(audited + 1, await AuditCountAsync("sign_in_succeeded", "owner"));
    }

    [Fact]
    public async Task A_lockout_on_the_user_does_not_stop_the_passkey()
    {
        // Lockout is off for new users; even set on this one, the
        // passkey still signs in, so the deferred password path could never lock it out.
        var (api, authenticator) = await EnrolledAsync();
        await using var _ = api;
        await db.ExecuteAsync("UPDATE identity_user SET lockout_enabled = true, lockout_end = now() + interval '1 day'");

        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(Client(api), authenticator)).StatusCode);
    }

    // ---- Cookies and sessions ----

    [Fact]
    public async Task Every_cookie_the_ceremonies_set_is_host_prefixed_secure_strict_and_http_only()
    {
        // The antiforgery cookie is the one exception, and not a ceremony's.
        var code = NewSetupCode();
        await using var api = db.Api(code);
        var client = Client(api, cookies: false);
        var options = await client.PostAsJsonAsync("/api/v1/auth/enrollment/options", new { setupCode = code, userName = "owner" }, Ct);
        var challenge = SetCookie(options, AppNames.Cookies.Deployed.PasskeyChallenge);
        var enrolled = await PostWithCookie(client, "/api/v1/auth/enrollment",
            $$"""{"setupCode":"{{code}}","credential":{{new SoftAuthenticator(Origin).Register(await options.Content.ReadAsStringAsync(Ct))}}}""", challenge);
        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);

        var cookies = options.Headers.GetValues("Set-Cookie").Concat(enrolled.Headers.GetValues("Set-Cookie")).ToList();
        Assert.Contains(cookies, c => c.StartsWith(AppNames.Cookies.Deployed.Session + "=", StringComparison.Ordinal));
        Assert.All(cookies, c =>
        {
            var attributes = c.Split(';', StringSplitOptions.TrimEntries).Skip(1).Select(a => a.ToLowerInvariant()).ToList();
            Assert.StartsWith("__Host-", c);
            Assert.Contains("secure", attributes);
            Assert.Contains("httponly", attributes);
            Assert.Contains("samesite=strict", attributes);
            Assert.Contains("path=/", attributes);
            Assert.DoesNotContain(attributes, a => a.StartsWith("domain=", StringComparison.Ordinal));
        });

        // The session is persistent, for about 7 days.
        var session = cookies.Single(c => c.StartsWith(AppNames.Cookies.Deployed.Session + "=", StringComparison.Ordinal));
        var expires = DateTimeOffset.Parse(session.Split(';', StringSplitOptions.TrimEntries).Single(a => a.StartsWith("expires=", StringComparison.OrdinalIgnoreCase))[8..]);
        Assert.InRange(expires - DateTimeOffset.UtcNow, TimeSpan.FromDays(7) - TimeSpan.FromMinutes(5), TimeSpan.FromDays(7) + TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task A_cookie_copied_before_sign_out_is_refused_within_the_validation_interval()
    {
        // Sign-out rotates the stamp; a copy keeps working until its next check.
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        var code = NewSetupCode();
        await using var api = db.Api(code, clock);
        var browser = Client(api);
        var enrolled = await EnrollAsync(browser, new SoftAuthenticator(Origin), code);
        var copied = SetCookie(enrolled, AppNames.Cookies.Deployed.Session);
        var thief = Client(api, cookies: false);
        var audited = await AuditCountAsync("sign_out", "owner");
        var (seen, signedOutAt) = (await db.AuditIdsAsync(), clock.Now); // the pinned clock: the app's time

        Assert.Equal(HttpStatusCode.NoContent, (await SignOutAsync(browser)).StatusCode);
        clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal(HttpStatusCode.OK, (await GetWithCookie(thief, "/api/v1/auth/session", copied)).StatusCode); // the lag D4 accepted
        clock.Now += TimeSpan.FromSeconds(31);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetWithCookie(thief, "/api/v1/auth/session", copied)).StatusCode);
        Assert.Equal(audited + 1, await AuditCountAsync("sign_out", "owner"));
        AuditShape.Ceremony(await db.NewAuditEventAsync(seen), AuditEventKind.SignOut, "owner", signedOutAt, signedOutAt);
    }

    /// <summary>The cookie works until its stamp is next checked. Nothing deletes an audit entry, so it must not add more.</summary>
    [Fact]
    public async Task A_cookie_that_was_signed_out_adds_nothing_to_the_audit_log()
    {
        var code = NewSetupCode();
        await using var api = db.Api(code).WithWebHostBuilder(b => b.UseSetting("Auth:StampValidationInterval", "00:01:00"));
        var client = Client(api);
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(client, new SoftAuthenticator(Origin), code)).StatusCode);
        var issued = await client.GetAsync("/api/v1/auth/csrf-token", Ct);
        var token = (await issued.Content.ReadFromJsonAsync<CsrfTokenResponse>(Ct))!.Token;
        var cookies = issued.RequestMessage!.Headers.GetValues("Cookie").Concat(issued.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]));
        var kept = string.Join("; ", cookies);
        var before = await AuditCountAsync("sign_out", "owner");

        for (var i = 0; i < 3; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/sign-out") { Headers = { { "Cookie", kept }, { "X-CSRF-TOKEN", token } } };
            Assert.Equal(HttpStatusCode.NoContent, (await Client(api, cookies: false).SendAsync(request, Ct)).StatusCode);
        }

        Assert.Equal(before + 1, await AuditCountAsync("sign_out", "owner"));
    }

    [Fact]
    public async Task A_session_ends_thirty_days_after_sign_in_however_often_it_is_used()
    {
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        var code = NewSetupCode();
        await using var api = db.Api(code, clock);
        var authenticator = new SoftAuthenticator(Origin);
        var browser = Client(api);
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(browser, authenticator, code)).StatusCode);
        async Task<HttpStatusCode> VisitAsync() => (await browser.GetAsync("/api/v1/auth/session", Ct)).StatusCode;

        // Used every day, so it is renewed long before the seven days without use are over.
        for (var day = 1; day < 30; day++)
        {
            clock.Now += TimeSpan.FromDays(1);
            Assert.True(await VisitAsync() == HttpStatusCode.OK, $"ended on day {day}");
        }
        clock.Now += TimeSpan.FromDays(1);
        Assert.Equal(HttpStatusCode.Unauthorized, await VisitAsync());

        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(browser, authenticator)).StatusCode);
        clock.Now += TimeSpan.FromDays(1);
        Assert.Equal(HttpStatusCode.OK, await VisitAsync());
    }

    // ---- Support ----

    async Task<(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Api, SoftAuthenticator Authenticator)> EnrolledAsync()
    {
        var code = NewSetupCode();
        var api = db.Api(code);
        var authenticator = new SoftAuthenticator(Origin);
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(Client(api), authenticator, code)).StatusCode);
        return (api, authenticator);
    }

    /// <summary>audit_event is append-only and shared by the class, so tests count deltas.</summary>
    Task<long> AuditCountAsync(string kind, string actor) =>
        db.ScalarAsync<long>($"SELECT count(*) FROM audit_event WHERE kind = '{kind}' AND actor = '{actor}'");

    static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string title)
    {
        Assert.Equal(status, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(title, problem.GetProperty("title").GetString());
    }

    /// <summary>The name=value part of a Set-Cookie, to replay by hand.</summary>
    static string SetCookie(HttpResponseMessage response, string name) =>
        response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(name + "=", StringComparison.Ordinal)).Split(';')[0];

    static Task<HttpResponseMessage> PostWithCookie(HttpClient client, string path, string json, string cookie)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = Json(json) };
        request.Headers.Add("Cookie", cookie);
        return client.SendAsync(request, Ct);
    }

    static Task<HttpResponseMessage> GetWithCookie(HttpClient client, string path, string cookie)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", cookie);
        return client.SendAsync(request, Ct);
    }
}
