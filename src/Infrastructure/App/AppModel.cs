using Microsoft.EntityFrameworkCore;
using Slipway.Domain;

namespace Slipway.Infrastructure;

/// <summary>
/// The app's half of the context; SlipwayDbContext.cs is the platform's. A new feature adds its
/// entities here, a configuration beside this file, and its grants below. The platform's files do not change.
/// </summary>
public partial class SlipwayDbContext
{
    public DbSet<Event> Events => Set<Event>();
}

public static class AppGrants
{
    /// <summary>
    /// What the API's own database login may do with the app's tables, and no more. A missing grant
    /// fails the tests that run as that login; an extra one fails the catalog snapshot
    /// (tests/Integration/ExpectedPrivileges).
    /// </summary>
    public static readonly string[] Api =
    [
        "SELECT, INSERT, UPDATE ON event",
    ];
}
