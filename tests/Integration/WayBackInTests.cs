using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Slipway.Api;
using Slipway.Domain;
using static Slipway.Integration.AuthFixture;
using static Slipway.Integration.Ceremony;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>Getting back in by email, for somebody who has lost every passkey.</summary>
public class WayBackInTests(AuthFixture db) : AccountTests(db), IClassFixture<AuthFixture>
{
    static Task<HttpResponseMessage> AskAsync(WebApplicationFactory<Program> api, string address) =>
        Client(api).PostAsJsonAsync("/api/v1/auth/way-back-in/link", new { address }, Ct);

    int LinksTo(string address) => mail.Sent.Count(m => m.To == address && m.Text.Contains("#way-back-in="));

    /// <summary>Asks, and waits until the link is sent and saved.</summary>
    async Task<string> LinkAsync(WebApplicationFactory<Program> api, string address)
    {
        var before = LinksTo(address);
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(api, address)).StatusCode);
        await UntilAsync($"a link to {address} is sent and saved", async () => LinksTo(address) > before
            && await Db.ScalarAsync<long>($"SELECT count(*) FROM person_address WHERE link_sha256 = '{EmailedLink.Hash(mail.LinkTo(address))}'") > 0);
        return mail.LinkTo(address);
    }

    /// <summary>
    /// Everything asked before this has been dealt with: the queue is in order, and this address, which nobody else
    /// uses, gets its link last.
    /// </summary>
    async Task SettledAsync(WebApplicationFactory<Program> api, string marker) => await LinkAsync(api, marker);

    static Task<HttpResponseMessage> OptionsAsync(HttpClient client, string secret) =>
        client.PostAsJsonAsync("/api/v1/auth/way-back-in/options", new { secret }, Ct);

    static Task<HttpResponseMessage> FinishAsync(HttpClient client, string secret, string credential) =>
        client.PostAsync("/api/v1/auth/way-back-in", Json($$"""{"secret":"{{secret}}","credential":{{credential}}}"""), Ct);

    static async Task<HttpResponseMessage> UseAsync(HttpClient client, string secret, SoftAuthenticator made)
    {
        var options = await OptionsAsync(client, secret);
        return options.IsSuccessStatusCode ? await FinishAsync(client, secret, made.Register(await options.Content.ReadAsStringAsync(Ct))) : options;
    }

    [Fact]
    public async Task Somebody_who_lost_every_passkey_gets_back_in_and_every_session_ends()
    {
        var code = NewSetupCode();
        await using var api = Api(code, settings: [("Auth:StampValidationInterval", "00:00:00")]);
        var person = await EnrollAsync(api, code);
        await AddConfirmedAsync(api, person, "First@example.com");
        await AddConfirmedAsync(api, person, "second@example.com");
        var other = await LinkAsync(api, "second@example.com");
        var secret = await LinkAsync(api, "First@example.com");
        Assert.DoesNotContain(secret, await Db.ScalarAsync<string>("SELECT string_agg(a::text, ' ') FROM person_address a"));
        var (seen, from) = (await Db.AuditIdsAsync(), DateTimeOffset.UtcNow);
        var (laptop, made) = (Client(api), new SoftAuthenticator(Origin));

        // Looking at the link changes nothing.
        Assert.Equal(HttpStatusCode.OK, (await OptionsAsync(Client(api), secret)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await person.Client.GetAsync("/api/v1/auth/session", Ct)).StatusCode);
        var back = await UseAsync(laptop, secret, made);

        Assert.Equal(new SessionResponse("owner", UserRole.Admin), await back.Content.ReadFromJsonAsync<SessionResponse>(ApiJson, Ct));
        AuditShape.Ceremony(await Db.NewAuditEventAsync(seen), AuditEventKind.WayBackUsed, "owner", from, DateTimeOffset.UtcNow);
        Assert.Equal(["First@example.com", "second@example.com"], mail.ToldOf("used an emailed link to get back in to your account"));
        Assert.Equal(HttpStatusCode.OK, (await laptop.GetAsync("/api/v1/auth/session", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await person.Client.GetAsync("/api/v1/auth/session", Ct)).StatusCode);
        // The new one signs in, and so does the old one until its owner removes it.
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(Client(api), made)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(Client(api), person.Passkey)).StatusCode);
        // It worked once, and so did the one in the other mailbox, which nobody used.
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await OptionsAsync(Client(api), secret));
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await OptionsAsync(Client(api), other));
    }

    [Fact]
    public async Task The_answer_is_the_same_and_looks_nothing_up_whether_or_not_the_address_is_known()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);
        await AddConfirmedAsync(api, person, "known@example.com");
        await AddConfirmedAsync(api, person, "marker@example.com");
        await person.AddAsync("pending@example.com");
        var before = mail.Sent.Count;

        // While the database answers nobody, both answers still come: neither waits for a lookup.
        var bodies = new List<string>();
        await using (var connection = new Npgsql.NpgsqlConnection(Db.SuperuserConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await new Npgsql.NpgsqlCommand("LOCK TABLE person_address, identity_user IN ACCESS EXCLUSIVE MODE", connection, tx).ExecuteNonQueryAsync(Ct);
            foreach (var address in new[] { "known@example.com", "unknown@example.com", "pending@example.com" })
            {
                var answer = await AskAsync(api, address).WaitAsync(TimeSpan.FromSeconds(5), Ct);
                bodies.Add($"{(int)answer.StatusCode} {string.Join(',', answer.Headers.Select(h => h.Key))} {await answer.Content.ReadAsStringAsync(Ct)}");
            }
        }
        Assert.Single(bodies.Distinct());

        await SettledAsync(api, "marker@example.com");
        // Only the known one got anything, beside the marker.
        Assert.Equal(["known@example.com", "marker@example.com"], mail.Sent.Skip(before).Select(m => m.To));
    }

    [Fact]
    public async Task Each_kind_of_link_does_only_its_own_work()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);
        await AddConfirmedAsync(api, person, "first@example.com");
        await person.AddAsync("pending@example.com");

        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await OptionsAsync(Client(api), mail.LinkTo("pending@example.com")));
        var secret = await LinkAsync(api, "first@example.com");
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await ConfirmAsync(api, secret));
        Assert.Equal(HttpStatusCode.OK, (await UseAsync(Client(api), secret, new(Origin))).StatusCode); // and it was not used up
    }

    [Fact]
    public async Task A_link_ends_after_an_hour_or_when_a_newer_one_is_sent()
    {
        var code = NewSetupCode();
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        await using var api = Api(code, clock);
        await AddConfirmedAsync(api, await EnrollAsync(api, code), "first@example.com");
        var first = await LinkAsync(api, "first@example.com");
        var second = await LinkAsync(api, "first@example.com");

        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await OptionsAsync(Client(api), first));
        var client = Client(api);
        var options = await (await OptionsAsync(client, second)).EnsureSuccessStatusCode().Content.ReadAsStringAsync(Ct);
        clock.Now += TimeSpan.FromMinutes(60);
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await FinishAsync(client, second, new SoftAuthenticator(Origin).Register(options)));
        Assert.Equal(1L, await Db.ScalarAsync<long>("SELECT count(*) FROM identity_user_passkey"));
    }

    [Fact]
    public async Task One_link_used_by_two_people_at_the_same_moment_works_for_one()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        await AddConfirmedAsync(api, await EnrollAsync(api, code), "first@example.com");
        var secret = await LinkAsync(api, "first@example.com");
        var ready = new List<Func<Task<HttpResponseMessage>>>();
        for (var i = 0; i < 2; i++)
        {
            var client = Client(api);
            var credential = new SoftAuthenticator(Origin).Register(await (await OptionsAsync(client, secret)).Content.ReadAsStringAsync(Ct));
            ready.Add(() => FinishAsync(client, secret, credential));
        }

        var answers = await Db.TogetherAsync("SELECT 1 FROM identity_user FOR UPDATE", ready);

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest], answers.Select(a => a.StatusCode).Order());
        Assert.Equal(2L, await Db.ScalarAsync<long>("SELECT count(*) FROM identity_user_passkey"));
    }

    [Fact]
    public async Task A_link_makes_no_passkey_for_anybody_but_its_own_person()
    {
        var (oneApi, one) = await MemberAsync("one");
        await using var _ = oneApi;
        var (twoApi, two) = await MemberAsync("two");
        await using var __ = twoApi;
        await AddConfirmedAsync(oneApi, one, "one@example.com");
        await AddConfirmedAsync(twoApi, two, "two@example.com");
        var (ones, twos) = (await LinkAsync(oneApi, "one@example.com"), await LinkAsync(twoApi, "two@example.com"));
        var client = Client(oneApi);

        // The challenge for one, finished with the link of the other.
        var options = await (await OptionsAsync(client, ones)).Content.ReadAsStringAsync(Ct);
        await RefusedAsync(HttpStatusCode.Forbidden, ProblemTitles.PasskeyRefused, await FinishAsync(client, twos, new SoftAuthenticator(Origin).Register(options)));
        // And no challenge at all.
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.NoCeremony, await FinishAsync(Client(oneApi), ones, "{}"));

        Assert.Equal(2L, await Db.ScalarAsync<long>("SELECT count(*) FROM identity_user_passkey"));
    }

    [Fact]
    public async Task A_stranger_who_keeps_asking_neither_floods_a_mailbox_nor_locks_its_owner_out()
    {
        var code = NewSetupCode();
        // The other emails have a limit of one a day, which this must not use up or be stopped by.
        await using var api = Api(code, settings: [("RateLimits:Mail:PerAddressADay", "1")]);
        var person = await EnrollAsync(api, code);
        await AddConfirmedAsync(api, person, "first@example.com");
        await AddConfirmedAsync(api, person, "marker@example.com");

        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(api, i % 2 == 0 ? "first@example.com" : "FIRST@example.com")).StatusCode);
        await SettledAsync(api, "marker@example.com");

        Assert.Equal(3, LinksTo("first@example.com"));
        Assert.Equal(HttpStatusCode.OK, (await UseAsync(Client(api), mail.LinkTo("first@example.com"), new(Origin))).StatusCode);
    }

    [Fact]
    public async Task Every_other_admin_is_told_when_an_admin_gets_back_in_and_no_member_is()
    {
        var (memberApi, member) = await MemberAsync("member");
        await using var _ = memberApi;
        await AddConfirmedAsync(memberApi, member, "member@example.com");
        var (secondApi, second) = await MemberAsync("second");
        await using var __ = secondApi;
        await AddConfirmedAsync(secondApi, second, "second@example.com");
        var (firstApi, first) = await MemberAsync("first");
        await using var ___ = firstApi;
        await AddConfirmedAsync(firstApi, first, "first@example.com");
        const string Told = "first, who is an admin";

        await UseAsync(Client(firstApi), await LinkAsync(firstApi, "first@example.com"), new(Origin));
        Assert.Empty(mail.ToldOf(Told)); // a member, so far

        await Db.ExecuteAsync("UPDATE identity_user SET role = 'admin' WHERE user_name IN ('first', 'second')");
        Assert.Equal(HttpStatusCode.OK, (await UseAsync(Client(firstApi), await LinkAsync(firstApi, "first@example.com"), new(Origin))).StatusCode);
        Assert.Equal(["second@example.com"], mail.ToldOf(Told));
    }

    [Fact]
    public async Task An_app_can_keep_its_admins_from_getting_back_in_by_email()
    {
        var code = NewSetupCode();
        await using var api = Api(code, settings: [("WayBackIn:Admins", "false")]);
        var person = await EnrollAsync(api, code);
        await AddConfirmedAsync(api, person, "first@example.com");
        // A member still can, and a link stops working when its person becomes an admin.
        await Db.ExecuteAsync("UPDATE identity_user SET role = 'member'");
        var secret = await LinkAsync(api, "first@example.com");
        var client = Client(api);
        var options = await (await OptionsAsync(client, secret)).EnsureSuccessStatusCode().Content.ReadAsStringAsync(Ct);
        await Db.ExecuteAsync("UPDATE identity_user SET role = 'admin'");
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await OptionsAsync(Client(api), secret));
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await FinishAsync(client, secret, new SoftAuthenticator(Origin).Register(options)));

        // Asking gets the same answer, and no email.
        var (memberApi, member) = (api, await EnrollSecondAsync(api));
        await AddConfirmedAsync(memberApi, member, "marker@example.com");
        var before = LinksTo("first@example.com");
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(api, "first@example.com")).StatusCode);
        await SettledAsync(api, "marker@example.com");
        Assert.Equal(before, LinksTo("first@example.com"));
    }

    /// <summary>A member beside the admin, in the same app.</summary>
    async Task<Person> EnrollSecondAsync(WebApplicationFactory<Program> _)
    {
        var (api, person) = await MemberAsync("marker");
        await using var __ = api;
        await Db.ExecuteAsync("UPDATE identity_user SET role = 'admin' WHERE user_name = 'owner'");
        var here = new Person(Client(_), person.Passkey);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(here.Client, person.Passkey)).StatusCode);
        return here;
    }

    [Fact]
    public async Task When_the_email_is_not_sent_the_link_before_it_still_works()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);
        await AddConfirmedAsync(api, person, "first@example.com");
        await AddConfirmedAsync(api, person, "marker@example.com");
        var secret = await LinkAsync(api, "first@example.com");

        mail.Outcome = MailOutcome.Failed;
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(api, "first@example.com")).StatusCode);
        await UntilAsync("the email is tried", () => Task.FromResult(mail.Tried > mail.Sent.Count));
        mail.Outcome = MailOutcome.Sent;
        await SettledAsync(api, "marker@example.com");

        Assert.Equal(HttpStatusCode.OK, (await UseAsync(Client(api), secret, new(Origin))).StatusCode);
    }

    [Fact]
    public async Task A_copy_that_sends_no_email_offers_no_way_back_in()
    {
        await using var api = Api(NewSetupCode());
        Assert.True((await Client(api).GetFromJsonAsync<AuthStateResponse>("/api/v1/auth/state", Ct))!.WayBackIn);
        mail.IsOn = false;

        Assert.False((await Client(api).GetFromJsonAsync<AuthStateResponse>("/api/v1/auth/state", Ct))!.WayBackIn);
        await RefusedAsync(HttpStatusCode.Conflict, ProblemTitles.EmailIsOff, await AskAsync(api, "somebody@example.com"));
    }

    [Fact]
    public async Task No_address_or_link_reaches_a_log()
    {
        var code = NewSetupCode();
        var logs = new LogCapture();
        await using var api = Api(code, logs: logs);
        await AddConfirmedAsync(api, await EnrollAsync(api, code), "private.person@example.com");
        await AskAsync(api, "private.stranger@example.com");
        var secret = await LinkAsync(api, "private.person@example.com");
        await UseAsync(Client(api), secret, new(Origin));
        await UseAsync(Client(api), secret, new(Origin)); // refused, this time
        // A database that fails in the middle, whose message could name what it was asked for.
        await Db.ExecuteAsync("ALTER TABLE person_address RENAME TO person_address_away");
        try
        {
            await AskAsync(api, "private.person@example.com");
            await UntilAsync("the failure is logged", () => Task.FromResult(
                logs.Entries.Any(e => e.Text.Contains("A way back in was not sent", StringComparison.Ordinal))));
        }
        finally { await Db.ExecuteAsync("ALTER TABLE person_address_away RENAME TO person_address"); }

        Assert.DoesNotContain(logs.Entries, e => e.Text.Contains("private.", StringComparison.OrdinalIgnoreCase) || e.Text.Contains(secret, StringComparison.Ordinal));
        await LinkAsync(api, "private.person@example.com"); // one failure does not stop the next
    }
}
