using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Slipway.AppHost;
using StreamJsonRpc;

namespace Slipway.E2E;

/// <summary>
/// What the debugger is shown when a connection to the AppHost ends, over a real connection. The library
/// and .NET decide whether the filter is reached, so an upgrade of either could bring the noise back.
/// </summary>
public class QuietBackchannelTests
{
    [Fact]
    public async Task A_dropped_connection_is_not_reported()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The error number is the one Windows gives.");

        var reported = await ReportedAfter(client =>
        {
            // Closing without lingering sends a reset, as a process that is stopped does.
            client.Client.LingerState = new LingerOption(true, 0);
            client.Client.Close();
            return Task.CompletedTask;
        });

        Assert.DoesNotContain("Critical", reported);
    }

    [Fact]
    public async Task A_broken_message_is_still_reported()
    {
        var reported = await ReportedAfter(client =>
            client.GetStream().WriteAsync("not a header\r\n\r\n"u8.ToArray()).AsTask());

        Assert.Contains("JsonRpc Critical", reported);
    }

    /// <summary>Everything the default listener passes on, which writes to a file what it sends a debugger.</summary>
    private static async Task<string> ReportedAfter(Func<TcpClient, Task> end)
    {
        QuietBackchannel.Install();
        var log = Path.GetTempFileName();
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            using var client = new TcpClient();
            await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, TestContext.Current.CancellationToken);
            using var server = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);

            using var rpc = JsonRpc.Attach(server.GetStream(), new object());
            Assert.Single(rpc.TraceSource.Listeners.OfType<DefaultTraceListener>()).LogFileName = log;
            await end(client);
            await Assert.ThrowsAnyAsync<Exception>(() =>
                rpc.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

            return await File.ReadAllTextAsync(log, TestContext.Current.CancellationToken);
        }
        finally
        {
            File.Delete(log);
        }
    }
}
