using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Slipway.Infrastructure;

/// <summary>
/// Lets `dotnet ef migrations add` build the model without starting the app. Adding a
/// migration never connects, so the connection string is a placeholder; commands that
/// do connect (`database update`) take `--connection`.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<SlipwayDbContext>
{
    public SlipwayDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<SlipwayDbContext>();
        SlipwayDbContext.Configure(options, "Host=design-time-only");
        return new SlipwayDbContext(options.Options);
    }
}
