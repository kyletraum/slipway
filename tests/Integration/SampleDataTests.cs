using Slipway.Infrastructure;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>
/// The built Migrator, run as each environment runs it, on a database that already holds an owner, an
/// audit entry and an event a person wrote.
/// </summary>
public class SampleDataTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    const string Mine = "Written by a person";

    public async ValueTask InitializeAsync()
    {
        await pg.ExecuteAsync("DELETE FROM event; DELETE FROM identity_user;");
        await using var db = pg.CreateSuperuserContext();
        db.Users.Add(new() { UserName = "owner", NormalizedUserName = "OWNER", Role = Domain.UserRole.Admin });
        db.AuditEvents.Add(new() { Kind = Domain.AuditEventKind.Enrollment, Actor = "owner", Environment = "Test" });
        db.Events.Add(new() { Title = Mine, StartsAt = DateTimeOffset.UnixEpoch });
        await db.SaveChangesAsync(Ct);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>Null is the published stack, which names no environment. The last is a misspelled Demo.</summary>
    [Theory]
    [InlineData("Production", "seed")]
    [InlineData("Production", "reset")]
    [InlineData(null, "seed")]
    [InlineData(null, "reset")]
    [InlineData("Demmo", "reset")]
    public async Task Only_a_named_environment_may_hold_sample_data(string? environment, string request)
    {
        // Empty for a seed, or "there is data already" would hide a missing refusal.
        if (request == "seed")
            await pg.ExecuteAsync("DELETE FROM event");
        var before = await CountAsync("event");

        var run = await RunAsync(environment, request);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("Only Development and Demo may hold sample data", run.Output);
        Assert.DoesNotContain("Database reachable", run.Output); // refused before it looked
        Assert.Equal(before, await CountAsync("event"));
    }

    /// <summary>A name that is not one of the three gets no sample data either, and no complaint.</summary>
    [Theory]
    [InlineData("Production")]
    [InlineData(null)]
    [InlineData("Demmo")]
    [InlineData("Development")]
    public async Task Without_being_asked_only_a_demo_is_seeded(string? environment)
    {
        await pg.ExecuteAsync("DELETE FROM event");
        await SucceedsAsync(environment, null);
        Assert.Equal(0, await CountAsync("event"));
    }

    [Fact]
    public async Task A_demo_is_seeded_once_and_a_restart_keeps_what_visitors_changed()
    {
        await pg.ExecuteAsync("DELETE FROM event");
        await SucceedsAsync(SampleData.Demo, null);
        var seeded = await CountAsync("event");
        Assert.True(seeded > 0);
        Assert.True(await CountAsync("event WHERE starts_at < now()") > 0);
        Assert.True(await CountAsync("event WHERE starts_at > now()") > 0);

        await pg.ExecuteAsync("UPDATE event SET title = 'Changed by a visitor'");
        await SucceedsAsync(SampleData.Demo, null);

        Assert.Equal(seeded, await CountAsync("event"));
        Assert.Equal(seeded, await CountAsync("event WHERE title = 'Changed by a visitor'"));
    }

    [Fact]
    public async Task Seeding_leaves_a_persons_own_events_alone()
    {
        await SucceedsAsync("Development", "seed");
        Assert.Equal(1, await CountAsync("event"));
        Assert.Equal(1, await CountAsync($"event WHERE title = '{Mine}'"));
    }

    [Theory]
    [InlineData("Development")]
    [InlineData(SampleData.Demo)]
    public async Task A_reset_replaces_the_apps_data_and_keeps_the_owner_and_the_audit_log(string environment)
    {
        var audited = await CountAsync("audit_event"); // append-only, so it grows from test to test
        await SucceedsAsync(environment, "reset");
        var seeded = await CountAsync("event");
        Assert.True(seeded > 0);
        Assert.Equal(0, await CountAsync($"event WHERE title = '{Mine}'"));

        await SucceedsAsync(environment, "reset"); // again: replaced, not added to
        Assert.Equal(seeded, await CountAsync("event"));
        Assert.Equal(1, await CountAsync("identity_user"));
        Assert.Equal(audited, await CountAsync("audit_event"));
    }

    [Fact]
    public async Task A_misspelled_request_is_refused()
    {
        var run = await RunAsync("Development", "rest");
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("It takes seed, reset or none", run.Output);
        Assert.Equal(1, await CountAsync("event"));
    }

    Task<(int ExitCode, string Output)> RunAsync(string? environment, string? request) =>
        MigratorProcessTests.RunAsync(pg.SuperuserConnectionString, pg.ApiPassword, environment, request);

    async Task SucceedsAsync(string? environment, string? request)
    {
        var run = await RunAsync(environment, request);
        Assert.True(run.ExitCode == 0, run.Output);
    }

    Task<long> CountAsync(string from) => pg.ScalarAsync<long>($"SELECT count(*) FROM {from}")!;
}
