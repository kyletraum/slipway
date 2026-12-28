using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Slipway.Api;
using Slipway.Domain;
using Slipway.Infrastructure;
using static Slipway.Integration.AuthFixture;
using static Slipway.Integration.Ceremony;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>Which role may call which endpoint, by REQUEST over every endpoint the app has.</summary>
public class EndpointRolesTests
{
    const string Everyone = "Visitor Member Admin", AdminOnly = "Admin";

    /// <summary>Every endpoint that needs a session, by name or route, and the roles it answers. Exact on purpose.</summary>
    static readonly Dictionary<string, string> Expected = new()
    {
        ["GetCsrfToken"] = Everyone,
        ["SignOut"] = Everyone,
        ["GetSession"] = Everyone,
        ["ListActivity"] = AdminOnly,
        ["ListEvents"] = Everyone,
        ["CreateEvent"] = Everyone,
        ["UpdateEvent"] = Everyone,
        ["/openapi/{documentName}.json"] = AdminOnly, // names no role, so the fallback decides
    };

    [Fact]
    public async Task Each_endpoint_answers_the_roles_on_the_list_and_refuses_the_rest()
    {
        await using var api = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b
            .UseEnvironment("Development") // where every endpoint is mapped
            .UseSetting("ConnectionStrings:app", "Host=localhost;Port=1;Timeout=2")
            .UseSetting("Aspire:Npgsql:EntityFrameworkCore:PostgreSQL:DisableRetry", "true")
            .WithTestAuth());
        var client = api.CreateClient();
        var endpoints = api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is null)
            .Select(e => (Key: e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName ?? e.RoutePattern.RawText!,
                Path: "/" + e.RoutePattern.RawText!.Trim('/').Replace("{id:guid}", Guid.NewGuid().ToString()).Replace("{documentName}", "v1"),
                Method: e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods[0] ?? "GET"))
            .Where(e => e.Key is not ("/health" or "/alive")) // open in Development: AllowListTests holds them
            .ToList();
        Assert.Equal(Expected.Keys.Order(), endpoints.Select(e => e.Key).Order());

        foreach (var (key, path, method) in endpoints)
        {
            var answered = new List<string>();
            foreach (var role in new[] { "Visitor", "Member", "Admin", "Nobody" })
            {
                using var request = new HttpRequestMessage(new(method), path);
                if (method != "GET") request.Content = new StringContent(EventJson, Encoding.UTF8, "application/json");
                request.Headers.Add(TestAuth.Header, "somebody");
                request.Headers.Add(TestAuth.RoleHeader, role);
                var response = await client.SendAsync(request, Ct);
                // The CSRF filter's 403 comes after the role was accepted.
                if (response.StatusCode != HttpStatusCode.Forbidden || await IsCsrfAsync(response))
                    answered.Add(role);
            }
            Assert.True(Expected[key] == string.Join(' ', answered), $"{key} answered: {string.Join(' ', answered)}");
        }
    }

    static async Task<bool> IsCsrfAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        return body.Length > 0 && JsonDocument.Parse(body).RootElement.TryGetProperty("title", out var title) && title.GetString() == ProblemTitles.CsrfTokenRefused;
    }
}

/// <summary>Roles through the real sign-in: the cookie, the database and the upgrade.</summary>
public class RolesTests(AuthFixture db) : IClassFixture<AuthFixture>, IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await db.ResetOwnerAsync();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>The stamp is checked at every request, so a changed role shows at once.</summary>
    WebApplicationFactory<Program> Api(string code) =>
        db.Api(code).WithWebHostBuilder(b => b.UseSetting("Auth:StampValidationInterval", "00:00:00"));

    internal static async Task<UserRole> RoleAsync(HttpClient client)
    {
        var json = await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/session", Ct);
        return Enum.Parse<UserRole>(json.GetProperty("role").GetString()!, ignoreCase: true);
    }

    internal static async Task<HttpStatusCode> StatusAsync(HttpClient client, string path) => (await client.GetAsync(path, Ct)).StatusCode;

    [Fact]
    public async Task Whoever_enrolls_is_the_admin_and_a_changed_role_reaches_an_open_session()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var client = Client(api);
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(client, new SoftAuthenticator(Origin), code)).StatusCode);
        Assert.Equal(UserRole.Admin, await RoleAsync(client));
        var activity = await client.GetFromJsonAsync<JsonElement>("/api/v1/activity", Ct);
        Assert.Equal(("enrollment", "owner"), (activity[0].GetProperty("kind").GetString(), activity[0].GetProperty("actor").GetString()));

        await db.ExecuteAsync("UPDATE identity_user SET role = 'member'");
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(client, "/api/v1/activity"));
        Assert.Equal(UserRole.Member, await RoleAsync(client));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, "/api/v1/events"));
        // A visitor belongs to a demo only, and this is not one: DemoTests has what they may do there.
        await db.ExecuteAsync("UPDATE identity_user SET role = 'visitor'");
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(client, "/api/v1/events"));
    }

    /// <summary>A session opened before the upgrade carries no role. It gets one, without signing in again.</summary>
    [Fact]
    public async Task A_session_from_before_roles_keeps_working()
    {
        var code = NewSetupCode();
        await using var before = Api(code).WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddScoped<IUserClaimsPrincipalFactory<SlipwayUser>, UserClaimsPrincipalFactory<SlipwayUser>>()));
        var enrolled = await EnrollAsync(Client(before), new SoftAuthenticator(Origin), code);
        var cookie = enrolled.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(Naming.AppNames.Cookies.Deployed.Session + "=", StringComparison.Ordinal)).Split(';')[0];

        async Task<HttpStatusCode> WithCookieAsync(WebApplicationFactory<Program> api)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/activity");
            request.Headers.Add("Cookie", cookie);
            return (await Client(api, cookies: false).SendAsync(request, Ct)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.Forbidden, await WithCookieAsync(before)); // the cookie really has no role
        await using var after = db.Api(code); // the interval as shipped: at the first request, not a minute later
        Assert.Equal(HttpStatusCode.OK, await WithCookieAsync(after));
    }
}

/// <summary>Its own database, because it takes the schema back a version.</summary>
public class RolesUpgradeTests(AuthFixture db) : IClassFixture<AuthFixture>
{
    /// <summary>The database as the version before roles left it, with an owner in it, then upgraded.</summary>
    [Fact]
    public async Task An_owner_from_before_roles_is_the_admin_with_the_same_passkey()
    {
        var code = NewSetupCode();
        var authenticator = new SoftAuthenticator(Origin);
        await using (var before = db.Api(code))
            Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(Client(before), authenticator, code)).StatusCode);

        await using (var context = db.CreateSuperuserContext())
        {
            var earlier = context.Database.GetMigrations().TakeWhile(m => !m.EndsWith("_Roles", StringComparison.Ordinal)).Last();
            await context.GetService<IMigrator>().MigrateAsync(earlier, Ct);
            Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM information_schema.columns WHERE table_name = 'identity_user' AND column_name = 'role'"));
            await context.Database.MigrateAsync(Ct);
        }

        // The upgraded API is a new process. A new pool stands in for that: the old one remembers the
        // dropped type by its number.
        await using var api = db.Api(code).WithWebHostBuilder(b => b.UseSetting("ConnectionStrings:app",
            new Npgsql.NpgsqlConnectionStringBuilder(db.ApiConnectionString) { ApplicationName = "upgraded" }.ConnectionString));
        var client = Client(api);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(client, authenticator)).StatusCode);
        Assert.Equal(UserRole.Admin, await RolesTests.RoleAsync(client));
        Assert.Equal(HttpStatusCode.OK, await RolesTests.StatusAsync(client, "/api/v1/activity"));

        // Not back again once somebody is not an admin: coming forward would make them one.
        await using var later = db.CreateSuperuserContext();
        later.Users.Add(new() { UserName = "member", NormalizedUserName = "MEMBER", Role = UserRole.Member });
        await later.SaveChangesAsync(Ct);
        var migrations = later.Database.GetMigrations().ToList();
        var refused = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => later.GetService<IMigrator>()
            .MigrateAsync(migrations[migrations.FindIndex(m => m.EndsWith("_Roles", StringComparison.Ordinal)) - 1], Ct));
        Assert.Contains("Some users are not admins", refused.MessageText);
        Assert.Equal("member", await db.ScalarAsync<string>("SELECT role::text FROM identity_user WHERE user_name = 'member'"));
    }
}
