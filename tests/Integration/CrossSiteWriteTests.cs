using System.Net;
using System.Text;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>
/// Cross-site writes are refused by two layers, and each layer is shown on its OWN: layer 1 (content
/// types) with no Sec-Fetch-Site header at all, layer 2 (Sec-Fetch-Site) with a content type layer 1
/// accepts. The browser half, both together from a real second origin, is the E2E's.
/// </summary>
/// <remarks>
/// Layer 2 is middleware ahead of authentication, so its 403 comes with or without a session. Layer 1
/// is each endpoint's accepted content types, after authorization, so these tests run signed in, with
/// the CSRF token, to reach it.
/// </remarks>
public class CrossSiteWriteTests(PostgresFixture pg) : ApiTests(pg)
{
    /// <summary>The app's write endpoints. A new one is added here.</summary>
    public static TheoryData<string> WriteEndpoints() => new("add an event", "edit an event");

    /// <summary>The three content types a plain HTML form can send without a CORS preflight.</summary>
    static readonly string[] FormTypes = ["application/x-www-form-urlencoded", "multipart/form-data; boundary=x", "text/plain"];

    async Task<(HttpMethod Method, string Url)> TargetAsync(string endpoint) => endpoint switch
    {
        "add an event" => (HttpMethod.Post, "/api/v1/events"),
        _ => (HttpMethod.Put, $"/api/v1/events/{await NewEventAsync(Pg)}"),
    };

    /// <summary>Everything a write could change.</summary>
    async Task<string?> WrittenAsync() => await Pg.ScalarAsync<string>("SELECT string_agg(e::text, ' ' ORDER BY id) FROM event e");

    static HttpRequestMessage Write((HttpMethod Method, string Url) to, string contentType, string? secFetchSite = null)
    {
        var request = new HttpRequestMessage(to.Method, to.Url) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(EventJson.Replace("picnic", "change"))) };
        request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        if (secFetchSite is not null) request.Headers.Add("Sec-Fetch-Site", secFetchSite);
        return request;
    }

    [Theory]
    [MemberData(nameof(WriteEndpoints))]
    public async Task Layer_1_every_write_endpoint_refuses_every_form_content_type(string endpoint)
    {
        foreach (var formType in FormTypes)
        {
            var target = await TargetAsync(endpoint);
            var before = await WrittenAsync();

            var response = await Client.SendAsync(Write(target, formType), Ct); // no Sec-Fetch-Site: layer 2 is not in play

            Assert.True(response.StatusCode == HttpStatusCode.UnsupportedMediaType, $"{endpoint} as {formType}: {(int)response.StatusCode}");
            Assert.Equal(before, await WrittenAsync());
        }
    }

    [Theory]
    [MemberData(nameof(WriteEndpoints))]
    public async Task Layer_2_a_write_marked_cross_site_or_same_site_is_403_with_an_accepted_content_type(string endpoint)
    {
        foreach (var site in new[] { "cross-site", "same-site", "CROSS-SITE" })
        {
            var target = await TargetAsync(endpoint);
            var before = await WrittenAsync();

            var response = await Client.SendAsync(Write(target, "application/json", site), Ct); // layer 1 would accept this

            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{endpoint} from {site}: {(int)response.StatusCode}");
            Assert.Equal(before, await WrittenAsync());
        }
    }

    [Theory]
    [InlineData("same-origin")]
    [InlineData("none")]
    [InlineData(null)] // a non-browser client sends no header, and is not the threat
    public async Task A_write_from_the_app_a_typed_request_or_a_non_browser_client_is_accepted(string? site)
    {
        var response = await Client.SendAsync(Write((HttpMethod.Post, "/api/v1/events"), "application/json", site), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Reads_are_not_refused_whatever_the_site()
    {
        // The same-origin policy keeps a cross-site page from reading the response; refusing the
        // GET would only break legitimate navigation.
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events");
        request.Headers.Add("Sec-Fetch-Site", "cross-site");

        Assert.Equal(HttpStatusCode.OK, (await Client.SendAsync(request, Ct)).StatusCode);
    }
}
