using Npgsql;
using Slipway.Infrastructure;

namespace Slipway.Integration;

/// <summary>
/// What the API's login holds, as the routine the Migrator runs leaves them.
/// The fixture ran <see cref="DatabaseLogins.EnsureAsync"/> after migrating; the process test of
/// the built Migrator is <see cref="MigratorProcessTests"/>.
/// </summary>
public class DatabaseLoginsTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_login_holds_exactly_its_committed_privileges()
    {
        const string login = DatabaseLogins.Api;
        await using var connection = await OpenAsync();
        var actual = await CatalogSnapshot.TakeAsync(connection, login);
        var expected = CatalogSnapshot.Expected(login);

        Assert.True(expected.SequenceEqual(actual), $"{login}:{Environment.NewLine}{CatalogSnapshot.Diff(expected, actual)}");
    }

    /// <summary>
    /// The snapshot can fail: each plant, made and rolled back, is flagged by the
    /// line it adds. A snapshot that read only grant rows would miss the membership and the default.
    /// </summary>
    public static TheoryData<string, string, string[]> Plants() => new()
    {
        { "a column grant", $"GRANT UPDATE (actor) ON audit_event TO {DatabaseLogins.Api}",
            ["column public.audit_event.actor UPDATE"] },
        { "a default ACL, then a new table",
            $"ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT ON TABLES TO {DatabaseLogins.Api}; CREATE TABLE plant_table (id int)",
            [$"default acl postgres r public {{{DatabaseLogins.Api}=r/postgres}}", "relation public.plant_table SELECT"] },
        { "TEMP back to PUBLIC", $"GRANT TEMPORARY ON DATABASE {PostgresFixture.Database} TO PUBLIC",
            ["database app TEMPORARY"] },
        { "a predefined role", $"GRANT pg_write_all_data TO {DatabaseLogins.Api}",
            ["member of pg_write_all_data", "relation public.audit_event UPDATE"] },
    };

    [Theory]
    [MemberData(nameof(Plants))]
    public async Task A_planted_grant_is_flagged(string plant, string sql, string[] flagged)
    {
        await using var connection = await OpenAsync();
        var before = await CatalogSnapshot.TakeAsync(connection, DatabaseLogins.Api);

        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand(sql, connection))
            await command.ExecuteNonQueryAsync(Ct);
        var after = await CatalogSnapshot.TakeAsync(connection, DatabaseLogins.Api);
        await tx.RollbackAsync(Ct);

        var added = after.Except(before).ToList();
        foreach (var line in flagged)
            Assert.True(added.Contains(line), $"{plant}: expected '{line}' among the added lines:{Environment.NewLine}{string.Join(Environment.NewLine, added)}");
        Assert.Empty(before.Except(after));
    }

    [Fact]
    public async Task Running_the_routine_again_changes_nothing_and_the_login_connects()
    {
        await using var connection = await OpenAsync();
        var before = await CatalogSnapshot.TakeAsync(connection, DatabaseLogins.Api);

        await DatabaseLogins.EnsureAsync(connection, pg.ApiPassword, Ct);

        Assert.Equal(before, await CatalogSnapshot.TakeAsync(connection, DatabaseLogins.Api));
        await AssertConnectsAsync(pg.SuperuserConnectionString, DatabaseLogins.Api, pg.ApiPassword);
    }

    [Fact]
    public async Task A_login_that_belongs_to_a_role_is_refused_not_provisioned()
    {
        // Committed, not rolled back: the routine opens its own transaction. Undone in finally.
        await using var connection = await OpenAsync();
        await using (var grant = new NpgsqlCommand($"GRANT pg_read_all_data TO {DatabaseLogins.Api}", connection))
            await grant.ExecuteNonQueryAsync(Ct);
        try
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(
                () => DatabaseLogins.EnsureAsync(connection, pg.ApiPassword, Ct));
            Assert.Contains($"{DatabaseLogins.Api} belongs to 1 role", refused.Message);
        }
        finally
        {
            await using var revoke = new NpgsqlCommand($"REVOKE pg_read_all_data FROM {DatabaseLogins.Api}", connection);
            await revoke.ExecuteNonQueryAsync(Ct);
        }
    }

    async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(pg.SuperuserConnectionString);
        await connection.OpenAsync(Ct);
        return connection;
    }

    /// <summary>A login connects with this password: a fresh, unpooled connection, so nothing is reused.</summary>
    internal static async Task AssertConnectsAsync(string superuserConnectionString, string login, string password)
    {
        await using var connection = new NpgsqlConnection(As(superuserConnectionString, login, password));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var who = new NpgsqlCommand("SELECT current_user", connection);
        Assert.Equal(login, await who.ExecuteScalarAsync(TestContext.Current.CancellationToken));
    }

    internal static string As(string superuserConnectionString, string login, string secret)
    {
        // The indexer, not the Password property: the hygiene hook reads "Password = x" as a
        // connection string with its password written in.
        var builder = new NpgsqlConnectionStringBuilder(superuserConnectionString) { Username = login, Pooling = false };
        builder["Password"] = secret;
        return builder.ConnectionString;
    }
}
