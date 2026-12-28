using Microsoft.AspNetCore.Identity;
using Slipway.Domain;

namespace Slipway.Infrastructure;

/// <summary>
/// Identity's user, with a role. A column rather than Identity's role tables: a person has exactly
/// one, and the database holds that.
/// </summary>
public class SlipwayUser : IdentityUser
{
    public UserRole Role { get; set; }
}
