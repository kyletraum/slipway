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

/// <summary>A person's own passkeys: added, named and removed.</summary>
public class PasskeyTests(AuthFixture db) : AccountTests(db), IClassFixture<AuthFixture>
{
    /// <summary>Lets every request look at the passkeys, and holds each where it would write the change.</summary>
    const string HoldWrites = "LOCK TABLE audit_event IN SHARE MODE";

    static async Task<string> AddOptionsAsync(Person person, string name, string? answer = null)
    {
        var options = await person.PostAsync("/api/v1/passkeys/options", $$"""{"name":{{JsonSerializer.Serialize(name)}},"credential":{{answer ?? await person.PasskeyAnswerAsync()}}}""");
        Assert.Equal(HttpStatusCode.OK, options.StatusCode);
        return await options.Content.ReadAsStringAsync(Ct);
    }

    static Task<HttpResponseMessage> FinishAsync(Person person, string name, string credential) =>
        person.PostAsync("/api/v1/passkeys", $$"""{"name":{{JsonSerializer.Serialize(name)}},"credential":{{credential}}}""");

    static async Task<SoftAuthenticator> AddPasskeyAsync(Person person, string name)
    {
        var made = new SoftAuthenticator(Origin);
        Assert.Equal(HttpStatusCode.NoContent, (await FinishAsync(person, name, made.Register(await AddOptionsAsync(person, name)))).StatusCode);
        return made;
    }

    static async Task<List<PasskeyResponse>> ListAsync(Person person) => (await person.Client.GetFromJsonAsync<List<PasskeyResponse>>("/api/v1/passkeys", ApiJson, Ct))!;

    static async Task<HttpResponseMessage> RemoveAsync(Person person, string id, string? answer = null) =>
        await person.PostAsync($"/api/v1/passkeys/{id}/remove", $$"""{"credential":{{answer ?? await person.PasskeyAnswerAsync()}}}""");

    [Fact]
    public async Task A_person_with_two_passkeys_signs_in_with_either_and_every_address_is_told()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);
        await AddConfirmedAsync(api, person, "first@example.com");
        await AddConfirmedAsync(api, person, "second@example.com");
        Assert.Null(Assert.Single(await ListAsync(person)).Name);
        var (seen, from) = (await Db.AuditIdsAsync(), DateTimeOffset.UtcNow);

        var laptop = await AddPasskeyAsync(person, " Work laptop ");

        AuditShape.Ceremony(await Db.NewAuditEventAsync(seen), AuditEventKind.PasskeyAdded, "owner", from, DateTimeOffset.UtcNow);
        Assert.Equal(["first@example.com", "second@example.com"], mail.ToldOf("\"Work laptop\" was added"));
        Assert.Equal([null, "Work laptop"], (await ListAsync(person)).Select(p => p.Name));
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(Client(api), person.Passkey)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(Client(api), laptop)).StatusCode);

        // Renamed, and the name outlives a sign-in, which writes to the same row.
        var id = (await ListAsync(person)).Single(p => p.Name is not null).Id;
        Assert.Equal(HttpStatusCode.NoContent, (await person.PostAsync($"/api/v1/passkeys/{id}/name", """{"name":"Old laptop"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(Client(api), laptop)).StatusCode);
        Assert.Equal("Old laptop", (await ListAsync(person)).Single(p => p.Id == id).Name);
    }

    [Fact]
    public async Task Removing_a_passkey_ends_its_use_and_every_other_session()
    {
        var code = NewSetupCode();
        await using var api = Api(code, settings: [("Auth:StampValidationInterval", "00:00:00")]);
        var person = await EnrollAsync(api, code);
        await AddConfirmedAsync(api, person, "first@example.com");
        var lost = await AddPasskeyAsync(person, "Lost phone");
        var phone = Client(api);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(phone, lost)).StatusCode);
        var id = (await ListAsync(person)).Single(p => p.Name == "Lost phone").Id;
        var (seen, from) = (await Db.AuditIdsAsync(), DateTimeOffset.UtcNow);

        Assert.Equal(HttpStatusCode.NoContent, (await RemoveAsync(person, id)).StatusCode);

        AuditShape.Ceremony(await Db.NewAuditEventAsync(seen), AuditEventKind.PasskeyRemoved, "owner", from, DateTimeOffset.UtcNow);
        Assert.Equal(["first@example.com"], mail.ToldOf("\"Lost phone\" was removed"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.GetAsync("/api/v1/auth/session", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(Client(api), lost)).StatusCode);
        Assert.Single(await ListAsync(person)); // this browser is still signed in
    }

    [Fact]
    public async Task The_last_passkey_stays_also_when_two_are_removed_at_once()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);
        await RefusedAsync(HttpStatusCode.Conflict, ProblemTitles.LastPasskey, await RemoveAsync(person, (await ListAsync(person))[0].Id));
        var second = await AddPasskeyAsync(person, "second");
        var ids = (await ListAsync(person)).Select(p => p.Id).ToList();

        // Two browsers, each with a passkey and an answer of its own.
        var elsewhere = new Person(Client(api), second);
        Assert.Equal(HttpStatusCode.OK, (await SignInAsync(elsewhere.Client, second)).StatusCode);
        var (one, two) = (await person.PasskeyAnswerAsync(), await elsewhere.PasskeyAnswerAsync());
        var answers = await Db.TogetherAsync(HoldWrites, () => RemoveAsync(person, ids[0], one),
            async () => { await OneWaitsAsync(); return await RemoveAsync(elsewhere, ids[1], two); });

        Assert.Single(answers, a => a.StatusCode == HttpStatusCode.NoContent);
        Assert.Equal(1L, await Db.ScalarAsync<long>("SELECT count(*) FROM identity_user_passkey"));
    }

    [Fact]
    public async Task Adding_and_removing_need_this_persons_passkey_each_time()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);
        await AddPasskeyAsync(person, "second");
        var id = (await ListAsync(person))[1].Id;
        var (otherApi, other) = await MemberAsync("other");
        await using var _ = otherApi;
        var thief = new SoftAuthenticator(Origin);

        // A stolen session: nothing to answer with, and another person's good passkey.
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.NoCeremony, await person.PostAsync("/api/v1/passkeys/options", """{"name":"x"}"""));
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.NoCeremony, await person.PostAsync("/api/v1/passkeys", """{"name":"x"}"""));
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.NoCeremony, await person.PostAsync($"/api/v1/passkeys/{id}/remove"));
        var anybodys = other.Passkey.Assert(await SignInOptionsAsync(person.Client));
        await RefusedAsync(HttpStatusCode.Forbidden, ProblemTitles.PasskeyRefused,
            await person.PostAsync("/api/v1/passkeys/options", $$"""{"name":"x","credential":{{anybodys}}}"""));
        anybodys = other.Passkey.Assert(await SignInOptionsAsync(person.Client));
        await RefusedAsync(HttpStatusCode.Forbidden, ProblemTitles.PasskeyRefused, await RemoveAsync(person, id, anybodys));
        // A challenge is spent by the first passkey made for it.
        var options = await AddOptionsAsync(person, "third");
        Assert.Equal(HttpStatusCode.NoContent, (await FinishAsync(person, "third", new SoftAuthenticator(Origin).Register(options))).StatusCode);
        await RefusedAsync(HttpStatusCode.BadRequest, ProblemTitles.NoCeremony, await FinishAsync(person, "thief", thief.Register(options)));

        Assert.Equal(3, (await ListAsync(person)).Count);
        Assert.Equal(4L, await Db.ScalarAsync<long>("SELECT count(*) FROM identity_user_passkey"));
    }

    [Fact]
    public async Task Nobody_can_see_or_change_another_persons_passkeys()
    {
        var (oneApi, one) = await MemberAsync("one");
        await using var _ = oneApi;
        var (twoApi, two) = await MemberAsync("two");
        await using var __ = twoApi;
        await AddPasskeyAsync(one, "second");
        await AddPasskeyAsync(two, "second");
        var ones = (await ListAsync(one))[1].Id;

        Assert.DoesNotContain(await ListAsync(two), p => p.Id == ones);
        Assert.Equal(HttpStatusCode.NotFound, (await RemoveAsync(two, ones)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await two.PostAsync($"/api/v1/passkeys/{ones}/name", """{"name":"mine"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await two.PostAsync("/api/v1/passkeys/not*base64/name", """{"name":"mine"}""")).StatusCode);
        Assert.Equal("second", (await ListAsync(one))[1].Name);
    }

    [Fact]
    public async Task One_person_has_only_so_many_passkeys()
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);
        for (var i = 1; i < PasskeyEndpoints.MostPerPerson; i++)
            await AddPasskeyAsync(person, $"number {i}");

        await RefusedAsync(HttpStatusCode.Conflict, ProblemTitles.TooManyPasskeys,
            await person.PostAsync("/api/v1/passkeys/options", $$"""{"name":"x","credential":{{await person.PasskeyAnswerAsync()}}}"""));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("two\r\nlines")]
    [InlineData("12345678901234567890123456789012345678901234567890123456789012345")]
    public async Task A_name_that_will_not_do_is_refused_before_a_passkey_is_made(string name)
    {
        var code = NewSetupCode();
        await using var api = Api(code);
        var person = await EnrollAsync(api, code);
        var id = (await ListAsync(person))[0].Id;
        var body = JsonSerializer.Serialize(new { name });

        foreach (var path in new[] { "options", "", $"{id}/name" })
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await person.PostAsync($"/api/v1/passkeys/{path}", body)).StatusCode);
    }
}
