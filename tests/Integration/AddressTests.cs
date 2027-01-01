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
    public bool IsOn { get; set; } = true;
    public MailOutcome Outcome { get; set; } = MailOutcome.Sent;
    public IReadOnlyList<MailMessage> Sent { get { lock (sent) return [.. sent]; } }

    public Task<MailOutcome> SendAsync(MailMessage message, CancellationToken ct = default)
    {
        if (Outcome == MailOutcome.Sent)
            lock (sent) sent.Add(message);
        return Task.FromResult(Outcome);
    }

    /// <summary>The secret in the latest link to this address, as its reader would have it.</summary>
    public string LinkTo(string address) =>
        Regex.Match(Sent.Last(m => m.To == address && m.Text.Contains('#')).Text, $"{Regex.Escape(Origin)}/#confirm-address=(\\S+)").Groups[1].Value;

    public string[] ToldOf(string what) => [.. Sent.Where(m => m.Text.Contains(what)).Select(m => m.To).Order()];
}

/// <summary>A person's own addresses, through the real passkey check and database. Only the mail server is pretended.</summary>
public class AddressTests(AuthFixture db) : IClassFixture<AuthFixture>, IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await db.ResetOwnerAsync();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>Lets every request look at the addresses, and holds each where it would write.</summary>
    const string HoldWrites = "LOCK TABLE person_address IN SHARE MODE";

    /// <summary>
    /// Until the first request has used its passkey answer and waits to write. A passkey counts its answers, and one
    /// that arrives before an earlier one would be refused for that.
    /// </summary>
    async Task OneWaitsAsync()
    {
        while (await db.ScalarAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock'") == 0)
            await Task.Delay(50, Ct);
    }

    readonly FakeMailer mail = new();

    /// <summary>Somebody with an account, at their own browser, with their passkey to hand.</summary>
    sealed class Person(HttpClient client, SoftAuthenticator passkey)
    {
        public HttpClient Client => client;
        public SoftAuthenticator Passkey => passkey;

        public async Task<HttpResponseMessage> PostAsync(string path, string body = "{}")
        {
            var token = (await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf-token", Ct))!.Token;
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = Json(body), Headers = { { "X-CSRF-TOKEN", token } } };
            return await client.SendAsync(request, Ct);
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

    WebApplicationFactory<Program> Api(string code, TimeProvider? clock = null, LogCapture? logs = null, params (string, string)[] settings) =>
        db.Api(code, clock).WithWebHostBuilder(b =>
        {
            // More than any test here sends, except the test of the limit.
            b.UseSetting("RateLimits:Mail:PerPersonAnHour", "1000").UseSetting("RateLimits:Mail:PerAddressADay", "1000");
            foreach (var (key, value) in settings) b.UseSetting(key, value);
            if (logs is not null)
                b.UseSetting("Logging:LogLevel:Default", "Trace").UseSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore", "Trace")
                 .ConfigureLogging(l => l.AddProvider(logs));
            b.ConfigureTestServices(s => s.AddSingleton<IMailer>(mail));
        });

    async Task<Person> EnrollAsync(WebApplicationFactory<Program> api, string code, string name = "owner")
    {
        var (client, passkey) = (Client(api), new SoftAuthenticator(Origin));
        Assert.Equal(HttpStatusCode.OK, (await Ceremony.EnrollAsync(client, passkey, code, name)).StatusCode);
        return new(client, passkey);
    }

    /// <summary>A member, made as an admin and then changed, because nobody can join yet. In an app of their own, whose setup code is fresh.</summary>
    async Task<(WebApplicationFactory<Program> Api, Person Person)> MemberAsync(string name)
    {
        var code = NewSetupCode();
        var api = Api(code);
        await db.ExecuteAsync("UPDATE identity_user SET role = 'member'"); // set-up is open only while there is no admin
        var person = await EnrollAsync(api, code, name);
        await db.ExecuteAsync("UPDATE identity_user SET role = 'member'");
        return (api, person);
    }

    static Task<HttpResponseMessage> ConfirmAsync(WebApplicationFactory<Program> api, string secret) =>
        Client(api).PostAsJsonAsync("/api/v1/addresses/confirm", new { secret }, Ct);

    async Task<Guid> AddConfirmedAsync(WebApplicationFactory<Program> api, Person person, string address)
    {
        Assert.Equal(HttpStatusCode.OK, (await person.AddAsync(address)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(api, mail.LinkTo(address))).StatusCode);
        return await person.IdAsync(address);
    }

    static async Task RefusedAsync(HttpStatusCode status, string title, HttpResponseMessage response)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(title, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("title").GetString());
    }

    Task<long> AddressesStoredAsync() => db.ScalarAsync<long>("SELECT count(*) FROM person_address");

    [Fact]
    public async Task An_address_counts_only_after_its_link_is_used_and_the_link_works_once()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);

        Assert.Equal(HttpStatusCode.OK, (await person.AddAsync(" Somebody@Example.com ")).StatusCode);

        Assert.Equal("Somebody@Example.com", Assert.Single(mail.Sent).To);
        var added = Assert.Single(await person.ListAsync());
        Assert.Equal((false, false), (added.Confirmed, added.IsMain));
        // A copy of the database holds no link that works.
        var secret = mail.LinkTo("Somebody@Example.com");
        Assert.True(secret.Length >= 43, "the secret is short");
        Assert.DoesNotContain(secret, await db.ScalarAsync<string>("SELECT string_agg(a::text, ' ') FROM person_address a"));

        var (seen, from) = (await db.AuditIdsAsync(), DateTimeOffset.UtcNow);
        var confirmed = await ConfirmAsync(api, secret); // no session: the email may be read on another device
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.Equal(new AddressConfirmedResponse("owner", "Somebody@Example.com"), await confirmed.Content.ReadFromJsonAsync<AddressConfirmedResponse>(ApiJson, Ct));
        Assert.Equal((true, true), ((await person.ListAsync())[0].Confirmed, (await person.ListAsync())[0].IsMain)); // the first is the main one
        AuditShape.Ceremony(await db.NewAuditEventAsync(seen), AuditEventKind.AddressConfirmed, "owner", from, DateTimeOffset.UtcNow);

        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await ConfirmAsync(api, secret));
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await ConfirmAsync(api, "invented"));
    }

    [Fact]
    public async Task One_link_pressed_twice_at_the_same_moment_works_once()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);
        await person.AddAsync("somebody@example.com");
        var secret = mail.LinkTo("somebody@example.com");

        var answers = await db.TogetherAsync("SELECT 1 FROM identity_user FOR UPDATE", Enumerable.Repeat(() => ConfirmAsync(api, secret), 3));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest], answers.Select(a => a.StatusCode).Order());
    }

    [Fact]
    public async Task A_link_ends_after_an_hour_or_when_a_newer_one_is_sent()
    {
        var code = NewSetupCode();
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        await using var api = Api(code, clock);
        var person = await EnrollAsync(api, code);
        await person.AddAsync("somebody@example.com");
        var first = mail.LinkTo("somebody@example.com");

        Assert.Equal(HttpStatusCode.NoContent, (await person.PostAsync($"/api/v1/addresses/{await person.IdAsync("somebody@example.com")}/link")).StatusCode);
        var second = mail.LinkTo("somebody@example.com");
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await ConfirmAsync(api, first));

        clock.Now += TimeSpan.FromMinutes(60);
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await ConfirmAsync(api, second));
        // Adding it again is how somebody asks for a new one, too.
        Assert.Equal(HttpStatusCode.OK, (await person.AddAsync("somebody@example.com")).StatusCode);
        clock.Now += TimeSpan.FromMinutes(59);
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(api, mail.LinkTo("somebody@example.com"))).StatusCode);
    }

    [Fact]
    public async Task An_unconfirmed_address_gets_no_message_and_cannot_be_the_main_one()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);
        await AddConfirmedAsync(api, person, "first@example.com");
        await person.AddAsync("pending@example.com");

        await RefusedAsync(HttpStatusCode.Conflict, ProblemTitles.AddressNotConfirmed,
            await person.PostAsync($"/api/v1/addresses/{await person.IdAsync("pending@example.com")}/main"));
        var second = await AddConfirmedAsync(api, person, "second@example.com");
        Assert.Equal(HttpStatusCode.NoContent, (await person.RemoveAsync(second)).StatusCode);

        // Its own link, and nothing about the account.
        Assert.Single(mail.Sent, m => m.To == "pending@example.com");
        // Nor does it count as the one left over, when the last confirmed one is to go.
        await RefusedAsync(HttpStatusCode.Conflict, ProblemTitles.LastAddress, await person.RemoveAsync(await person.IdAsync("first@example.com")));
    }

    [Fact]
    public async Task Every_confirmed_address_is_told_when_one_is_added_or_removed()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);
        await AddConfirmedAsync(api, person, "first@example.com");
        var second = await AddConfirmedAsync(api, person, "second@example.com");
        Assert.Equal(["first@example.com"], mail.ToldOf("second@example.com was added"));
        await AddConfirmedAsync(api, person, "third@example.com");
        Assert.Equal(["first@example.com", "second@example.com"], mail.ToldOf("third@example.com was added"));

        var (seen, from) = (await db.AuditIdsAsync(), DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.NoContent, (await person.RemoveAsync(second)).StatusCode);

        // The removed one too: it may be the only one that a thief does not read.
        Assert.Equal(["first@example.com", "second@example.com", "third@example.com"], mail.ToldOf("second@example.com was removed"));
        AuditShape.Ceremony(await db.NewAuditEventAsync(seen), AuditEventKind.AddressRemoved, "owner", from, DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Adding_and_removing_need_this_persons_passkey_each_time()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);
        await AddConfirmedAsync(api, person, "first@example.com");
        var second = await AddConfirmedAsync(api, person, "second@example.com");
        var (otherApi, other) = await MemberAsync("other");
        await using var _ = otherApi;
        var sent = mail.Sent.Count;

        // A stolen session: nothing to answer with, an answer used before, and another person's good passkey.
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.NoCeremony, await person.PostAsync("/api/v1/addresses", """{"address":"thief@example.com"}"""));
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.NoCeremony, await person.PostAsync($"/api/v1/addresses/{second}/remove"));
        var spent = await person.PasskeyAnswerAsync();
        Assert.Equal(HttpStatusCode.OK, (await person.AddAsync("third@example.com", spent)).StatusCode);
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.NoCeremony, await person.AddAsync("thief@example.com", spent));
        await RefusedAsync(HttpStatusCode.Forbidden, ProblemTitles.PasskeyRefused,
            await person.AddAsync("thief@example.com", await person.PasskeyAnswerAsync(other.Passkey)));
        // The options of an ordinary sign-in name nobody, so the other person's passkey is a good answer to them.
        var anybodys = other.Passkey.Assert(await SignInOptionsAsync(person.Client));
        await RefusedAsync(HttpStatusCode.Forbidden, ProblemTitles.PasskeyRefused, await person.AddAsync("thief@example.com", anybodys));
        anybodys = other.Passkey.Assert(await SignInOptionsAsync(person.Client));
        await RefusedAsync(HttpStatusCode.Forbidden, ProblemTitles.PasskeyRefused, await person.RemoveAsync(second, anybodys));

        Assert.Equal(sent + 1, mail.Sent.Count); // the third address's link
        Assert.Equal(["first@example.com", "second@example.com", "third@example.com"], (await person.ListAsync()).Select(a => a.Address));
    }

    [Fact]
    public async Task The_last_confirmed_address_stays_also_when_two_are_removed_at_once()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);
        var first = await AddConfirmedAsync(api, person, "first@example.com");
        await RefusedAsync(HttpStatusCode.Conflict, ProblemTitles.LastAddress, await person.RemoveAsync(first));
        var second = await AddConfirmedAsync(api, person, "second@example.com");

        // Two browsers, each with a passkey answer of its own.
        var elsewhere = new Person(Client(api), person.Passkey);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(elsewhere.Client, person.Passkey)).StatusCode);
        var (one, two) = (await person.PasskeyAnswerAsync(), await elsewhere.PasskeyAnswerAsync());
        var answers = await db.TogetherAsync(HoldWrites, () => person.RemoveAsync(first, one), async () => { await OneWaitsAsync(); return await elsewhere.RemoveAsync(second, two); });

        Assert.Single(answers, a => a.StatusCode == HttpStatusCode.NoContent);
        var left = Assert.Single(await person.ListAsync());
        Assert.Equal((true, true), (left.Confirmed, left.IsMain)); // the main one went, or stayed: there is always one
    }

    [Fact]
    public async Task An_address_belongs_to_whoever_confirms_it_first_and_typing_it_reserves_nothing()
    {
        var (oneApi, one) = await MemberAsync("one");
        await using var _ = oneApi;
        var (twoApi, two) = await MemberAsync("two");
        await using var __ = twoApi;
        await one.AddAsync("shared@example.com");
        var ones = mail.LinkTo("shared@example.com");
        // The same answer as for an address nobody has, in another case too.
        Assert.Equal(HttpStatusCode.OK, (await two.AddAsync("Shared@Example.com")).StatusCode);
        var twos = mail.LinkTo("Shared@Example.com");

        // Both links pressed at the same moment.
        var answers = await db.TogetherAsync(HoldWrites, () => ConfirmAsync(oneApi, ones), () => ConfirmAsync(twoApi, twos));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], answers.Select(a => a.StatusCode).Order());
        Assert.Equal(1L, await db.ScalarAsync<long>("SELECT count(*) FROM person_address WHERE confirmed_at IS NOT NULL"));
        // Nobody is told by the app that an address is taken, but whoever reads its mail.
        var (threeApi, three) = await MemberAsync("three");
        await using var ___ = threeApi;
        Assert.Equal(HttpStatusCode.OK, (await three.AddAsync("shared@example.com")).StatusCode);
        await RefusedAsync(HttpStatusCode.Conflict, ProblemTitles.AddressTaken, await ConfirmAsync(threeApi, mail.LinkTo("shared@example.com")));
    }

    [Fact]
    public async Task Nobody_can_see_or_change_another_persons_addresses()
    {
        var (oneApi, one) = await MemberAsync("one");
        await using var _ = oneApi;
        var (twoApi, two) = await MemberAsync("two");
        await using var __ = twoApi;
        var confirmed = await AddConfirmedAsync(oneApi, one, "first@example.com");
        await AddConfirmedAsync(oneApi, one, "second@example.com");
        await one.AddAsync("pending@example.com");
        var pending = await one.IdAsync("pending@example.com");

        Assert.Empty(await two.ListAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await two.RemoveAsync(confirmed)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await two.PostAsync($"/api/v1/addresses/{confirmed}/main")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await two.PostAsync($"/api/v1/addresses/{pending}/link")).StatusCode);
        Assert.Equal(3, (await one.ListAsync()).Count);
    }

    [Fact]
    public async Task The_main_address_can_be_changed_and_passes_on_when_it_is_removed()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);
        await AddConfirmedAsync(api, person, "first@example.com");
        var second = await AddConfirmedAsync(api, person, "second@example.com");

        Assert.Equal(HttpStatusCode.NoContent, (await person.PostAsync($"/api/v1/addresses/{second}/main")).StatusCode);
        Assert.Equal("second@example.com", (await person.ListAsync()).Single(a => a.IsMain).Address);
        Assert.Equal(HttpStatusCode.NoContent, (await person.RemoveAsync(second)).StatusCode);
        Assert.Equal("first@example.com", (await person.ListAsync()).Single(a => a.IsMain).Address);
    }

    [Theory]
    [InlineData(MailOutcome.Failed, HttpStatusCode.ServiceUnavailable)]
    [InlineData(MailOutcome.Refused, HttpStatusCode.UnprocessableEntity)]
    public async Task When_the_email_is_not_sent_nothing_has_changed(MailOutcome outcome, HttpStatusCode expected)
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);
        await person.AddAsync("pending@example.com");
        var link = mail.LinkTo("pending@example.com");

        mail.Outcome = outcome;
        Assert.Equal(expected, (await person.AddAsync("new@example.com")).StatusCode);
        Assert.Equal(expected, (await person.PostAsync($"/api/v1/addresses/{await person.IdAsync("pending@example.com")}/link")).StatusCode);

        Assert.Equal(1L, await AddressesStoredAsync());
        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(api, link)).StatusCode); // the link already sent still works
    }

    [Fact]
    public async Task A_copy_that_sends_no_email_adds_no_address_and_says_so()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);
        mail.IsOn = false;

        Assert.False((await person.Client.GetFromJsonAsync<AddressesResponse>("/api/v1/addresses", ApiJson, Ct))!.EmailIsOn);
        await RefusedAsync(HttpStatusCode.Conflict, ProblemTitles.EmailIsOff, await person.AddAsync("somebody@example.com"));
        Assert.Equal(0L, await AddressesStoredAsync());
    }

    [Fact]
    public async Task Asking_again_and_again_does_not_flood_a_mailbox()
    {
        var code = NewSetupCode();
        await using var api = Api(code, settings: [("RateLimits:Mail:PerPersonAnHour", "5"), ("RateLimits:Mail:PerAddressADay", "3")]);
        var person = await EnrollAsync(api, code);

        // Removing it and adding it again is no way around.
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await person.AddAsync(i == 1 ? "STRANGER@example.com" : "stranger@example.com")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await person.RemoveAsync((await person.ListAsync()).Single().Id)).StatusCode);
        }
        await RefusedAsync(HttpStatusCode.TooManyRequests, ProblemTitles.TooManyEmails, await person.AddAsync("stranger@example.com"));
        // That one counted for the person too, so one more is left, whoever it is to.
        Assert.Equal(HttpStatusCode.OK, (await person.AddAsync("another@example.com")).StatusCode);
        await RefusedAsync(HttpStatusCode.TooManyRequests, ProblemTitles.TooManyEmails, await person.AddAsync("third@example.com"));
        Assert.Equal(4, mail.Sent.Count);
    }

    [Fact]
    public async Task One_person_has_only_so_many_addresses_also_when_they_are_added_at_once()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);
        for (var i = 1; i < PersonAddress.MostPerPerson; i++)
            Assert.Equal(HttpStatusCode.OK, (await person.AddAsync($"number{i}@example.com")).StatusCode);

        var elsewhere = new Person(Client(api), person.Passkey);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(elsewhere.Client, person.Passkey)).StatusCode);
        var (one, two) = (await person.PasskeyAnswerAsync(), await elsewhere.PasskeyAnswerAsync());
        await db.TogetherAsync(HoldWrites, () => person.AddAsync("last@example.com", one), async () => { await OneWaitsAsync(); return await elsewhere.AddAsync("too-many@example.com", two); });

        Assert.Equal(PersonAddress.MostPerPerson, (await person.ListAsync()).Count);
        await RefusedAsync(HttpStatusCode.Conflict, ProblemTitles.TooManyAddresses, await person.AddAsync("one-more@example.com"));
    }

    [Theory]
    [InlineData("nobody")]
    [InlineData("a@example.com, b@example.com")]
    [InlineData("a@example.com\r\nBcc: b@example.com")]
    public async Task What_is_not_one_address_is_refused_before_the_passkey_is_asked(string address)
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);

        var refused = await person.AddAsync(address, "{}");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Empty(mail.Sent);
    }

    [Fact]
    public async Task No_address_or_link_reaches_a_log()
    {
        var code = NewSetupCode();
        var logs = new LogCapture();
        await using var api = Api(code, logs: logs);
        var person = await EnrollAsync(api, code);
        await AddConfirmedAsync(api, person, "private.person@example.com");
        var secret = mail.LinkTo("private.person@example.com");
        await ConfirmAsync(api, secret); // refused, this time
        var second = await AddConfirmedAsync(api, person, "private.second@example.com");
        await person.RemoveAsync(second);
        // The database refuses this one, and its message would name the address.
        var (otherApi, other) = await MemberAsync("other");
        await using var _ = otherApi;
        await other.AddAsync("private.person@example.com");
        await RefusedAsync(HttpStatusCode.Conflict, ProblemTitles.AddressTaken, await ConfirmAsync(api, mail.LinkTo("private.person@example.com")));

        Assert.Contains(logs.Entries, e => e.Text.Contains("person_address", StringComparison.Ordinal)); // the capture saw the writes
        Assert.DoesNotContain(logs.Entries, e => e.Text.Contains("private.", StringComparison.OrdinalIgnoreCase) || e.Text.Contains(secret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Whoever_is_removed_takes_their_addresses_with_them()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        await AddConfirmedAsync(api, await EnrollAsync(api, code), "somebody@example.com");

        await using var scope = api.Services.CreateAsyncScope();
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<OwnerCommands>().RunAsync(OwnerCommands.ResetOwner, TextWriter.Null, Ct));

        Assert.Equal(0L, await AddressesStoredAsync());
    }
}
