using System.Globalization;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Slipway.Domain;
using Slipway.Infrastructure;
using Slipway.Naming;

namespace Slipway.Api;

/// <summary>
/// Identity with passkeys, and the
/// session and role requirement on every endpoint.
/// </summary>
public static class AuthServices
{
    /// <summary>Every Identity cookie, by scheme, and the name it is issued under.</summary>
    static (string Scheme, string Cookie)[] IdentityCookies(AppNames.Cookies names) =>
    [
        (IdentityConstants.ApplicationScheme, names.Session),
        (IdentityConstants.TwoFactorUserIdScheme, names.PasskeyChallenge), // the passkey ceremony's state
        (IdentityConstants.ExternalScheme, names.External),
        (IdentityConstants.TwoFactorRememberMeScheme, names.RememberMe),
    ];

    /// <summary>A ceremony may take this long, and the challenge cookie lives as long.</summary>
    static readonly TimeSpan CeremonyTimeout = TimeSpan.FromMinutes(10);

    /// <summary>WCAG 2.2.1's 20-hour exception. Renewed on use.</summary>
    static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(7);

    /// <summary>
    /// And no longer than this after the sign-in, however often it is renewed. Without an end, whoever copied a
    /// cookie could keep it alive for good.
    /// </summary>
    static readonly TimeSpan LongestSession = TimeSpan.FromDays(30);

    /// <summary>When the person signed in. It is inside the encrypted cookie, and a renewal keeps it.</summary>
    const string SignedInAt = "signed_in_at";

    /// <summary>
    /// The host name passkeys belong to (WebAuthn's RP ID). Changing it orphans every passkey made
    /// under the old one, so a hosted copy sets it once, to its own address.
    /// </summary>
    public static string PasskeyDomain(IConfiguration config) =>
        config["Auth:PasskeyDomain"] is { Length: > 0 } domain ? domain : "localhost";

    /// <summary>Where the page is, for a link in an email: the first of the addresses it may be opened at.</summary>
    public static string PageAddress(IConfiguration config) => Origins(config) is [var first, ..] ? first.TrimEnd('/')
        : throw new InvalidOperationException("Auth:AllowedOrigins is not set, so a link in an email would lead nowhere.");

    static string[] Origins(IConfiguration config) => (config["Auth:AllowedOrigins"] ?? "")
        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    static TimeProvider Clock(HttpContext http) => http.RequestServices.GetRequiredService<TimeProvider>();

    public static void AddSlipwayAuthentication(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        var services = builder.Services;

        // Which copy of the app this is, from the AppHost. Alone, it takes the deployed copy's names.
        var cookies = config["App:Instance"] is { Length: > 0 } instance ? new AppNames.Cookies(instance) : AppNames.Cookies.Deployed;
        services.AddSingleton(cookies);

        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        // Every endpoint requires a session unless it says AllowAnonymous, and the admin's unless it
        // names the roles it accepts (Access.AllowRoles).
        // Static files are served before authorization, so the page itself is not covered.
        services.AddAuthorization(o => o.FallbackPolicy = Access.AdminOnly);
        services.AddIdentityCore<SlipwayUser>(o =>
            {
                // No passkey failure is counted today, but passkey sign-in
                // runs the lockout check, so a future password path could lock the passkey out.
                o.Lockout.AllowedForNewUsers = false;
            })
            .AddEntityFrameworkStores<SlipwayDbContext>()
            .AddClaimsPrincipalFactory<RoleClaims>()
            .AddSignInManager();
        SlipwayDbContext.AddIdentitySchema(services); // Version3: passkeys

        var origins = Origins(config);
        services.Configure<IdentityPasskeyOptions>(o =>
        {
            // The RP ID is otherwise the Host header, which differs through the Vite proxy and
            // for 127.0.0.1.
            o.ServerDomain = PasskeyDomain(config);
            // Written down so a change to "preferred" is a visible one.
            o.UserVerificationRequirement = "required";
            o.AuthenticatorTimeout = CeremonyTimeout;
            // Replaces Identity's default, which accepts any origin equal to the request's own
            // Origin header. The origins come from the AppHost: Aspire allocates the Vite
            // port, and the published port is a .env value.
            o.ValidateOrigin = ctx => ValueTask.FromResult(!ctx.CrossOrigin && origins.Contains(ctx.Origin, StringComparer.Ordinal));
        });

        foreach (var (scheme, cookie) in IdentityCookies(cookies))
            services.Configure<CookieAuthenticationOptions>(scheme, o =>
            {
                // None of these is the framework's default (Lax, SameAsRequest). __Host- needs
                // Secure, Path=/ and no Domain, and the browsers accept it on http://localhost.
                o.Cookie.Name = cookie;
                o.Cookie.SameSite = SameSiteMode.Strict;
                o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                o.Cookie.HttpOnly = true;
            });
        services.Configure<CookieAuthenticationOptions>(IdentityConstants.TwoFactorUserIdScheme, o => o.ExpireTimeSpan = CeremonyTimeout);
        services.ConfigureApplicationCookie(o =>
        {
            o.ExpireTimeSpan = SessionLifetime;
            o.SlidingExpiration = true;
            // Passkey sign-in would issue a browser-session cookie; the session is persistent.
            o.Events.OnSigningIn = ctx =>
            {
                ctx.Properties.IsPersistent = true;
                ctx.Properties.SetString(SignedInAt, Clock(ctx.HttpContext).GetUtcNow().ToString("O", CultureInfo.InvariantCulture));
                return Task.CompletedTask;
            };
            o.Events.OnValidatePrincipal = async ctx =>
            {
                if (!DateTimeOffset.TryParse(ctx.Properties.GetString(SignedInAt), CultureInfo.InvariantCulture, out var signedIn)
                    || Clock(ctx.HttpContext).GetUtcNow() - signedIn >= LongestSession)
                {
                    ctx.RejectPrincipal();
                    return;
                }
                await SecurityStampValidator.ValidatePrincipalAsync(ctx);
                // A visit ends with the demo. Its user and cookie would otherwise outlive it, if the same
                // database were started again as anything else.
                if (ctx.Principal?.IsInRole(nameof(UserRole.Visitor)) is true
                    && !DemoMode.IsOn(ctx.HttpContext.RequestServices.GetRequiredService<IHostEnvironment>()))
                    ctx.RejectPrincipal();
            };
            // An API answers 401/403. DisableCookieRedirect would still set Location.
            o.Events.OnRedirectToLogin = ctx =>
            {
                Refusals.Log(ctx.HttpContext, RefusalReason.NoSession);
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
            o.Events.OnRedirectToAccessDenied = ctx =>
            {
                Refusals.Log(ctx.HttpContext, RefusalReason.Role);
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
        });

        // Stateless sessions. Sign-out rotates the security stamp; a copied cookie is refused at
        // its next check, at most this long after. Configurable so the E2E can make it zero.
        services.Configure<SecurityStampValidatorOptions>(o =>
            o.ValidationInterval = config.GetValue("Auth:StampValidationInterval", TimeSpan.FromMinutes(1)));

        // The key ring is the root of trust for every cookie and token. Under `aspire run`
        // it stays in the user profile; the container gives it a named volume.
        var keys = services.AddDataProtection().SetApplicationName(AppNames.KeyRing);
        if (config["DataProtection:KeyPath"] is { Length: > 0 } path)
            keys.PersistKeysToFileSystem(new DirectoryInfo(path));
    }
}
