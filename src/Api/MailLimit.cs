using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace Slipway.Api;

/// <summary>
/// How many emails one person may cause, and how many one address may get, whoever asks for them. Without it the app
/// could be used to bother a stranger. In memory, so a restart begins again.
/// </summary>
public sealed class MailLimit : IDisposable
{
    public sealed class Settings
    {
        public int PerPersonAnHour { get; set; } = 10;
        public int PerAddressADay { get; set; } = 5;
    }

    readonly PartitionedRateLimiter<string> people, addresses;

    public MailLimit(IOptions<Settings> settings)
    {
        people = Window(settings.Value.PerPersonAnHour, TimeSpan.FromHours(1));
        addresses = Window(settings.Value.PerAddressADay, TimeSpan.FromDays(1));
    }

    static PartitionedRateLimiter<string> Window(int permits, TimeSpan window) =>
        PartitionedRateLimiter.Create<string, string>(key => RateLimitPartition.GetFixedWindowLimiter(key, _ => new()
        {
            PermitLimit = permits,
            Window = window,
            QueueLimit = 0,
        }));

    /// <summary>Counts one email, or says that there have been enough.</summary>
    public bool Allows(string userId, string normalizedAddress)
    {
        using var person = people.AttemptAcquire(userId);
        if (!person.IsAcquired)
            return false;
        using var address = addresses.AttemptAcquire(normalizedAddress);
        return address.IsAcquired;
    }

    public void Dispose()
    {
        people.Dispose();
        addresses.Dispose();
    }
}
