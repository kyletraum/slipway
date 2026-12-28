using Microsoft.EntityFrameworkCore;

namespace Slipway.Infrastructure;

public enum SampleDataAction
{
    None,
    /// <summary>Add the sample data if the app holds none of its own yet.</summary>
    Seed,
    /// <summary>Delete the app's data, whoever wrote it, and add the sample data.</summary>
    Reset,
}

/// <summary>
/// Whether this environment may hold invented data, and the Migrator's step that adds it. The data
/// itself is the app's (<see cref="AppSampleData"/>).
/// </summary>
public static class SampleData
{
    /// <summary>The configuration key: "seed", "reset" or "none".</summary>
    public const string Setting = "SampleData";

    /// <summary>The environment of a public demo. The other two names are .NET's own.</summary>
    public const string Demo = "Demo";

    const string Development = "Development";

    /// <summary>
    /// What to do, or an exception where it is not allowed. The environments that may are named, so a
    /// missing or misspelled one is refused as production is. A demo is seeded without being asked:
    /// its database is new at every start.
    /// </summary>
    public static SampleDataAction Decide(string environment, string? setting)
    {
        var demo = string.Equals(environment, Demo, StringComparison.OrdinalIgnoreCase);
        var action = setting?.Trim().ToLowerInvariant() switch
        {
            null or "" => demo ? SampleDataAction.Seed : SampleDataAction.None,
            "none" => SampleDataAction.None,
            "seed" => SampleDataAction.Seed,
            "reset" => SampleDataAction.Reset,
            _ => throw new InvalidOperationException($"{Setting} is '{setting}'. It takes seed, reset or none."),
        };
        if (action != SampleDataAction.None && !demo && !string.Equals(environment, Development, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"{Setting} is '{setting}', and the environment is '{environment}'. Only {Development} and {Demo} may hold sample data. Nothing was changed.");
        return action;
    }

    /// <summary>Returns whether sample data was added. All of it is, or none.</summary>
    public static async Task<bool> ApplyAsync(SlipwayDbContext db, SampleDataAction action, DateTimeOffset now, CancellationToken ct = default)
    {
        if (action == SampleDataAction.None || (action == SampleDataAction.Seed && await AppSampleData.ExistsAsync(db, ct)))
            return false;

        // Inside the strategy, because the Migrator's context retries, and a retrying context refuses a
        // transaction begun outside it. Cleared first, so a second attempt does not add everything twice.
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (action == SampleDataAction.Reset)
                await AppSampleData.ClearAsync(db, ct);
            AppSampleData.Add(db, now);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        });
        return true;
    }
}
