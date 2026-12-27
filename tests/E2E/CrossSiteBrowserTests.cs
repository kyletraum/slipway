using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Playwright;

namespace Slipway.E2E;

/// <summary>
/// A page on ANOTHER site tries to write to this API in a
/// real browser, and nothing is written. Two attacker origins - attacker.localhost (cross-site to
/// the API on localhost) and localhost on another port (same-site: a site ignores ports) - against
/// two targets: the API's own port, and the Vite dev proxy.
/// </summary>
/// <remarks>
/// Each test records whether the request REACHED the API, so a browser's own blocking of
/// requests to loopback cannot pass this for the wrong reason. The attacks that need no preflight
/// (a plain form post; a no-cors fetch) must arrive and be answered 403 by the API - which also
/// proves the browser is not blanket-blocking loopback. The two that need a preflight must never
/// be SENT: the browser asks first, the API grants no CORS, and the write does not happen.
/// The attacker page is served by a real loopback listener, not by Playwright routing, so the
/// browser treats it as a real local origin.
/// </remarks>
public class CrossSiteBrowserTests(AppFixture fixture) : IClassFixture<AppFixture>
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    const string Body = """{"title":"Attack","startsAt":"2027-05-01T19:00:00Z"}""";

    static string AttackPage(string target, Guid id) => $$"""
        <!doctype html><html lang="en"><head><title>Not this app</title></head><body>
        <iframe name="sink" title="sink"></iframe>
        <form id="form" method="POST" enctype="multipart/form-data" action="{{target}}/api/v1/events?from=form" target="sink">
          <input type="hidden" name="title" value="Attack">
        </form>
        <script>
          window.attack = async () => {
            const out = {};
            const run = async (name, request) => {
              try { const r = await request(); out[name] = 'sent: ' + r.type + ' ' + r.status; }
              catch (e) { out[name] = 'blocked: ' + e.name; }
            };
            // A READ: no preflight, so it reaches the API and is answered - but the browser must
            // hide the answer from this page unless CORS was granted. Nothing grants it.
            await run('read', async () => { const r = await fetch('{{target}}/api/v1/events'); await r.json(); return r; });
            await run('add', () => fetch('{{target}}/api/v1/events?from=cors',
              { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: {{JsonSerializer.Serialize(Body)}} }));
            await run('edit', () => fetch('{{target}}/api/v1/events/{{id}}',
              { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: {{JsonSerializer.Serialize(Body)}} }));
            // no-cors cannot carry a non-safelisted Content-Type: the browser drops it and sends
            // text/plain - no preflight, so this one ARRIVES, and the API must refuse it.
            // credentials: 'include': fetch's default sends no cookie cross-origin, and the
            // attack worth refusing is the one that carries the session.
            await run('nocors', () => fetch('{{target}}/api/v1/events?from=nocors',
              { method: 'POST', mode: 'no-cors', credentials: 'include', headers: { 'Content-Type': 'application/json' }, body: {{JsonSerializer.Serialize(Body)}} }));
            document.getElementById('form').submit();
            return out;
          };
        </script></body></html>
        """;

    sealed record Seen(string Method, string Url, int? Status, string? Failure);

    public static TheoryData<string, string> Cases() => new()
    {
        { "attacker.localhost", "api" },
        { "attacker.localhost", "web" },
        { "localhost", "api" },
        { "localhost", "web" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task A_page_on_another_site_cannot_write(string attackerHost, string targetName)
    {
        var target = (targetName == "api" ? fixture.ApiUrl : fixture.WebUrl).GetLeftPart(UriPartial.Authority);
        await using var api = await fixture.ApiAsync();
        var id = (await api.PostJsonAsync("/api/v1/events", new { title = "Target", startsAt = "2027-04-01T18:00:00Z" })).GetProperty("id").GetGuid();
        var before = await WrittenAsync(api);

        await using var site = AttackerSite.Start(AttackPage(target, id));
        // Signed in: the attack runs in a browser that holds a valid session.
        var context = await fixture.NewSignedInContextAsync(new() { BaseURL = null });
        var seen = new List<Seen>();
        context.Response += (_, r) => { if (r.Url.StartsWith(target)) lock (seen) seen.Add(new(r.Request.Method, r.Url, r.Status, null)); };
        context.RequestFailed += (_, r) => { if (r.Url.StartsWith(target)) lock (seen) seen.Add(new(r.Method, r.Url, null, r.Failure)); };
        context.Request += (_, r) => { if (r.Url.StartsWith(target)) lock (seen) seen.Add(new(r.Method, r.Url, null, "requested")); };

        var page = await context.NewPageAsync();
        var mark = fixture.ApiLogMark;
        await page.GotoAsync($"http://{attackerHost}:{site.Port}/");
        // A string, parsed here: binding a JS object straight to a Dictionary came back empty.
        var outcome = JsonSerializer.Deserialize<Dictionary<string, string>>(
            await page.EvaluateAsync<string>("() => attack().then(o => JSON.stringify(o))"))!;

        // The form post navigates the iframe; wait until its answer has been seen.
        await WaitForAsync(() => seen.Any(s => s.Url.Contains("from=form") && s.Status is not null));
        string Report() { lock (seen) return string.Join("\n", seen.Select(s => $"{s.Method} {s.Url} -> {s.Status?.ToString() ?? s.Failure}")) + "\n" + JsonSerializer.Serialize(outcome); }

        // A cross-site page cannot READ the API's answers: the same-origin policy holds only while
        // nothing grants CORS - and Vite's dev server did, by default, until web/vite.config.ts
        // turned it off (this test found it).
        Assert.True(outcome["read"].StartsWith("blocked"), "read: " + outcome["read"] + "\n" + Report());

        // Preflighted writes: the browser asked, was refused CORS, and never sent the write.
        Assert.StartsWith("blocked", outcome["add"]);
        Assert.StartsWith("blocked", outcome["edit"]);
        lock (seen)
        {
            Assert.DoesNotContain(seen, s => s.Method == "POST" && s.Url.Contains("from=cors") && s.Status is not null);
            Assert.DoesNotContain(seen, s => s.Method == "PUT" && s.Status is not null);

            // Unpreflighted writes: they REACHED the API, and the API refused them (layer 2).
            Assert.True(seen.Any(s => s.Url.Contains("from=form") && s.Status == 403), Report());
            Assert.True(seen.Any(s => s.Url.Contains("from=nocors") && s.Status == 403), Report());
        }

        // WHICH layer refused, and whether the session cookie arrived, read from the
        // API's own record. A browser test sees only the status of a response its page cannot read,
        // and Playwright reports no Cookie on such a request. From another port of
        // localhost the Strict cookie is sent (same site); from attacker.localhost it is not.
        var sameSite = attackerHost == "localhost";
        var expected = $"Refused by cross-site: POST /api/v1/events Sec-Fetch-Site={(sameSite ? "same-site" : "cross-site")} session-cookie={(sameSite ? "arrived" : "absent")}";
        // The two writes that reach the API: the form post and the no-cors fetch. (A preflight's OPTIONS
        // is refused too, for having no session, and grants no CORS either way.)
        var refusals = await fixture.RefusalsSinceAsync(mark, l => l.Contains(": POST /api/v1/events ", StringComparison.Ordinal), atLeast: 2);
        Assert.True(refusals.Count >= 2 && refusals.All(l => l.Contains(expected, StringComparison.Ordinal)),
            $"expected two lines of: {expected}{Environment.NewLine}found:{Environment.NewLine}{string.Join(Environment.NewLine, refusals)}");

        // And nothing was written, whatever the browser did.
        Assert.Equal(before, await WrittenAsync(api));
        await context.CloseAsync();
    }

    /// <summary>Every event, whole: an added one and a changed one both show.</summary>
    static async Task<string> WrittenAsync(SignedInApi api) =>
        (await api.GetJsonAsync("/api/v1/events?limit=1000")).GetRawText();

    static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(100, Ct);
    }

    /// <summary>
    /// The attacker's web server: one page, on loopback, answering whatever Host it is asked as -
    /// so the same port is attacker.localhost (cross-site) and localhost (same-site).
    /// </summary>
    sealed class AttackerSite : IAsyncDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly CancellationTokenSource stop = new();
        readonly byte[] response;
        Task? loop;

        AttackerSite(string html)
        {
            var body = Encoding.UTF8.GetBytes(html);
            response = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n")
                .Concat(body).ToArray();
        }

        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        public static AttackerSite Start(string html)
        {
            var site = new AttackerSite(html);
            site.listener.Start();
            site.loop = site.ServeAsync();
            return site;
        }

        async Task ServeAsync()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    using var client = await listener.AcceptTcpClientAsync(stop.Token);
                    var stream = client.GetStream();
                    var buffer = new byte[8192];
                    var head = new StringBuilder();
                    while (!head.ToString().Contains("\r\n\r\n"))
                    {
                        var n = await stream.ReadAsync(buffer, stop.Token);
                        if (n == 0) break;
                        head.Append(Encoding.ASCII.GetString(buffer, 0, n));
                    }
                    await stream.WriteAsync(response, stop.Token);
                }
            }
            catch (OperationCanceledException) { }
        }

        public async ValueTask DisposeAsync()
        {
            stop.Cancel();
            listener.Stop();
            if (loop is not null) await loop;
        }
    }
}
