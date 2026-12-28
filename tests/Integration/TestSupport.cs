using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Slipway.Domain;

namespace Slipway.Integration;

/// <summary>A clock that says what it is told, so a time written down is the test's, not the machine's.</summary>
sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

static class TestSupport
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Reads what the API writes: its enums are camelCase names.</summary>
    public static readonly JsonSerializerOptions ApiJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>A request body the events endpoints accept.</summary>
    public const string EventJson = """{"title":"Invented picnic","startsAt":"2027-06-05T14:00:00Z","location":"The park"}""";

    /// <summary>An event already there, for a test that edits one. Invented.</summary>
    public static async Task<Guid> NewEventAsync(PostgresFixture pg, string title = "Invented picnic")
    {
        await using var db = pg.CreateSuperuserContext();
        var row = new Event { Id = Guid.CreateVersion7(), Title = title, StartsAt = new(2027, 6, 5, 14, 0, 0, TimeSpan.Zero) };
        db.Events.Add(row);
        await db.SaveChangesAsync(Ct);
        return row.Id;
    }
}

/// <summary>A WebApplicationFactory on the fixture's database, in Production, as a container runs, with a signed-in client.</summary>
public abstract class ApiTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    protected PostgresFixture Pg { get; } = pg;
    WebApplicationFactory<Program> factory = null!;
    protected HttpClient Client { get; private set; } = null!;

    public ValueTask InitializeAsync()
    {
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            b.UseEnvironment("Production").UseSetting("ConnectionStrings:app", Pg.ApiConnectionString).WithTestAuth());
        Client = factory.CreateSignedInClient();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await factory.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    protected static async Task<JsonElement> JsonAsync(HttpResponseMessage r) =>
        JsonDocument.Parse(await r.Content.ReadAsStringAsync(TestSupport.Ct)).RootElement;
}
