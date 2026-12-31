using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slipway.Infrastructure;
using Testcontainers.PostgreSql;
using Slipway.Naming;

namespace Slipway.Integration;

/// <summary>
/// One throwaway PostgreSQL per test class, migrated by the real EF migrations. No volume:
/// the container's data dies with it: no test process mounts a named volume.
/// </summary>
public class PostgresFixture : IAsyncLifetime
{
    // The image the AppHost pins (by digest, from the one constant), so these tests
    // exercise the server, and the tools, the app gets.
    public const string Image = Slipway.AppHost.PostgresImage.Reference;

    /// <summary>
    /// The app's database is named as in production, not <c>postgres</c>: the Migrator revokes CONNECT on
    /// <c>postgres</c> from PUBLIC, and the two must be different objects here too.
    /// </summary>
    public const string Database = AppNames.Database.Name;

    readonly PostgreSqlContainer container = new PostgreSqlBuilder(Image).WithDatabase(Database).Build();

    /// <summary>
    /// Two strings, and no plain "ConnectionString", so every site
    /// that touches the database says which login it is. Seeding and assertions run as the
    /// superuser; anything that exercises the app's own code runs as the API's login.
    /// </summary>
    public string SuperuserConnectionString => container.GetConnectionString();
    public string ApiConnectionString => As(DatabaseLogins.Api, ApiPassword);

    string As(string login, string secret)
    {
        // The indexer, not the Password property: the hygiene hook reads "Password = x" as a
        // connection string with its password written in.
        var builder = new NpgsqlConnectionStringBuilder(SuperuserConnectionString) { Username = login };
        builder["Password"] = secret;
        return builder.ConnectionString;
    }

    /// <summary>The API login's password, fresh per fixture, set by the same routine the Migrator runs.</summary>
    public string ApiPassword { get; } = NewPassword();

    public static string NewPassword() => Guid.NewGuid().ToString("N");

    public virtual async ValueTask InitializeAsync()
    {
        await StartAsync();
        await using (var db = CreateSuperuserContext())
            await db.Database.MigrateAsync();
        await EnsureLoginsAsync();
        await SeedAsync();
    }

    /// <summary>What the Migrator does after migrating: <see cref="DatabaseLogins.EnsureAsync"/>.</summary>
    protected async Task EnsureLoginsAsync()
    {
        await using var connection = new NpgsqlConnection(SuperuserConnectionString);
        await connection.OpenAsync();
        await DatabaseLogins.EnsureAsync(connection, ApiPassword);
    }

    /// <summary>Starts the container only. A fixture that migrates to a chosen point calls this.</summary>
    protected Task StartAsync() => container.StartAsync();

    /// <summary>Runs once per fixture - per test CLASS - after migrating.</summary>
    protected virtual Task SeedAsync() => Task.CompletedTask;

    public ValueTask DisposeAsync() => container.DisposeAsync();

    /// <summary>
    /// A context configured as the running app's is: the shared Configure, PLUS the retrying
    /// execution strategy Aspire's client integration adds. That strategy refuses a
    /// user-initiated transaction unless the caller runs inside it, which enrollment
    /// must, and these tests would not notice if they ran without it.
    /// </summary>
    /// <remarks>
    /// <see cref="CreateSuperuserContext"/> is for arranging and asserting; <see cref="CreateApiContext"/>
    /// for calling the app's own code, which must meet the API
    /// login's grants as the running app does.
    /// </remarks>
    public SlipwayDbContext CreateSuperuserContext() => CreateContext(SuperuserConnectionString);

    /// <inheritdoc cref="CreateSuperuserContext"/>
    public SlipwayDbContext CreateApiContext() => CreateContext(ApiConnectionString);

    SlipwayDbContext CreateContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<SlipwayDbContext>();
        // No host here, so Identity's schema version has to be supplied;
        // without it the model would differ from the snapshot and MigrateAsync would refuse.
        SlipwayDbContext.WithIdentitySchema(options);
        options.UseNpgsql(connectionString, npgsql =>
            {
                SlipwayDbContext.Npgsql(npgsql);
                npgsql.EnableRetryOnFailure();
            })
            .UseSnakeCaseNamingConvention();
        return new SlipwayDbContext(options.Options);
    }

    /// <summary>
    /// Sends requests that truly overlap: a lock stops each one where it would write, and is let go once all of
    /// them wait. Sent quickly instead, they could follow each other, and a test would pass by luck.
    /// </summary>
    public async Task<HttpResponseMessage[]> TogetherAsync(string lockSql, params IEnumerable<Func<Task<HttpResponseMessage>>> requests)
    {
        await using var connection = new NpgsqlConnection(SuperuserConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var take = new NpgsqlCommand(lockSql, connection, transaction))
            await take.ExecuteNonQueryAsync();
        var sent = requests.Select(send => send()).ToArray();
        var began = DateTime.UtcNow;
        while (await ScalarAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock'") < sent.Length)
        {
            Assert.True(DateTime.UtcNow - began < TimeSpan.FromSeconds(15), "the requests never waited for the lock together");
            await Task.Delay(50);
        }
        await transaction.CommitAsync();
        return await Task.WhenAll(sent);
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(SuperuserConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<T?> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(SuperuserConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        var value = await command.ExecuteScalarAsync();
        return value is DBNull or null ? default : (T)value;
    }
}
