using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;

namespace Slipway.E2E;

/// <summary>Under `aspire run`, what the app sends can be read in the local mailbox.</summary>
public class MailboxTests(AppFixture app) : IClassFixture<AppFixture>
{
    /// <summary>The API's own command, with the settings that the running API was given.</summary>
    [Fact]
    public async Task An_email_the_app_sends_arrives_in_the_local_mailbox()
    {
        var ct = TestContext.Current.CancellationToken;
        var start = new ProcessStartInfo("dotnet", [ApiPath(), "test-email", "somebody@example.com"]) { RedirectStandardOutput = true };
        start.Environment["ConnectionStrings__app"] = "Host=unused.invalid"; // the command opens no connection
        foreach (var (key, value) in await app.MailSettingsAsync())
            start.Environment[key] = value;
        using var command = Process.Start(start)!;
        var said = await command.StandardOutput.ReadToEndAsync(ct);
        await command.WaitForExitAsync(ct);
        Assert.True(command.ExitCode == 0, said);

        using var http = new HttpClient { BaseAddress = app.MailboxUrl };
        Assert.Contains("somebody@example.com", await http.GetStringAsync("/api/v1/messages", ct));

        // A web page that points a name of its own at this machine cannot read them.
        using var foreign = new HttpRequestMessage(HttpMethod.Get, "/api/v1/messages");
        foreign.Headers.Host = "elsewhere.example";
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(foreign, ct)).StatusCode);
    }

    /// <summary>The API that Aspire built and runs, beside this project.</summary>
    static string ApiPath([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "../../src/Api/bin/Debug/net10.0/Api.dll"));
}
