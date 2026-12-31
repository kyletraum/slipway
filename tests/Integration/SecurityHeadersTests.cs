using System.Net;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>
/// Every status the Api produces carries the security headers, and
/// the middleware order serves the page before authentication. No database: the 500 comes from
/// a connection string that points at a closed port.
/// </summary>
public class SecurityHeadersTests
{
    const string Csp = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; "
        + "frame-ancestors 'none'; base-uri 'none'; form-action 'self'; object-src 'none'";

    static WebApplicationFactory<Program> Api(string? webRoot = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production")
             // Nothing listens on port 1. Aspire's retrying strategy is off so the 500 is immediate.
             .UseSetting("ConnectionStrings:app", "Host=localhost;Port=1;Timeout=2")
             .UseSetting("Aspire:Npgsql:EntityFrameworkCore:PostgreSQL:DisableRetry", "true")
             // Signed in where a row asks: an anonymous request is 401 before anything
             // else runs, so the other statuses need a session to be reached.
             .WithTestAuth();
            if (webRoot is not null)
                b.UseSetting(WebHostDefaults.WebRootKey, webRoot);
        });

    /// <summary>Each status the Api produces, and a request that produces it.</summary>
    public static TheoryData<HttpStatusCode, string, string, string?, string?, bool> Producers => new()
    {
        { HttpStatusCode.OK, "GET", "/api/v1/system/health", null, null, false },
        { HttpStatusCode.BadRequest, "POST", "/api/v1/events", "application/json", "{", true }, // binding fails first
        { HttpStatusCode.Unauthorized, "GET", "/api/v1/events", null, null, false },
        { HttpStatusCode.Forbidden, "POST", "/api/v1/events", "application/json", "same-site", true }, // layer 2
        { HttpStatusCode.Forbidden, "POST", "/api/v1/events", "application/json", "{}", true }, // no CSRF token
        { HttpStatusCode.NotFound, "GET", "/api/v1/no-such-route", null, null, true },
        { HttpStatusCode.UnsupportedMediaType, "POST", "/api/v1/events", "text/plain", "a,b", true },
        { HttpStatusCode.InternalServerError, "GET", "/api/v1/events", null, null, true },
    };

    [Theory]
    [MemberData(nameof(Producers))]
    public async Task Every_status_carries_the_security_headers(HttpStatusCode status, string method, string path, string? type, string? body, bool signedIn)
    {
        await using var api = Api();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (signedIn)
            request.Headers.Add(TestAuth.Header, "owner");
        if (body == "same-site")
        {
            request.Headers.Add("Sec-Fetch-Site", "same-site");
            request.Content = new StringContent("{}", Encoding.UTF8, type!);
        }
        else if (body is not null)
            request.Content = new StringContent(body, Encoding.UTF8, type!);

        var response = await api.CreateClient().SendAsync(request, Ct);

        Assert.Equal(status, response.StatusCode);
        AssertHeaders(response);
    }

    [Fact]
    public async Task The_page_and_its_assets_are_served_before_authentication_under_the_policy()
    {
        // A static file served AFTER authorization falls under the fallback
        // policy and would answer 401 or a redirect, so the published page could not load.
        var root = Directory.CreateTempSubdirectory("wwwroot-");
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "index.html"), "<!doctype html><title>Page</title>");
            Directory.CreateDirectory(Path.Combine(root.FullName, "assets"));
            File.WriteAllText(Path.Combine(root.FullName, "assets", "app.js"), "console.log(1);");
            await using var api = Api(root.FullName);
            var client = api.CreateClient();

            var page = await client.GetAsync("/", Ct);
            var asset = await client.GetAsync("/assets/app.js", Ct);
            var anonymousApi = await client.GetAsync("/api/v1/auth/session", Ct);

            Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Unauthorized), (page.StatusCode, asset.StatusCode, anonymousApi.StatusCode));
            Assert.Equal(Csp, Assert.Single(page.Headers.GetValues("Content-Security-Policy")));
            AssertHeaders(page);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_401_names_no_login_page()
    {
        // The cookie handler's redirect event answers 401, and nothing points at a login path.
        await using var api = Api();
        var response = await api.CreateClient().GetAsync("/api/v1/auth/session", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    /// <summary>
    /// A browser remembers it for a year and for every port of the host, so <c>localhost</c> must never send it: each
    /// other app on the machine would stop answering.
    /// </summary>
    [Theory]
    [InlineData("https://demo.example", null, true)]
    [InlineData("http://demo.example", "https", true)] // as Azure's proxy passes it on
    [InlineData("http://demo.example", null, false)]
    [InlineData("https://localhost", null, false)]
    [InlineData("https://localhost:8443", null, false)]
    [InlineData("https://app.localhost", null, false)]
    [InlineData("https://127.0.0.1", null, false)]
    [InlineData("https://[::1]", null, false)]
    public async Task Only_a_hosted_copy_tells_the_browser_to_insist_on_HTTPS(string address, string? forwardedProto, bool insists)
    {
        await using var api = Api().WithWebHostBuilder(b => b.UseSetting("AllowedHosts", "*").UseSetting("Proxy:Trusted", "true"));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/system/health");
        if (forwardedProto is not null) request.Headers.Add("X-Forwarded-Proto", forwardedProto);

        var response = await api.CreateClient(new() { BaseAddress = new Uri(address) }).SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(insists ? [$"max-age={365 * 24 * 60 * 60}"] : [],
            response.Headers.TryGetValues("Strict-Transport-Security", out var values) ? values : []);
    }

    /// <summary>The one cookie that also has to work over plain HTTP, where a Secure one is refused.</summary>
    [Theory]
    [InlineData("https://localhost", true)]
    [InlineData("http://localhost", false)]
    public async Task The_CSRF_cookie_is_secure_wherever_the_page_is(string address, bool secure)
    {
        await using var api = Api();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/csrf-token");
        request.Headers.Add(TestAuth.Header, "owner");

        var response = await api.CreateClient(new() { BaseAddress = new Uri(address), HandleCookies = false }).SendAsync(request, Ct);

        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.Equal(secure, cookie.Split(';', StringSplitOptions.TrimEntries).Contains("secure", StringComparer.OrdinalIgnoreCase));
    }

    static void AssertHeaders(HttpResponseMessage response)
    {
        string Header(string name) => Assert.Single(response.Headers.GetValues(name));
        Assert.Equal(Csp, Header("Content-Security-Policy"));
        Assert.Equal("nosniff", Header("X-Content-Type-Options"));
        Assert.Equal("no-referrer", Header("Referrer-Policy"));
        Assert.Equal("DENY", Header("X-Frame-Options"));
        Assert.Contains("publickey-credentials-get=(self)", Header("Permissions-Policy"));
        Assert.Contains("publickey-credentials-create=(self)", Header("Permissions-Policy"));
        Assert.Contains("camera=()", Header("Permissions-Policy"));
        Assert.False(response.Headers.Contains("Strict-Transport-Security"), "no HSTS on this stack");
    }
}
