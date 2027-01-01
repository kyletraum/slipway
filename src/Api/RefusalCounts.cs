namespace Slipway.Api;

/// <summary>Why a request was refused. The page explains each in words.</summary>
public enum RefusalReason { NoSession, Role, CrossSite, CsrfToken, TooMany, Passkey, SetupCode, Link }

/// <summary>
/// How many requests were refused lately, and why, so that an admin can notice an attack. Never who sent
/// them, or what they asked for.
/// </summary>
/// <remarks>
/// In memory, at a size that never grows: a row for each refusal would let a stranger fill the database. So
/// the counts begin again when the app starts, and each running copy has its own. What the web server refuses
/// by itself is not here: a wrong host name, or a request that is too large.
/// </remarks>
public sealed class RefusalCounts(TimeProvider clock)
{
    static readonly TimeSpan Step = TimeSpan.FromMinutes(10);
    const int StepsInAnHour = 6, StepsInADay = 24 * StepsInAnHour;

    readonly Lock gate = new();
    // A ring of one day. Each place remembers which step it was last used for, so yesterday's count is not
    // taken for today's.
    readonly long[] stepAt = new long[StepsInADay];
    readonly long[,] counts = new long[StepsInADay, Enum.GetValues<RefusalReason>().Length];

    public DateTimeOffset Since { get; } = clock.GetUtcNow();

    long Now => clock.GetUtcNow().UtcTicks / Step.Ticks;

    public void Add(RefusalReason reason)
    {
        lock (gate)
        {
            var step = Now;
            var place = (int)(step % StepsInADay);
            if (stepAt[place] != step)
            {
                stepAt[place] = step;
                for (var i = 0; i < counts.GetLength(1); i++) counts[place, i] = 0;
            }
            counts[place, (int)reason]++;
        }
    }

    /// <summary>Every reason, also those with nothing to count. The oldest step is a part of one, so an hour is 50 to 60 minutes.</summary>
    public List<RefusalCountResponse> Read()
    {
        lock (gate)
        {
            var now = Now;
            long Sum(RefusalReason reason, int steps) =>
                Enumerable.Range(0, StepsInADay).Where(p => now - stepAt[p] < steps).Sum(p => counts[p, (int)reason]);
            return [.. Enum.GetValues<RefusalReason>().Select(r => new RefusalCountResponse(r, Sum(r, StepsInAnHour), Sum(r, StepsInADay)))];
        }
    }
}
