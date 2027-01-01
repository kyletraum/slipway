using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace Slipway.E2E;

/// <summary>
/// The whole app model - Postgres, Migrator, Api, Vite - started by the test builder on a
/// throwaway database (no volume: AppModelTests), plus a headless Chromium.
/// </summary>
/// <remarks>
/// Every endpoint requires a session. The fixture enrolls the owner ONCE, with
/// a setup code it sets as the AppHost parameter, and keeps the signed-in browser state; each test's
/// context starts from it. The passkey itself is kept too, so a test can sign in
/// again with it. <see cref="NewOwnerFixture"/> skips enrollment, for the set-up view's own test.
/// </remarks>
public class AppFixture : IAsyncLifetime
{
    static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// One stack starts at a time. Every class has its own, and xunit starts the classes together:
    /// eight at once left Docker too slow to answer Aspire's health check, and ran eight
    /// `npm install`s in the one web/node_modules, which broke a stale one.
    /// Started stacks still run side by side.
    /// </summary>
    static readonly SemaphoreSlim Starting = new(1, 1);

    DistributedApplication? app;
    IPlaywright? playwright;
    readonly CancellationTokenSource stopping = new();
    readonly List<string> apiLog = [];
    string storageState = "";
    JsonElement credential;
    int nextSignCount;

    public IBrowser Browser { get; private set; } = null!;
    public Uri WebUrl { get; private set; } = null!;
    /// <summary>The API's own endpoint - what an attacking page would aim at directly.</summary>
    public Uri ApiUrl { get; private set; } = null!;

    /// <summary>The setup code this fixture's app runs with: 29 letters of the generator's alphabet.</summary>
    public string SetupCode { get; } = string.Concat(Enumerable.Range(0, 29).Select(_ => "abcdefghjkmnpqrstuvwxyz"[Random.Shared.Next(23)]));

    protected virtual bool EnrollOwner => true;

    /// <summary>Settings for the AppHost, as its command line takes them.</summary>
    protected virtual string[] AppHostArguments => [];

    public async ValueTask InitializeAsync()
    {
        await Starting.WaitAsync();
        try { await StartAsync(); }
        finally { Starting.Release(); }
    }

    async Task StartAsync()
    {
        using var timeout = new CancellationTokenSource(StartupTimeout);

        // Playwright's own browser, installed in-process: no PowerShell script needed
        // (Program.Main is public). A no-op once the browser is present.
        var installed = Microsoft.Playwright.Program.Main(["install", "chromium"]);
        if (installed != 0) throw new InvalidOperationException($"playwright install chromium exited {installed}");

        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>(AppHostArguments, timeout.Token);
        // Wait for a Docker that is slow to answer. The default gives up at the first check, and calls
        // it unhealthy, when the Integration project's containers are starting beside this.
        builder.Configuration["DcpPublisher:ContainerRuntimeInitializationTimeout"] = "00:02:00";
        builder.Configuration["Parameters:setup-code"] = SetupCode;
        // Set, so the AppHost's persist: true never writes a test's passwords into the
        // developer's user secrets.
        builder.Configuration["Parameters:api-db-password"] = Guid.NewGuid().ToString("N");
        builder.CreateResourceBuilder<Aspire.Hosting.Dotnet.DotnetProjectResource>("api")
            // A copied cookie is refused at its next request, not a minute later, so the expiry
            // tests need no clock. And the sign-in limiter is for people, not suites.
            .WithEnvironment("Auth__StampValidationInterval", "00:00:00")
            .WithEnvironment("RateLimits__SignIn__PermitLimit", "100000");
        app = await builder.BuildAsync(timeout.Token);
        await app.StartAsync(timeout.Token);
        await app.ResourceNotifications.WaitForResourceHealthyAsync("api", timeout.Token);
        await app.ResourceNotifications.WaitForResourceHealthyAsync("web", timeout.Token);
        WebUrl = app.GetEndpoint("web", "http");
        ApiUrl = app.GetEndpoint("api", "http");
        await WaitUntilServingAsync(WebUrl, timeout.Token);
        _ = FollowApiLogAsync(app.Services.GetRequiredService<ResourceLoggerService>(),
            app.Services.GetRequiredService<DistributedApplicationModel>().Resources.Single(r => r.Name == "api"));

        playwright = await Playwright.CreateAsync();
        Browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
        // Every class starts its own whole stack, in parallel, so under a full run a passkey ceremony
        // or a first load can outlast Playwright's 5-second default. An assertion still fails; it waits longer before it does.
        Assertions.SetDefaultExpectTimeout(15_000);
        if (EnrollOwner) await EnrollAsync();
    }

    /// <summary>The owner's enrollment, by the API directly from the app's own page.</summary>
    async Task EnrollAsync()
    {
        var context = await Browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var authenticator = await VirtualAuthenticator.AttachAsync(context, page);
        await page.GotoAsync(WebUrl.ToString());
        await page.EvaluateAsync("""
            async (setupCode) => {
              const post = async (url, body) => {
                const r = await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
                if (!r.ok) throw new Error(url + ' ' + r.status + ' ' + await r.text());
                return r.json();
              };
              const options = await post('/api/v1/auth/enrollment/options', { setupCode, userName: 'owner' });
              const credential = await navigator.credentials.create({ publicKey: PublicKeyCredential.parseCreationOptionsFromJSON(options) });
              await post('/api/v1/auth/enrollment', { setupCode, credential: credential.toJSON() });
            }
            """, SetupCode);
        storageState = await context.StorageStateAsync();
        credential = await authenticator.CredentialAsync();
        nextSignCount = credential.GetProperty("signCount").GetInt32();
        await context.CloseAsync();
    }

    /// <summary>
    /// The API's console, line by line, as Aspire captures it. Tests read from here what a
    /// browser test cannot see: which layer refused a request, and whether the session cookie arrived.
    /// </summary>
    async Task FollowApiLogAsync(ResourceLoggerService logs, IResource api)
    {
        try
        {
            // By the resource, not its name: a project's resource id can carry a replica suffix, and
            // WatchAsync("api") then follows nothing: the log was empty while the lines existed.
            await foreach (var batch in logs.WatchAsync(api).WithCancellation(stopping.Token))
                lock (apiLog) apiLog.AddRange(batch.Select(l => l.Content));
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>How many API log lines have been seen so far: a mark to read from.</summary>
    public int ApiLogMark { get { lock (apiLog) return apiLog.Count; } }

    /// <summary>
    /// The refusal lines written since <paramref name="mark"/> that match, waiting up to ten seconds for
    /// at least <paramref name="atLeast"/>: the log reaches the test a little after the response does.
    /// </summary>
    public async Task<List<string>> RefusalsSinceAsync(int mark, Func<string, bool> match, int atLeast)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            List<string> found;
            lock (apiLog) found = apiLog.Skip(mark).Where(l => l.Contains("Refused by ", StringComparison.Ordinal) && match(l)).ToList();
            if (found.Count >= atLeast || DateTime.UtcNow > deadline) return found;
            await Task.Delay(200);
        }
    }

    /// <summary>A browser context already signed in as the owner.</summary>
    public Task<IBrowserContext> NewSignedInContextAsync(BrowserNewContextOptions? options = null)
    {
        options ??= new();
        options.BaseURL ??= WebUrl.ToString();
        options.StorageState = storageState;
        return Browser.NewContextAsync(options);
    }

    /// <summary>
    /// Gives this page's authenticator the owner's passkey. Each copy starts its counter above the last
    /// copy's, or two copies would present the same count and the second would be refused as a clone.
    /// </summary>
    public async Task<VirtualAuthenticator> OwnersPasskeyAsync(IBrowserContext context, IPage page, bool presence = true)
    {
        var authenticator = await VirtualAuthenticator.AttachAsync(context, page, presence);
        await authenticator.AddAsync(credential, Interlocked.Add(ref nextSignCount, 1000));
        return authenticator;
    }

    /// <summary>
    /// The API, called from a signed-in page with the page's own cookie and a CSRF token: a bare
    /// HttpClient has neither.
    /// </summary>
    public async Task<SignedInApi> ApiAsync()
    {
        var context = await NewSignedInContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/");
        return new SignedInApi(context, page);
    }

    /// <summary>
    /// The logins holding connections to the app's database, read as the superuser
    /// through the database resource's own connection string, which only the Migrator now receives.
    /// </summary>
    public async Task<List<string>> LoginsConnectedAsync()
    {
        await using var connection = new Npgsql.NpgsqlConnection(await app!.GetConnectionStringAsync("app"));
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand("""
            SELECT DISTINCT usename::text FROM pg_stat_activity
             WHERE datname = current_database() AND backend_type = 'client backend' AND pid <> pg_backend_pid()
            """, connection);
        var logins = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            logins.Add(reader.GetString(0));
        return logins;
    }

    /// <summary>The link in the newest email to this address, as the local mailbox shows it.</summary>
    public async Task<string> LinkToAsync(string address)
    {
        using var http = new HttpClient { BaseAddress = MailboxUrl };
        var found = await http.GetFromJsonAsync<JsonElement>($"/api/v1/search?query=to:{address}", TestContext.Current.CancellationToken);
        var id = found.GetProperty("messages")[0].GetProperty("ID").GetString();
        var message = await http.GetFromJsonAsync<JsonElement>($"/api/v1/message/{id}", TestContext.Current.CancellationToken);
        return Regex.Match(message.GetProperty("Text").GetString()!, @"http\S+#[a-z-]+=\S+").Value;
    }

    /// <summary>The settings for email that the running API was given.</summary>
    public async Task<Dictionary<string, string>> MailSettingsAsync()
    {
        var api = (IResourceWithEnvironment)app!.Services.GetRequiredService<DistributedApplicationModel>().Resources.Single(r => r.Name == "api");
#pragma warning disable CS0618 // its replacement needs the services of a resource that is starting
        var all = await api.GetEnvironmentVariableValuesAsync(DistributedApplicationOperation.Run);
#pragma warning restore CS0618
        return all.Where(v => v.Key.StartsWith("Email__", StringComparison.Ordinal)).ToDictionary();
    }

    /// <summary>The page that shows what the local mailbox has received.</summary>
    public Uri MailboxUrl => app!.GetEndpoint("mailbox", "http");

    /// <summary>
    /// "Healthy" is not "serving" for the web resource: it has no health check, so Aspire reports it
    /// healthy once the Vite process runs, before the dev server listens. A test that navigated in
    /// that gap got net::ERR_EMPTY_RESPONSE.
    /// </summary>
    static async Task WaitUntilServingAsync(Uri url, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        while (true)
        {
            try
            {
                using var response = await http.GetAsync(url, ct);
                if (response.IsSuccessStatusCode) return;
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }
            await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stopping.CancelAsync();
        if (Browser is not null) await Browser.DisposeAsync();
        playwright?.Dispose();
        if (app is not null) await app.DisposeAsync();
    }
}

/// <summary>The same app model with no owner yet: for the set-up view.</summary>
public sealed class NewOwnerFixture : AppFixture
{
    protected override bool EnrollOwner => false;
}

/// <summary>fetch, from a signed-in page of the app. Every unsafe call fetches a CSRF token first.</summary>
public sealed class SignedInApi(IBrowserContext context, IPage page) : IAsyncDisposable
{
    public async Task<(int Status, JsonElement Body)> SendAsync(string method, string path, string? contentType = null, string? body = null)
    {
        var json = await page.EvaluateAsync<string>("""
            async ({ method, path, contentType, body }) => {
              const headers = {};
              if (contentType) headers['Content-Type'] = contentType;
              if (method !== 'GET') headers['X-CSRF-TOKEN'] = (await (await fetch('/api/v1/auth/csrf-token')).json()).token;
              const r = await fetch(path, { method, headers, body: body ?? undefined });
              const text = await r.text();
              return JSON.stringify({ status: r.status, body: text ? JSON.parse(text) : null });
            }
            """, new { method, path, contentType, body });
        var result = JsonDocument.Parse(json).RootElement;
        return (result.GetProperty("status").GetInt32(), result.GetProperty("body").Clone());
    }

    public async Task<JsonElement> PostJsonAsync(string path, object body) => Ok(await SendAsync("POST", path, "application/json", JsonSerializer.Serialize(body)), path);
    public async Task<JsonElement> PostAsync(string path, string contentType, string body) => Ok(await SendAsync("POST", path, contentType, body), path);
    public async Task<JsonElement> GetJsonAsync(string path) => Ok(await SendAsync("GET", path), path);

    static JsonElement Ok((int Status, JsonElement Body) result, string path) =>
        result.Status is >= 200 and < 300 ? result.Body : throw new InvalidOperationException($"{path}: HTTP {result.Status} {result.Body}");

    public async ValueTask DisposeAsync() => await context.CloseAsync();
}
