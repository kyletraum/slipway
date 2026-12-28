using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Slipway.Domain;
using Slipway.Infrastructure;

namespace Slipway.Api;

/// <summary>
/// Who may call an endpoint. Each names its roles, and one that names none is for the admin alone, so
/// forgetting costs access rather than giving it away.
/// </summary>
static class Access
{
    /// <summary>For an endpoint about the caller's own session. Still a session: not anonymous.</summary>
    public static readonly UserRole[] AnyRole = Enum.GetValues<UserRole>();

    public static readonly AuthorizationPolicy AdminOnly = PolicyFor(UserRole.Admin);

    /// <summary>On an endpoint inside a group that also names roles, both must hold: it can only narrow.</summary>
    public static TBuilder AllowRoles<TBuilder>(this TBuilder endpoints, params UserRole[] roles) where TBuilder : IEndpointConventionBuilder =>
        endpoints.RequireAuthorization(PolicyFor(roles));

    static AuthorizationPolicy PolicyFor(params UserRole[] roles) =>
        new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireRole(roles.Select(r => r.ToString())).Build();
}

/// <summary>
/// Puts the role in the session cookie. Identity makes the principal again at each check of the security
/// stamp, so a changed role, or a cookie older than roles, is put right within that interval.
/// </summary>
sealed class RoleClaims(UserManager<SlipwayUser> users, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<SlipwayUser>(users, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(SlipwayUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(identity.RoleClaimType, user.Role.ToString()));
        return identity;
    }
}
