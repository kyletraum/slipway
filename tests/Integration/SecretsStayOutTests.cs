using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;
using Slipway.Infrastructure;
using Slipway.Naming;
using static Slipway.Integration.AuthFixture;
using static Slipway.Integration.Ceremony;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>
/// No secret reaches a log, a trace or an error response. The real
/// secrets of a session (the setup code, a passkey assertion, the session cookie, the CSRF token and
/// its cookie) are driven through enrollment, sign-in, a failed and a malformed sign-in, sign-out and a
/// 500, and a canary is pasted into every field of every anonymous endpoint and into a query string.
/// Everything is captured at Trace, in Production configuration, and scanned in every encoding a
/// secret is likely to take.
/// </summary>
/// <remarks>
/// There is no redaction filter: one is written only if this goes red. Secrets travel only in
/// POST bodies and cookies, so what this proves is that nothing on the way writes them down.
/// </remarks>
public class SecretsStayOutTests(AuthFixture db) : IClassFixture<AuthFixture>
{
    (WebApplicationFactory<Program> Api, LogCapture Logs, Spans Spans) Api(string setupCode, string? connectionString = null)
    {
        var logs = new LogCapture();
        var spans = new Spans();
        var api = db.Api(setupCode).WithWebHostBuilder(b =>
        {
            b.UseSetting("Logging:LogLevel:Default", "Trace")
             .UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace")
             .UseSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore", "Trace")
             // The category the Api pins off in code: configuration asking for it must not win.
             .UseSetting("Logging:LogLevel:Microsoft.AspNetCore.Hosting.Diagnostics", "Trace")
             .ConfigureLogging(l => l.AddProvider(logs))
             .ConfigureTestServices(s => s.ConfigureOpenTelemetryTracerProvider(t => t.AddInMemoryExporter(spans)));
            if (connectionString is not null)
                b.UseSetting("ConnectionStrings:app", connectionString)
                 .UseSetting("Aspire:Npgsql:EntityFrameworkCore:PostgreSQL:DisableRetry", "true")
                 .WithTestAuth();
        });
        return (api, logs, spans);
    }

    static HttpClient Recording(WebApplicationFactory<Program> api, List<string> bodies) =>
        api.CreateDefaultClient(Https, new ErrorBodies(bodies), new CookieContainerHandler());

    [Fact]
    public async Task No_secret_reaches_a_log_a_trace_or_an_error_body()
    {
        await db.ResetOwnerAsync();
        var setupCode = NewSetupCode();
        var pasted = "canary" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var (api, logs, spans) = Api(setupCode);
        await using var _ = api;
        var bodies = new List<string>();
        var browser = Recording(api, bodies);
        var owner = new SoftAuthenticator(Origin);

        // Enrollment, then a fresh sign-in whose assertion is kept to look for.
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(browser, owner, setupCode)).StatusCode);
        var signedIn = Recording(api, bodies);
        var assertion = JsonNode.Parse(owner.Assert(await SignInOptionsAsync(signedIn)))!;
        var signIn = await signedIn.PostAsync("/api/v1/auth/sign-in", Json(assertion.ToJsonString()), Ct);
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        var session = signIn.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(AppNames.Cookies.Deployed.Session + "=", StringComparison.Ordinal)).Split(';')[0][(AppNames.Cookies.Deployed.Session.Length + 1)..];
        var token = (await signedIn.GetFromJsonAsync<Api.CsrfTokenResponse>("/api/v1/auth/csrf-token", Ct))!.Token;

        // A failed and a malformed sign-in, and the health route once (the trace guard's span).
        await SignInAsync(Recording(api, bodies), new SoftAuthenticator(Origin, registeredElsewhere: SoftAuthenticator.ForeignUserHandle()));
        await SignInAsync(Recording(api, bodies), owner, new() { MalformedCbor = true });
        await browser.GetAsync("/api/v1/system/health", Ct);

        // The canary in every field of every anonymous endpoint, and in a query string. Each must reach
        // its handler, so a 429 would mean this proved nothing (the fixture raises the limiter).
        var anonymous = Recording(api, bodies);
        // "@@" stands for the canary: the JSON's closing braces defeat an interpolated raw string.
        var injected = new (string Path, string Body)[]
        {
            ("/api/v1/auth/enrollment/options?q=@@", """{"setupCode":"@@","userName":"@@"}"""),
            ("/api/v1/auth/enrollment?q=@@", """{"setupCode":"@@","credential":{"id":"@@","rawId":"@@","type":"@@","clientExtensionResults":{},"response":{"clientDataJSON":"@@","attestationObject":"@@"}}}"""),
            ("/api/v1/addresses/confirm?q=@@", """{"secret":"@@"}"""),
            ("/api/v1/auth/way-back-in/link?q=@@", """{"address":"@@"}"""),
            ("/api/v1/auth/way-back-in/options?q=@@", """{"secret":"@@"}"""),
            ("/api/v1/auth/way-back-in?q=@@", """{"secret":"@@","credential":{"id":"@@"}}"""),
            ("/api/v1/auth/join/options?q=@@", """{"secret":"@@","userName":"@@"}"""),
            ("/api/v1/auth/join?q=@@", """{"secret":"@@","credential":{"id":"@@"}}"""),
            ("/api/v1/auth/sign-in/options?q=@@", """{"userName":"@@"}"""),
            ("/api/v1/auth/sign-in?q=@@", """{"id":"@@","rawId":"@@","type":"@@","clientExtensionResults":{},"response":{"clientDataJSON":"@@","authenticatorData":"@@","signature":"@@","userHandle":"@@"}}"""),
        };
        foreach (var (path, body) in injected)
            Assert.NotEqual(HttpStatusCode.TooManyRequests,
                (await anonymous.PostAsync(path.Replace("@@", pasted), Json(body.Replace("@@", pasted)), Ct)).StatusCode);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, (await anonymous.GetAsync($"/api/v1/auth/state?q={pasted}", Ct)).StatusCode);

        // A 500, with the session cookie on the request.
        var (broken, brokenLogs, brokenSpans) = Api(setupCode, "Host=localhost;Port=1;Timeout=2");
        await using (broken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/events?q={pasted}");
            request.Headers.Add(TestAuth.Header, "owner");
            request.Headers.Add("Cookie", $"{AppNames.Cookies.Deployed.Session}={session}");
            Assert.Equal(HttpStatusCode.InternalServerError, (await Recording(broken, bodies).SendAsync(request, Ct)).StatusCode);
        }

        // Sign-out, with the token.
        using (var signOut = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/sign-out"))
        {
            signOut.Headers.Add("X-CSRF-TOKEN", token);
            Assert.Equal(HttpStatusCode.NoContent, (await signedIn.SendAsync(signOut, Ct)).StatusCode);
        }

        // The non-empty guards: the capture saw the host's own lines and a span, so a silent provider
        // or a missing exporter cannot pass.
        var allLogs = logs.Entries.Concat(brokenLogs.Entries).ToList();
        Assert.Contains(allLogs, e => e.Category.StartsWith("Microsoft.AspNetCore.Routing", StringComparison.Ordinal));
        Assert.Contains(allLogs, e => e.Level == LogLevel.Trace);
        // The request lines that carried the query string stay off.
        Assert.DoesNotContain(allLogs, e => e.Category == "Microsoft.AspNetCore.Hosting.Diagnostics" && e.Level < LogLevel.Warning);
        Assert.Contains(spans.Snapshot(), s => s.TagObjects.Any(t => t.Key == "url.path" && Equals(t.Value, "/api/v1/system/health")));
        // EF writes parameter values only with sensitive-data logging on.
        var options = api.Services.CreateScope().ServiceProvider.GetRequiredService<DbContextOptions<SlipwayDbContext>>();
        Assert.False(options.FindExtension<CoreOptionsExtension>()?.IsSensitiveDataLoggingEnabled ?? false);

        var secrets = new (string, string)[]
        {
            ("the setup code", setupCode),
            ("the passkey signature", assertion["response"]!["signature"]!.GetValue<string>()),
            ("the passkey client data", assertion["response"]!["clientDataJSON"]!.GetValue<string>()),
            ("the session cookie", session),
            ("the CSRF token", token),
            ("the pasted canary", pasted),
            // The login's password, which this Api holds in its connection string.
            ("the API login's password", db.ApiPassword),
        };
        var auditRows = await db.ScalarAsync<string>("SELECT coalesce(string_agg(row_to_json(a)::text, ' '), '') FROM audit_event a");
        var haystack = allLogs.Select(e => $"[{e.Category} {e.Level}] {e.Text}")
            .Concat(spans.Snapshot().Concat(brokenSpans.Snapshot()).Select(SecretScan.Describe))
            .Concat(bodies)
            .Append(auditRows ?? "");

        var hits = SecretScan.Hits(secrets, haystack).ToList();
        Assert.True(hits.Count == 0, "found:\n" + string.Join("\n", hits.Take(20)));
    }

    [Fact]
    public async Task The_scan_finds_a_secret_logged_at_Debug_in_any_encoding()
    {
        // Seen failing, and kept: the capture, the levels and the scanner together, in the same
        // Production configuration, find a secret the moment anything logs one.
        var secret = "canary" + Guid.NewGuid().ToString("N");
        var (api, logs, _) = Api(NewSetupCode());
        await using var _ = api;
        await api.CreateClient().GetAsync("/api/v1/system/health", Ct);
        var log = api.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Slipway.Leak");

        log.LogDebug("plain {Value}", secret);
        log.LogDebug("inside a base64 blob {Value}", Convert.ToBase64String([0x01, .. System.Text.Encoding.UTF8.GetBytes(secret), 0x02]));
        using (log.BeginScope(new Dictionary<string, object> { ["Escaped"] = Uri.EscapeDataString(secret + "/x") }))
            log.LogDebug("in a scope");

        var found = SecretScan.Hits([("secret", secret)], logs.Entries.Select(e => e.Text)).ToList();
        Assert.Contains(found, h => h.Contains("plain"));
        Assert.Contains(found, h => h.Contains("inside a base64 blob"));
        Assert.Contains(found, h => h.Contains("in a scope"));
    }
}
