using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Slipway.Api;
using Slipway.Domain;
using static Slipway.Integration.AuthFixture;
using static Slipway.Integration.Ceremony;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>An admin invites an address, and whoever reads its mail joins as a member.</summary>
public class InvitationTests(AuthFixture db) : AccountTests(db), IClassFixture<AuthFixture>
{
    static async Task<HttpResponseMessage> InviteAsync(Person admin, string address, string? credential = null) =>
        await admin.PostAsync("/api/v1/invitations", $$"""{"address":{{JsonSerializer.Serialize(address)}},"credential":{{credential ?? await admin.PasskeyAnswerAsync()}}}""");

    async Task<string> LinkAsync(Person admin, string address)
    {
        Assert.Equal(HttpStatusCode.NoContent, (await InviteAsync(admin, address)).StatusCode);
        return mail.LinkTo(address);
    }

    static async Task<List<InvitationResponse>> ListAsync(Person admin) =>
        (await admin.Client.GetFromJsonAsync<InvitationsResponse>("/api/v1/invitations", ApiJson, Ct))!.Invitations;

    static Task<HttpResponseMessage> OptionsAsync(HttpClient client, string secret, string userName) =>
        client.PostAsJsonAsync("/api/v1/auth/join/options", new { secret, userName }, Ct);

    static Task<HttpResponseMessage> FinishAsync(HttpClient client, string secret, string credential) =>
        client.PostAsync("/api/v1/auth/join", Json($$"""{"secret":"{{secret}}","credential":{{credential}}}"""), Ct);

    /// <summary>The new passkey, ready to send.</summary>
    static async Task<string> MadeAsync(HttpClient client, string secret, string userName, SoftAuthenticator? passkey = null) =>
        (passkey ?? new(Origin)).Register(await (await OptionsAsync(client, secret, userName)).EnsureSuccessStatusCode().Content.ReadAsStringAsync(Ct));

    static async Task<HttpResponseMessage> JoinAsync(HttpClient client, string secret, string userName, SoftAuthenticator? passkey = null) =>
        await FinishAsync(client, secret, await MadeAsync(client, secret, userName, passkey));

    Task<long> PeopleAsync() => Db.ScalarAsync<long>("SELECT count(*) FROM identity_user");

    [Fact]
    public async Task Somebody_invited_joins_as_a_member_with_a_confirmed_address_and_the_link_works_once()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var admin = await EnrollAsync(api, code);
        var (seen, from) = (await Db.AuditIdsAsync(), DateTimeOffset.UtcNow);
        var secret = await LinkAsync(admin, "Guest@example.com");
        AuditShape.Ceremony(await Db.NewAuditEventAsync(seen), AuditEventKind.InvitationSent, "owner", from, DateTimeOffset.UtcNow);
        Assert.DoesNotContain(secret, await Db.ScalarAsync<string>("SELECT string_agg(i::text, ' ') FROM invitation i"));
        var waiting = Assert.Single(await ListAsync(admin));
        Assert.Equal(("Guest@example.com", "owner", true), (waiting.Address, waiting.InvitedBy, waiting.Works));

        // Looking at the link makes nobody an account.
        var (client, passkey) = (Client(api), new SoftAuthenticator(Origin));
        Assert.Equal(HttpStatusCode.OK, (await OptionsAsync(client, secret, "guest")).StatusCode);
        Assert.Equal(1, await PeopleAsync());

        seen = await Db.AuditIdsAsync();
        var joined = await JoinAsync(client, secret, "guest", passkey);
        Assert.Equal(new SessionResponse("guest", UserRole.Member), await joined.Content.ReadFromJsonAsync<SessionResponse>(ApiJson, Ct));
        AuditShape.Ceremony(await Db.NewAuditEventAsync(seen), AuditEventKind.Joined, "guest", from, DateTimeOffset.UtcNow);
        var theirs = Assert.Single(await new Person(client, passkey).ListAsync());
        Assert.Equal(("Guest@example.com", true, true), (theirs.Address, theirs.Confirmed, theirs.IsMain));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/invitations", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(Client(api), passkey)).StatusCode);

        Assert.Empty(await ListAsync(admin));
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await OptionsAsync(Client(api), secret, "another"));
        await RefusedAsync(HttpStatusCode.Conflict, ProblemTitles.AlreadyHere, await InviteAsync(admin, "guest@EXAMPLE.com"));
    }

    /// <summary>Somebody may look around a demo before they get an account at it.</summary>
    [Fact]
    public async Task A_demos_guest_can_be_invited_and_is_gone_once_they_join()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var admin = await EnrollAsync(api, code);
        await AddGuestAsync("guest@example.com");

        var secret = await LinkAsync(admin, "guest@example.com");
        Assert.True(Assert.Single(await ListAsync(admin)).Works);
        Assert.Equal(1L, await GuestsAsync());
        Assert.Equal(HttpStatusCode.OK, (await JoinAsync(Client(api), secret, "somebody")).StatusCode);
        Assert.Equal(0L, await GuestsAsync());
        Assert.Equal(2, await PeopleAsync());
    }

    [Fact]
    public async Task A_link_ends_after_seven_days_or_when_a_newer_one_is_sent()
    {
        var code = NewSetupCode();
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        await using var api = Api(code, clock);
        var admin = await EnrollAsync(api, code);
        var first = await LinkAsync(admin, "guest@example.com");
        var second = await LinkAsync(admin, "GUEST@example.com");
        Assert.Single(await ListAsync(admin));
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await OptionsAsync(Client(api), first, "guest"));

        clock.Now += TimeSpan.FromDays(7) - TimeSpan.FromMinutes(1);
        var client = Client(api);
        var made = await MadeAsync(client, second, "guest");
        clock.Now += TimeSpan.FromMinutes(1);
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await FinishAsync(client, second, made));
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await OptionsAsync(Client(api), second, "guest"));
        Assert.Equal(1, await PeopleAsync());
    }

    [Fact]
    public async Task An_invitation_ends_when_its_sender_is_no_longer_an_admin()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var admin = await EnrollAsync(api, code);
        var secret = await LinkAsync(admin, "guest@example.com");
        var client = Client(api);
        var made = await MadeAsync(client, secret, "guest");

        await Db.ExecuteAsync("UPDATE identity_user SET role = 'member'");
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await OptionsAsync(Client(api), secret, "guest"));
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await FinishAsync(client, secret, made));
        await Db.ExecuteAsync("DELETE FROM identity_user");
        Assert.Equal(0L, await Db.ScalarAsync<long>("SELECT count(*) FROM invitation"));
    }

    [Fact]
    public async Task One_link_used_by_two_people_at_the_same_moment_makes_one_account()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var secret = await LinkAsync(await EnrollAsync(api, code), "guest@example.com");
        var (one, two) = (Client(api), Client(api));
        var (first, second) = (await MadeAsync(one, secret, "one"), await MadeAsync(two, secret, "two"));

        var answers = await Task.WhenAll(FinishAsync(one, secret, first), FinishAsync(two, secret, second));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.BadRequest], answers.Select(a => a.StatusCode).Order());
        Assert.Equal(2, await PeopleAsync());
    }

    [Fact]
    public async Task A_name_taken_in_the_meantime_adds_nobody_and_leaves_the_link_working()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var admin = await EnrollAsync(api, code);
        var (one, two) = (await LinkAsync(admin, "one@example.com"), await LinkAsync(admin, "two@example.com"));
        await RefusedAsync(HttpStatusCode.UnprocessableEntity, ProblemTitles.UserNameTaken, await OptionsAsync(Client(api), one, "OWNER"));
        await RefusedAsync(HttpStatusCode.UnprocessableEntity, ProblemTitles.UserNameRefused, await OptionsAsync(Client(api), one, "a b"));
        var late = Client(api);
        var made = await MadeAsync(late, two, "guest");
        Assert.Equal(HttpStatusCode.OK, (await JoinAsync(Client(api), one, "guest")).StatusCode);
        await RefusedAsync(HttpStatusCode.UnprocessableEntity, ProblemTitles.UserNameTaken, await FinishAsync(late, two, made));
        Assert.Equal(2, await PeopleAsync());
        Assert.Equal(HttpStatusCode.OK, (await JoinAsync(late, two, "other")).StatusCode);
    }

    [Fact]
    public async Task An_invitation_ends_when_somebody_here_confirms_its_address()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var admin = await EnrollAsync(api, code);
        var (secret, other) = (await LinkAsync(admin, "Guest@example.com"), await LinkAsync(admin, "other@example.com"));
        var late = Client(api);
        var made = await MadeAsync(late, secret, "guest");

        await AddConfirmedAsync(api, admin, "guest@example.com");
        Assert.Equal("other@example.com", Assert.Single(await ListAsync(admin)).Address);
        // Refused before the browser makes a passkey, which would sign in to nothing.
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await OptionsAsync(Client(api), secret, "guest"));
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await FinishAsync(late, secret, made));
        Assert.Equal(1, await PeopleAsync());
        Assert.Equal(HttpStatusCode.OK, (await JoinAsync(Client(api), other, "other")).StatusCode);
    }

    [Fact]
    public async Task An_address_confirmed_while_its_invitation_is_sent_is_not_invited()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var admin = await EnrollAsync(api, code);
        await admin.AddAsync("guest@example.com");
        var confirm = mail.LinkTo("guest@example.com");
        mail.Meanwhile = async () => Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(api, confirm)).StatusCode);

        await RefusedAsync(HttpStatusCode.Conflict, ProblemTitles.AlreadyHere, await InviteAsync(admin, "guest@example.com"));
        Assert.Empty(await ListAsync(admin));
        // One saved at the very same moment is still no way in, and is shown as not working.
        var secret = await LinkAsync(admin, "late@example.com");
        await Db.ExecuteAsync("UPDATE invitation SET normalized = (SELECT normalized FROM person_address)");
        Assert.False(Assert.Single(await ListAsync(admin)).Works);
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await OptionsAsync(Client(api), secret, "guest"));
    }

    [Fact]
    public async Task An_invitation_that_was_sent_is_saved_even_if_the_admin_leaves_the_page()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var admin = await EnrollAsync(api, code);
        var first = await LinkAsync(admin, "guest@example.com");
        var seen = await Db.AuditIdsAsync();
        await LeaveWhileSendingAsync(admin, "/api/v1/invitations", $$"""{"address":"guest@example.com","credential":{{await admin.PasskeyAnswerAsync()}}}""");

        var second = mail.LinkTo("guest@example.com");
        Assert.NotEqual(first, second);
        await UntilAsync("the invitation is saved",
            async () => await Db.ScalarAsync<long>($"SELECT count(*) FROM invitation WHERE link_sha256 = '{EmailedLink.Hash(second)}'") == 1);
        await Db.NewAuditEventAsync(seen);
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await OptionsAsync(Client(api), first, "guest"));
        Assert.Equal(HttpStatusCode.OK, (await JoinAsync(Client(api), second, "guest")).StatusCode);
    }

    [Fact]
    public async Task Inviting_needs_an_admin_and_their_passkey_each_time()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var admin = await EnrollAsync(api, code);
        var answer = await admin.PasskeyAnswerAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await InviteAsync(admin, "guest@example.com", answer)).StatusCode);
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.NoCeremony, await InviteAsync(admin, "thief@example.com", answer));
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.NoCeremony, await InviteAsync(admin, "thief@example.com", "{}"));

        var (client, passkey) = (Client(api), new SoftAuthenticator(Origin));
        Assert.Equal(HttpStatusCode.OK, (await JoinAsync(client, mail.LinkTo("guest@example.com"), "guest", passkey)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await InviteAsync(new(client, passkey), "friend@example.com")).StatusCode);
        // A member's good passkey does not answer for the admin.
        var options = await (await admin.PostAsync("/api/v1/auth/passkey-check/options")).Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.Forbidden, (await InviteAsync(admin, "thief@example.com", passkey.Assert(options))).StatusCode);
        Assert.Single(mail.Sent);
    }

    [Fact]
    public async Task A_passkey_made_for_somebody_already_here_cannot_join()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var admin = await EnrollAsync(api, code);
        var secret = await LinkAsync(admin, "guest@example.com");
        var options = await admin.PostAsync("/api/v1/passkeys/options", $$"""{"name":"x","credential":{{await admin.PasskeyAnswerAsync()}}}""");
        var made = new SoftAuthenticator(Origin).Register(await options.EnsureSuccessStatusCode().Content.ReadAsStringAsync(Ct));

        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.PasskeyRefused, await FinishAsync(admin.Client, secret, made));
        Assert.Equal((1L, 1L), (await PeopleAsync(), await Db.ScalarAsync<long>("SELECT count(*) FROM identity_user_passkey")));
    }

    [Fact]
    public async Task Each_kind_of_link_does_only_its_own_work()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var admin = await EnrollAsync(api, code);
        var invitation = await LinkAsync(admin, "guest@example.com");
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await ConfirmAsync(api, invitation));
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused,
            await Client(api).PostAsJsonAsync("/api/v1/auth/way-back-in/options", new { secret = invitation }, Ct));
        await admin.AddAsync("mine@example.com");
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.LinkRefused, await OptionsAsync(Client(api), mail.LinkTo("mine@example.com"), "guest"));
    }

    [Fact]
    public async Task Without_email_nobody_is_invited_and_a_failed_email_leaves_the_last_link_working()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var admin = await EnrollAsync(api, code);
        var secret = await LinkAsync(admin, "guest@example.com");
        mail.Outcome = MailOutcome.Failed;
        await RefusedAsync(HttpStatusCode.ServiceUnavailable, ProblemTitles.EmailFailed, await InviteAsync(admin, "guest@example.com"));
        await RefusedAsync(HttpStatusCode.ServiceUnavailable, ProblemTitles.EmailFailed, await InviteAsync(admin, "other@example.com"));
        Assert.Single(await ListAsync(admin));
        mail.Outcome = MailOutcome.Refused;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await InviteAsync(admin, "other@example.com")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await InviteAsync(admin, "a@example.com, b@example.com")).StatusCode);
        mail.IsOn = false;
        await RefusedAsync(HttpStatusCode.Conflict, ProblemTitles.EmailIsOff, await InviteAsync(admin, "other@example.com"));
        Assert.Equal(HttpStatusCode.OK, (await JoinAsync(Client(api), secret, "guest")).StatusCode);
    }

    [Fact]
    public async Task An_admin_can_send_only_so_many()
    {
        var code = NewSetupCode();
        await using var api = Api(code, settings: [("RateLimits:Mail:PerPersonAnHour", "3"), ("RateLimits:Mail:PerAddressADay", "2")]);
        var admin = await EnrollAsync(api, code);
        await LinkAsync(admin, "guest@example.com");
        var second = await LinkAsync(admin, "guest@example.com");
        await RefusedAsync(HttpStatusCode.TooManyRequests, ProblemTitles.TooManyEmails, await InviteAsync(admin, "Guest@example.com"));
        await RefusedAsync(HttpStatusCode.TooManyRequests, ProblemTitles.TooManyEmails, await InviteAsync(admin, "other@example.com"));
        Assert.Equal(2, mail.Sent.Count);
        Assert.Equal(HttpStatusCode.OK, (await OptionsAsync(Client(api), second, "guest")).StatusCode);
    }

    [Fact]
    public async Task No_address_or_link_reaches_a_log()
    {
        var code = NewSetupCode();
        using var logs = new LogCapture();
        await using var api = Api(code, logs: logs);
        var secret = await LinkAsync(await EnrollAsync(api, code), "private.guest@example.com");
        Assert.Equal(HttpStatusCode.OK, (await JoinAsync(Client(api), secret, "guest")).StatusCode);
        Assert.Contains(logs.Entries, e => e.Text.Contains("INSERT INTO invitation", StringComparison.Ordinal)); // the capture saw the writes
        Assert.DoesNotContain(logs.Entries, e => e.Text.Contains("private.", StringComparison.OrdinalIgnoreCase) || e.Text.Contains(secret, StringComparison.Ordinal));
    }
}
