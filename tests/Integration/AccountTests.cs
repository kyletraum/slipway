using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Slipway.Api;
using Slipway.Domain;
using static Slipway.Integration.AuthFixture;
using static Slipway.Integration.Ceremony;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>Keeps what would be sent, and answers as it is told to.</summary>
sealed class FakeMailer : IMailer
{
    readonly List<MailMessage> sent = [];
    int tried;
    public int Tried => tried;
    public bool IsOn { get; set; } = true;
    public MailOutcome Outcome { get; set; } = MailOutcome.Sent;
    /// <summary>What happens, once, after the next email is taken and before the app hears of it.</summary>
    public Func<Task>? Meanwhile { get; set; }
    public IReadOnlyList<MailMessage> Sent { get { lock (sent) return [.. sent]; } }

    public async Task<MailOutcome> SendAsync(MailMessage message, CancellationToken ct = default)
    {
        Interlocked.Increment(ref tried);
        if (Outcome == MailOutcome.Sent)
            lock (sent) sent.Add(message);
        if (Meanwhile is { } happens)
        {
            Meanwhile = null;
            await happens();
            ct.ThrowIfCancellationRequested(); // as the real one does
        }
        return Outcome;
    }

    /// <summary>The secret in the latest link to this address, as its reader would have it.</summary>
    public string LinkTo(string address) =>
        Regex.Match(Sent.Last(m => m.To == address && m.Text.Contains('#')).Text, $"{Regex.Escape(Origin)}/#[a-z-]+=(\\S+)").Groups[1].Value;

    public string[] ToldOf(string what) => [.. Sent.Where(m => m.Text.Contains(what)).Select(m => m.To).Order()];
}

/// <summary>People with an account, through the real passkeys and database. Only the mail server is pretended.</summary>
public abstract class AccountTests(AuthFixture db) : IAsyncLifetime
{
    private protected AuthFixture Db => db;

    public async ValueTask InitializeAsync() => await Db.ResetOwnerAsync();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>
    /// Until the first request has used its passkey answer and waits to write. A passkey counts its answers, and one
    /// that arrives before an earlier one would be refused for that.
    /// </summary>
    private protected Task OneWaitsAsync() => UntilAsync("the first request waits for the lock",
        async () => await Db.ScalarAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock'") > 0);

    private protected static async Task UntilAsync(string what, Func<Task<bool>> happened)
    {
        for (var began = DateTime.UtcNow; !await happened(); await Task.Delay(50, Ct))
            Assert.True(DateTime.UtcNow - began < TimeSpan.FromSeconds(15), $"never happened: {what}");
    }

    private protected readonly FakeMailer mail = new();

    /// <summary>Somebody with an account, at their own browser, with their passkey to hand.</summary>
    private protected sealed class Person(HttpClient client, SoftAuthenticator passkey)
    {
        public HttpClient Client => client;
        public SoftAuthenticator Passkey => passkey;

        public async Task<HttpResponseMessage> PostAsync(string path, string body = "{}", CancellationToken? until = null)
        {
            var token = (await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf-token", Ct))!.Token;
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = Json(body), Headers = { { "X-CSRF-TOKEN", token } } };
            return await client.SendAsync(request, until ?? Ct);
        }

        public async Task<string> PasskeyAnswerAsync(SoftAuthenticator? other = null)
        {
            var options = await (await PostAsync("/api/v1/auth/passkey-check/options")).EnsureSuccessStatusCode().Content.ReadAsStringAsync(Ct);
            return (other ?? passkey).Assert(options);
        }

        public async Task<HttpResponseMessage> AddAsync(string address, string? credential = null) =>
            await PostAsync("/api/v1/addresses", $$"""{"address":{{JsonSerializer.Serialize(address)}},"credential":{{credential ?? await PasskeyAnswerAsync()}}}""");

        public async Task<HttpResponseMessage> RemoveAsync(Guid id, string? credential = null) =>
            await PostAsync($"/api/v1/addresses/{id}/remove", $$"""{"credential":{{credential ?? await PasskeyAnswerAsync()}}}""");

        public async Task<List<AddressResponse>> ListAsync() =>
            (await client.GetFromJsonAsync<AddressesResponse>("/api/v1/addresses", ApiJson, Ct))!.Addresses;

        public async Task<Guid> IdAsync(string address) => (await ListAsync()).Single(a => a.Address == address).Id;
    }

    private protected WebApplicationFactory<Program> Api(string code, TimeProvider? clock = null, LogCapture? logs = null, params (string, string)[] settings) =>
        Db.Api(code, clock).WithWebHostBuilder(b =>
        {
            // More than any test here sends, except the test of the limit.
            b.UseSetting("RateLimits:Mail:PerPersonAnHour", "1000").UseSetting("RateLimits:Mail:PerAddressADay", "1000");
            foreach (var (key, value) in settings) b.UseSetting(key, value);
            if (logs is not null)
                b.UseSetting("Logging:LogLevel:Default", "Trace").UseSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore", "Trace")
                 .ConfigureLogging(l => l.AddProvider(logs));
            b.ConfigureTestServices(s => s.AddSingleton<IMailer>(mail));
        });

    private protected async Task<Person> EnrollAsync(WebApplicationFactory<Program> api, string code, string name = "owner")
    {
        var (client, passkey) = (Client(api), new SoftAuthenticator(Origin));
        Assert.Equal(HttpStatusCode.OK, (await Ceremony.EnrollAsync(client, passkey, code, name)).StatusCode);
        return new(client, passkey);
    }

    /// <summary>A member, made as an admin and then changed, which is shorter than joining. In an app of their own, whose setup code is fresh.</summary>
    private protected async Task<(WebApplicationFactory<Program> Api, Person Person)> MemberAsync(string name)
    {
        var code = NewSetupCode();
        var api = Api(code);
        await Db.ExecuteAsync("UPDATE identity_user SET role = 'member'"); // set-up is open only while there is no admin
        var person = await EnrollAsync(api, code, name);
        await Db.ExecuteAsync("UPDATE identity_user SET role = 'member'");
        return (api, person);
    }

    private protected static Task<HttpResponseMessage> ConfirmAsync(WebApplicationFactory<Program> api, string secret) =>
        Client(api).PostAsJsonAsync("/api/v1/addresses/confirm", new { secret }, Ct);

    private protected async Task<Guid> AddConfirmedAsync(WebApplicationFactory<Program> api, Person person, string address)
    {
        Assert.Equal(HttpStatusCode.OK, (await person.AddAsync(address)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(api, mail.LinkTo(address))).StatusCode);
        return await person.IdAsync(address);
    }

    /// <summary>As one who confirmed this address at a demo.</summary>
    private protected Task AddGuestAsync(string address) => Db.ExecuteAsync($"""
        INSERT INTO identity_user (id, user_name, normalized_user_name, role, email_confirmed, phone_number_confirmed, two_factor_enabled, lockout_enabled, access_failed_count) VALUES ('a-guest', 'guest-1', 'GUEST-1', 'guest', false, false, false, false, 0);
        INSERT INTO person_address (id, user_id, address, normalized, created_at, confirmed_at, is_main)
        VALUES (gen_random_uuid(), 'a-guest', '{address}', '{address}', now(), now(), true);
        """);

    private protected Task<long> GuestsAsync() => Db.ScalarAsync<long>("SELECT count(*) FROM identity_user WHERE role = 'guest'");

    /// <summary>Sends this, and closes the page just as the mail server takes the email.</summary>
    private protected async Task LeaveWhileSendingAsync(Person person, string path, string body)
    {
        using var leaving = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        mail.Meanwhile = async () =>
        {
            await leaving.CancelAsync();
            await Task.Delay(200, Ct); // until the app has noticed
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => person.PostAsync(path, body, leaving.Token));
    }

    private protected static async Task RefusedAsync(HttpStatusCode status, string title, HttpResponseMessage response)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(title, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("title").GetString());
    }
}
