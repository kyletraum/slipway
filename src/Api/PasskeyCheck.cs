using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Slipway.Infrastructure;

namespace Slipway.Api;

/// <summary>
/// Asks somebody who is signed in for their passkey again, before a change that could give a thief a way back in. The
/// answer comes with the change itself and serves it alone. A session that remembered it would pass it on to whoever
/// copied the cookie.
/// </summary>
static class PasskeyCheck
{
    public static async Task<Results<ContentHttpResult, UnauthorizedHttpResult>> Begin(
        SignInManager<SlipwayUser> signIn, UserManager<SlipwayUser> users, HttpContext http) =>
        await users.GetUserAsync(http.User) is { } user
            ? TypedResults.Text(await signIn.MakePasskeyRequestOptionsAsync(user), "application/json")
            : TypedResults.Unauthorized();

    /// <summary>The person, or why not. Never 401, which the page takes for the end of the session.</summary>
    public static async Task<(SlipwayUser? Person, ProblemHttpResult? Refused)> VerifyAsync(
        JsonElement credential, SignInManager<SlipwayUser> signIn, UserManager<SlipwayUser> users, HttpContext http)
    {
        PasskeyAssertionResult<SlipwayUser> asserted;
        try
        {
            asserted = await signIn.PerformPasskeyAssertionAsync(credential.GetRawText());
        }
        catch (InvalidOperationException)
        {
            return (null, TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: ProblemTitles.NoCeremony));
        }
        // Somebody else's passkey is a good one too, so whose it is has to be asked.
        if (asserted.Succeeded && asserted.User.Id == users.GetUserId(http.User)
            && (await users.AddOrUpdatePasskeyAsync(asserted.User, asserted.Passkey)).Succeeded)
            return (asserted.User, null);
        Refusals.Count(http, RefusalReason.Passkey);
        return (null, TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: ProblemTitles.PasskeyRefused));
    }
}
