using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Slipway.Api;
using Slipway.Domain;
using Slipway.Naming;
using static Slipway.Integration.AuthFixture;
using static Slipway.Integration.Ceremony;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>
/// The recovery commands. Called through the app's own services, as
/// <c>docker compose run --rm api &lt;mode&gt;</c> calls them, and the process itself run once.
/// Audit counts are per-action deltas: the table is append-only and shared by the class.
/// </summary>
public class OwnerCommandsTests(AuthFixture db) : IClassFixture<AuthFixture>, IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await db.ResetOwnerAsync();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>A copied cookie is checked at every request: the effect of a command is immediate.</summary>
    WebApplicationFactory<Program> Api(string code) =>
        db.Api(code).WithWebHostBuilder(b => b.UseSetting("Auth:StampValidationInterval", "00:00:00"));

    Task<long> AuditCountAsync(string kind) => db.ScalarAsync<long>($"SELECT count(*) FROM audit_event WHERE kind = '{kind}'");

    async Task RunAsync(WebApplicationFactory<Program> api, string mode)
    {
        await using var scope = api.Services.CreateAsyncScope();
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<OwnerCommands>().RunAsync(mode, TextWriter.Null, Ct));
    }

    [Fact]
    public async Task Revoke_sessions_refuses_every_existing_cookie_and_is_audited()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var authenticator = new SoftAuthenticator(Origin);
        var enrolled = await EnrollAsync(Client(api), authenticator, code);
        var copied = enrolled.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(AppNames.Cookies.Deployed.Session + "=", StringComparison.Ordinal)).Split(';')[0];
        var audited = await AuditCountAsync("sessions_revoked");
        var (seen, from) = (await db.AuditIdsAsync(), DateTimeOffset.UtcNow);

        await RunAsync(api, OwnerCommands.RevokeSessions);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/session");
        request.Headers.Add("Cookie", copied);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client(api, cookies: false).SendAsync(request, Ct)).StatusCode);
        Assert.Equal(audited + 1, await AuditCountAsync("sessions_revoked"));
        AuditShape.HostCommand(await db.NewAuditEventAsync(seen), AuditEventKind.SessionsRevoked, "owner", from, DateTimeOffset.UtcNow);
        // The owner and the passkey are untouched: signing in again works.
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(Client(api), authenticator)).StatusCode);
    }

    [Fact]
    public async Task Reset_owner_reopens_enrollment_for_a_fresh_code_only()
    {
        // The command itself: enroll with A, reset, A is refused with nothing
        // created, B enrolls. Each step audited.
        var a = NewSetupCode();
        await using (var api = Api(a))
        {
            Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(Client(api), new SoftAuthenticator(Origin), a)).StatusCode);
            var audited = await AuditCountAsync("owner_reset");
            var (seen, from) = (await db.AuditIdsAsync(), DateTimeOffset.UtcNow);

            await RunAsync(api, OwnerCommands.ResetOwner);

            Assert.Equal(audited + 1, await AuditCountAsync("owner_reset"));
            AuditShape.HostCommand(await db.NewAuditEventAsync(seen), AuditEventKind.OwnerReset, "owner", from, DateTimeOffset.UtcNow);
            Assert.Equal((0L, 0L), (await db.ScalarAsync<long>("SELECT count(*) FROM identity_user"), await db.ScalarAsync<long>("SELECT count(*) FROM identity_user_passkey")));
            Assert.False((await Client(api).GetFromJsonAsync<AuthStateResponse>("/api/v1/auth/state", Ct))!.Enrolled);
            Assert.Equal(HttpStatusCode.Forbidden, (await EnrollAsync(Client(api), new SoftAuthenticator(Origin), a)).StatusCode);
            Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM identity_user"));
        }

        var b = NewSetupCode();
        await using var fresh = Api(b);
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(Client(fresh), new SoftAuthenticator(Origin), b)).StatusCode);
    }

    [Fact]
    public async Task Revoke_sessions_reaches_everybody_while_one_of_them_is_signing_in()
    {
        await using (var context = db.CreateSuperuserContext())
        {
            foreach (var name in new[] { "a", "b", "c" })
                context.Users.Add(new() { UserName = name, NormalizedUserName = name.ToUpperInvariant(), Role = UserRole.Member, SecurityStamp = "OLD" });
            await context.SaveChangesAsync(Ct);
        }
        var audited = await AuditCountAsync("sessions_revoked");
        await using var api = Api(NewSetupCode());

        // One row changes after the command has read it, and before the command can write it.
        await using var other = new Npgsql.NpgsqlConnection(db.SuperuserConnectionString);
        await other.OpenAsync(Ct);
        await using var tx = await other.BeginTransactionAsync(Ct);
        await using (var change = new Npgsql.NpgsqlCommand("UPDATE identity_user SET concurrency_stamp = 'changed' WHERE user_name = 'b'", other, tx))
            await change.ExecuteNonQueryAsync(Ct);
        var command = RunAsync(api, OwnerCommands.RevokeSessions);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        while (await db.ScalarAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock'") == 0)
            await Task.Delay(50, limit.Token);
        await tx.CommitAsync(Ct);
        await command;

        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM identity_user WHERE security_stamp = 'OLD'"));
        Assert.Equal(audited + 3, await AuditCountAsync("sessions_revoked"));
    }

    [Fact]
    public async Task Reset_owner_leaves_a_member_and_opens_enrollment_all_the_same()
    {
        var code = NewSetupCode();
        await using (var api = Api(code))
        {
            Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(Client(api), new SoftAuthenticator(Origin), code)).StatusCode);
            await using (var context = db.CreateSuperuserContext())
            {
                context.Users.Add(new() { UserName = "member", NormalizedUserName = "MEMBER", Role = UserRole.Member });
                await context.SaveChangesAsync(Ct);
            }
            await RunAsync(api, OwnerCommands.ResetOwner);
            Assert.False((await Client(api).GetFromJsonAsync<AuthStateResponse>("/api/v1/auth/state", Ct))!.Enrolled);
        }
        Assert.Equal("member", await db.ScalarAsync<string>("SELECT string_agg(user_name, ',') FROM identity_user"));

        var fresh = NewSetupCode();
        await using var again = Api(fresh);
        // The member's name is refused before the browser is asked for a passkey, whatever its case.
        var taken = await Client(again).PostAsJsonAsync("/api/v1/auth/enrollment/options", new { setupCode = fresh, userName = "Member" }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, taken.StatusCode);
        Assert.Contains(ProblemTitles.UserNameTaken, await taken.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(Client(again), new SoftAuthenticator(Origin), fresh)).StatusCode);
    }

    [Fact]
    public async Task With_no_owner_the_commands_do_nothing_and_say_so()
    {
        await using var api = Api(NewSetupCode());
        var before = (await AuditCountAsync("sessions_revoked"), await AuditCountAsync("owner_reset"));
        var output = new StringWriter();
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var commands = scope.ServiceProvider.GetRequiredService<OwnerCommands>();
            Assert.Equal(0, await commands.RunAsync(OwnerCommands.RevokeSessions, output, Ct));
            Assert.Equal(0, await commands.RunAsync(OwnerCommands.ResetOwner, output, Ct));
        }

        Assert.Contains("Nobody is enrolled", output.ToString());
        Assert.Contains("No owner is enrolled", output.ToString());
        Assert.Equal(before, (await AuditCountAsync("sessions_revoked"), await AuditCountAsync("owner_reset")));
    }

    [Fact]
    public async Task The_built_Api_runs_a_command_and_exits_without_serving()
    {
        // The process path: Program.cs dispatches on its one argument and returns before app.Run().
        var code = NewSetupCode();
        await using (var api = Api(code))
            Assert.Equal(HttpStatusCode.OK, (await EnrollAsync(Client(api), new SoftAuthenticator(Origin), code)).StatusCode);
        var audited = await AuditCountAsync("sessions_revoked");

        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Api.dll"));
        start.ArgumentList.Add(OwnerCommands.RevokeSessions);
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["ConnectionStrings__app"] = db.ApiConnectionString;
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(Ct);
        var stderr = process.StandardError.ReadToEndAsync(Ct);
        Assert.True(process.WaitForExit(TimeSpan.FromMinutes(1)), "the command did not exit: it must not start the web server");

        Assert.True(process.ExitCode == 0, await stderr);
        Assert.Contains("Every session is revoked", await stdout);
        Assert.Equal(audited + 1, await AuditCountAsync("sessions_revoked"));
    }
}
