using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Slipway.Domain;
using Slipway.Infrastructure;

namespace Slipway.Api;

/// <summary>
/// The two recovery commands, run from the host with no browser session:
///
///     docker compose run --rm api revoke-sessions
///     docker compose run --rm api reset-owner
///
/// A service, so the integration tests call it through the app's own services, and the process
/// itself is tested once. Each writes its audit event. Nothing it prints is secret.
/// </summary>
public sealed class OwnerCommands(SlipwayDbContext db, UserManager<SlipwayUser> users, IHostEnvironment environment, TimeProvider clock)
{
    public const string RevokeSessions = "revoke-sessions";
    public const string ResetOwner = "reset-owner";

    /// <summary>The mode, when the process was started to run a command instead of the API.</summary>
    public static string? ModeFrom(string[] args) => args is [var mode] && mode is RevokeSessions or ResetOwner ? mode : null;

    public async Task<int> RunAsync(string mode, TextWriter output, CancellationToken ct = default)
    {
        switch (mode)
        {
            case RevokeSessions:
                var revoked = await RevokeSessionsAsync(ct);
                output.WriteLine(revoked == 0 ? "Nobody is enrolled; nothing to revoke." : "Every session is revoked. Each browser must sign in again.");
                return 0;
            case ResetOwner:
                var reset = await ResetOwnerAsync(ct);
                output.WriteLine(reset == 0
                    ? "No owner is enrolled; nothing to reset."
                    : "The owner and their passkeys are removed. Enrollment is open again, and needs a setup code that has not been used: redeploy, or set a new SETUP_CODE.");
                return 0;
            default:
                output.WriteLine($"Unknown command '{mode}'.");
                return 2;
        }
    }

    /// <summary>
    /// Rotates every user's security stamp: each session cookie is refused at its next stamp check,
    /// within the validation interval. The answer to a stolen cookie that is still in use.
    /// </summary>
    public Task<int> RevokeSessionsAsync(CancellationToken ct = default) =>
        // Everybody or nobody, and by id: a person who signs in or out meanwhile must not stop it part
        // way, which Identity's own update does when the row has changed since it was read.
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var everyone = await db.Users.OrderBy(u => u.Id).Select(u => new { u.Id, u.UserName }).ToListAsync(ct);
            foreach (var user in everyone)
            {
                var (stamp, version) = (Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
                await db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(
                    set => set.SetProperty(u => u.SecurityStamp, stamp).SetProperty(u => u.ConcurrencyStamp, version), ct);
                db.AuditEvents.Add(Audit(AuditEventKind.SessionsRevoked, user.UserName!));
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return everyone.Count;
        });

    /// <summary>
    /// Removes the owner, who is the admin, and with them their passkeys, so enrollment is open again.
    /// Members and what they can do are left alone. audit_event keeps
    /// its rows (the actor is a value), and used_setup_code keeps every spent code, so the old
    /// code cannot re-enroll: the next owner needs a fresh one.
    /// </summary>
    public async Task<int> ResetOwnerAsync(CancellationToken ct = default)
    {
        var owners = await db.Users.Where(u => u.Role == UserRole.Admin).ToListAsync(ct);
        foreach (var owner in owners)
        {
            Check(await users.DeleteAsync(owner));
            db.AuditEvents.Add(Audit(AuditEventKind.OwnerReset, owner.UserName!));
        }
        await db.SaveChangesAsync(ct);
        return owners.Count;
    }

    AuditEvent Audit(AuditEventKind kind, string actor) => new()
    {
        Kind = kind,
        Actor = actor,
        Subject = "host command",
        Environment = environment.EnvironmentName,
        OccurredAt = clock.GetUtcNow(),
    };

    static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(string.Join("; ", result.Errors.Select(e => e.Description)));
    }
}
