using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Slipway.Infrastructure;
using Slipway.Naming;

namespace Slipway.Api;

/// <summary>What every change to how somebody gets in to their account has in common.</summary>
static class Account
{
    /// <summary>
    /// One change to a person's addresses or passkeys at a time, from the look to the save. Otherwise two removals at the
    /// same moment would each find another one left. Saves nothing when the change gives a reason not to.
    /// </summary>
    public static Task<string?> OneAtATimeAsync(SlipwayDbContext db, string userId, Func<Task<string?>> change, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear(); // a retry begins again
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM identity_user WHERE id = {userId} FOR UPDATE", ct);
            var refusal = await change();
            if (refusal is null)
                await tx.CommitAsync(ct);
            return refusal;
        });

    public static Task<List<string>> ConfirmedAddressesAsync(SlipwayDbContext db, string userId, CancellationToken ct) =>
        db.PersonAddresses.AsNoTracking().Where(a => a.UserId == userId && a.ConfirmedAt != null).Select(a => a.Address).ToListAsync(ct);

    /// <summary>
    /// Writes to every confirmed address, so that a change made by a thief is seen. It cannot be turned off, and hanging
    /// up does not stop it. The change stands if the email fails: the log has a line, and the audit log has the change.
    /// </summary>
    public static Task TellAsync(IMailer mailer, List<string> addresses, string userName, string what) =>
        SendToAllAsync(mailer, addresses, $"Your {AppNames.Title} account has changed", $"""
            Hello {userName},

            {what}

            If you did this, there is nothing to do. If you did not, sign in, put it right, and tell an admin.

            """);

    /// <summary>
    /// Sends an email with a new link in it, and gives the hash to save once it is on its way. Counted against whoever
    /// asked for it, and against the address. Somebody who leaves the page does not stop it, and must not stop the save
    /// after it either: the email may have arrived, and its link would never work.
    /// </summary>
    public static async Task<(string? Hash, ProblemHttpResult? Failed)> SendLinkAsync(
        string askedBy, string address, string normalized, Func<string, MailMessage> withSecret, IMailer mailer, MailLimit limit, HttpContext http)
    {
        if (!limit.Allows(askedBy, normalized))
        {
            Refusals.Count(http, RefusalReason.TooMany);
            return (null, TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: ProblemTitles.TooManyEmails));
        }
        var secret = EmailedLink.NewSecret();
        return await mailer.SendAsync(withSecret(secret), CancellationToken.None) switch
        {
            MailOutcome.Sent => (EmailedLink.Hash(secret), null),
            MailOutcome.Refused => (null, Endpoints.Unprocessable(new() { ["address"] = ["That address does not accept email. Check it for a mistake."] })),
            _ => (null, TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: ProblemTitles.EmailFailed)),
        };
    }

    public static Task SendToAllAsync(IMailer mailer, List<string> addresses, string subject, string text) =>
        Task.WhenAll(addresses.Select(to => mailer.SendAsync(new(to, subject, text), CancellationToken.None)));
}
