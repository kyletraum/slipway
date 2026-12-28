using System.Diagnostics;

namespace Slipway.AppHost;

/// <summary>
/// Keeps one harmless message out of the debugger's output. Aspire's VS Code extension and CLI connect
/// to a running AppHost, ask something, and drop the connection. On Windows the library underneath
/// reports each drop as Critical, with a stack trace, though the AppHost carries on. Its other
/// messages still show.
/// </summary>
public static class QuietBackchannel
{
    /// <summary>Call before the builder is created: a trace source already in use is not reached.</summary>
    public static void Install() => TraceSource.Initializing += (_, e) =>
    {
        // Already set up when Install has run twice, as it does when tests build the AppHost repeatedly.
        if (e.TraceSource.Name != "JsonRpc" || e.WasInitialized)
            return;

        // The source has no listener yet. Marked as set up, it keeps this one and is not given the
        // usual unfiltered one.
        e.TraceSource.Listeners.Add(new DefaultTraceListener { Filter = new DroppedConnectionFilter() });
        e.WasInitialized = true;
    };

    private sealed class DroppedConnectionFilter : TraceFilter
    {
        // Matched by the error's number, because Windows translates its text.
        public override bool ShouldTrace(TraceEventCache? cache, string source, TraceEventType eventType, int id,
            string? formatOrMessage, object?[]? args, object? data1, object?[]? data) =>
            eventType != TraceEventType.Critical
            || !$"{formatOrMessage} {string.Join(' ', args ?? [])}".Contains("SocketException (10054)");
    }
}
