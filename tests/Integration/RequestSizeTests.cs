using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Slipway.Api;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>
/// The largest request body the Api reads. The web server enforces it and TestServer does not, so these
/// run on Kestrel. No database: each request is answered before one is needed.
/// </summary>
public class RequestSizeTests
{
    static WebApplicationFactory<Program> Api()
    {
        var api = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b
            .UseEnvironment("Production")
            .UseSetting("ConnectionStrings:app", "Host=never-contacted")
            .WithTestAuth());
        api.UseKestrel(o => o.Listen(IPAddress.Loopback, 0));
        return api;
    }

    static HttpContent Body(int bytes, bool lengthGiven)
    {
        var json = Encoding.UTF8.GetBytes("\"" + new string('x', bytes - 2) + "\"");
        HttpContent content = lengthGiven ? new ByteArrayContent(json) : new Unsized(json);
        content.Headers.ContentType = new("application/json");
        return content;
    }

    /// <summary>A body sent in chunks, so that the server learns its length only by reading it.</summary>
    sealed class Unsized(byte[] bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(bytes, 0, bytes.Length);
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_stranger_cannot_make_the_Api_read_a_large_body(bool lengthGiven)
    {
        await using var api = Api();
        var response = await api.CreateClient().PostAsync("/api/v1/auth/sign-in", Body((int)RequestSize.Limit + 1, lengthGiven), Ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task The_longest_event_there_can_be_still_fits()
    {
        // Every character escaped is the longest way to write it. With no start, it is refused once it has been read.
        static string Escaped(int characters) => string.Concat(Enumerable.Repeat("\\u00e9", characters));
        await using var api = Api();
        api.StartServer();
        using var client = api.CreateSignedInClient();
        client.BaseAddress = api.ClientOptions.BaseAddress; // Kestrel's port, which that client is not told
        var response = await client.PostAsync("/api/v1/events", new StringContent(
            $$"""{"title":"{{Escaped(200)}}","location":"{{Escaped(200)}}","description":"{{Escaped(2000)}}"}""", Encoding.UTF8, "application/json"), Ct);

        Assert.NotEqual(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity, $"{response.StatusCode}");
    }

    [Fact]
    public async Task A_feature_that_needs_more_can_raise_it_for_itself()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.LimitRequestSize();
        await using var app = builder.Build();
        static async Task<long> Read(HttpRequest request)
        {
            using var read = new MemoryStream();
            await request.Body.CopyToAsync(read);
            return read.Length;
        }
        app.MapPost("/usual", Read);
        app.MapPost("/upload", Read).WithMetadata(new RequestSizeLimitAttribute(RequestSize.Limit * 2));
        await app.StartAsync(Ct);
        using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await client.PostAsync("/usual", Body((int)RequestSize.Limit + 1, true), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/upload", Body((int)RequestSize.Limit + 1, true), Ct)).StatusCode);
    }
}
