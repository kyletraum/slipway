using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>
/// The server's "now" is the injected clock's, in UTC, not the machine's or the database's. Showing it
/// in the viewer's zone is the page's half (TimeZoneTests in the E2E).
/// </summary>
public class ClockTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task What_the_app_writes_down_is_stamped_at_the_pinned_moment_in_UTC()
    {
        var pinned = DateTimeOffset.Parse("2026-11-02T05:30:00Z"); // 23:30 on 1 November in Chicago
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b
            .UseEnvironment("Production")
            .UseSetting("ConnectionStrings:app", pg.ApiConnectionString)
            .ConfigureTestServices(s => s.AddSingleton<TimeProvider>(new FixedClock(pinned)))
            .WithTestAuth());
        using var client = factory.CreateSignedInClient();

        var response = await client.PostAsync("/api/v1/events", Ceremony.Json(EventJson), Ct);
        var updated = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("updatedAt").GetDateTimeOffset();

        Assert.Equal((pinned, TimeSpan.Zero), (updated, updated.Offset));
    }
}
