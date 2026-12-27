using Npgsql;

namespace Slipway.Infrastructure;

/// <summary>
/// The database's own settings, re-asserted by the Migrator on every run, as
/// <see cref="DatabaseLogins"/> re-asserts the grants. A dump of one database does not carry them,
/// so without this a restore loses them silently.
/// </summary>
public static class DatabaseSettings
{
    /// <summary>
    /// The data layer is UTC by declaration, not because the image happens to default to it:
    /// current_date reads the session's zone. The database's name differs per environment and in tests, so it is read.
    /// </summary>
    public static async Task EnsureAsync(NpgsqlConnection superuser, CancellationToken ct = default)
    {
        await using var command = new NpgsqlCommand("""
            DO $$ BEGIN
                EXECUTE format('ALTER DATABASE %I SET timezone TO %L', current_database(), 'UTC');
            END $$;
            """, superuser);
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// The migrations the database records that the given list does not hold: a database from newer
    /// code. Empty for a database that does not exist yet.
    /// </summary>
    public static IReadOnlyList<string> Unknown(IEnumerable<string> applied, IEnumerable<string> known)
    {
        var knownSet = known.ToHashSet(StringComparer.Ordinal);
        return applied.Where(m => !knownSet.Contains(m)).ToList();
    }
}
