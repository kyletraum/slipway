namespace Slipway.Domain;

/// <summary>
/// What a person may do. Each has exactly one. Numbered from 1, so a user made without a role has none
/// of these, and the database refuses the row, rather than quietly making somebody a visitor.
/// </summary>
public enum UserRole
{
    /// <summary>Somebody looking at a public demo, with no account of their own. They change nothing.</summary>
    Visitor = 1,
    /// <summary>A person with an account.</summary>
    Member,
    /// <summary>Whoever enrolled with the setup code.</summary>
    Admin,
    /// <summary>A demo's visitor who has confirmed an email address, and may change its data.</summary>
    Guest,
}
