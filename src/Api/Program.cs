using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Slipway.Api;
using Slipway.Infrastructure;
using Slipway.Naming;

// WebApplication.CreateBuilder, deliberately: it is what registers host filtering from
// AllowedHosts. CreateSlimBuilder/CreateEmptyBuilder do not.
var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.LimitRequestSize();
// The request-start and -finish lines carry the full query string, and
// a secret pasted into a URL would be written down. Off below Warning whatever configuration
// says: a filter added here comes after configuration's and wins at the same category. Each
// request is still a span, whose url.query OpenTelemetry already redacts.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
builder.Services.AddProblemDetails();

// One clock, injected, so tests can pin it. The data layer's
// "now" is UTC: TimeProvider.GetUtcNow() is offset zero, which Npgsql requires for timestamptz.
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddSingleton<RefusalCounts>();
builder.Services.AddOpenApi(o => o.AddDocumentTransformer((doc, _, _) =>
{
    doc.Info.Title = $"{AppNames.Title} API";
    doc.Info.Description = AppApi.Description;
    return Task.CompletedTask;
}));

builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));

// The Api connects only as its own login, so with no connection string it
// refuses to start, rather than meeting the first request with a missing database. The build-time
// OpenAPI tool runs this entry point with no database at all, and is the one exception.
if (string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("app"))
    && System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name != "GetDocument.Insider")
    throw new InvalidOperationException("ConnectionStrings:app is not set. The Api connects as its own database login and will not start without one.");

builder.Services.AddDbContext<SlipwayDbContext>(options =>
    SlipwayDbContext.Configure(options, builder.Configuration.GetConnectionString("app")));
builder.EnrichNpgsqlDbContext<SlipwayDbContext>();
// Identity with passkeys, whose store is the same context.
builder.AddSlipwayAuthentication();
builder.Services.AddCsrfTokens();
SignInRateLimit.AddSignInRateLimit(builder.Services, builder.Configuration);
builder.Services.AddScoped<OwnerCommands>();
builder.Services.AddMail(builder.Configuration);
builder.Services.Configure<MailLimit.Settings>(builder.Configuration.GetSection("RateLimits:Mail"));
builder.Services.AddSingleton<MailLimit>();
builder.Services.AddWayBackIn(builder.Configuration);
builder.AddDemoGuests();

var app = builder.Build();

// `docker compose run --rm api revoke-sessions` (or reset-owner): run the command and exit, with no
// web server started.
if (OwnerCommands.ModeFrom(args) is { } mode)
{
    await using var scope = app.Services.CreateAsyncScope();
    return await scope.ServiceProvider.GetRequiredService<OwnerCommands>().RunAsync(mode, Console.Out);
}

if (MailTest.AddressFrom(args) is { } address)
    return await MailTest.RunAsync(address, app.Services.GetRequiredService<IMailer>(), Console.Out);

// Made now, or the time the counts began would be that of the first refusal.
app.Services.GetRequiredService<RefusalCounts>();

// The order matters, and each place is load-bearing:
// - The proxy's headers before all else, so everything after sees the visitor's address and scheme.
// - The security headers next, so every later response carries them, refusals and errors included.
// - The cross-site refusal before anything reads the request.
// - Static files BEFORE authentication: a fallback policy also covers a file served after
//   it, and the page would answer 401.
// - Authentication and authorization called explicitly. Otherwise WebApplication inserts them ahead
//   of every middleware here, and a 401 would leave without the headers.
// Host filtering wraps all of this: its 400 refuses before any of it runs, and carries no headers.
app.UseTrustedProxy();
app.UseSecurityHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCrossSiteWriteRefusal();
app.UseFileServer();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// Every route the browser calls lives under /api: the Vite dev proxy forwards that prefix
// only, and at publish this process also serves the web app.
app.MapSlipwayApi();

app.MapDefaultEndpoints();

app.Run();
return 0;

// For WebApplicationFactory in the tests.
public partial class Program;
