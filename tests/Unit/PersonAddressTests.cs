using System.Globalization;
using Slipway.Domain;

namespace Slipway.Unit;

public class PersonAddressTests
{
    /// <summary>In Turkish the small form of I has no dot, and INFO@ and info@ would be two addresses on such a server.</summary>
    [Theory]
    [InlineData("en-US")]
    [InlineData("tr-TR")]
    public void Case_does_not_make_another_address_in_any_language(string culture)
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            Assert.Equal("info@example.com", PersonAddress.Normalize("INFO@Example.com"));
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    /// <summary>Some providers ignore dots and what follows a +, and others do not. Guessing would join two people.</summary>
    [Theory]
    [InlineData("some.body@example.com", "somebody@example.com")]
    [InlineData("somebody+app@example.com", "somebody@example.com")]
    public void Anything_else_does(string one, string other) =>
        Assert.NotEqual(PersonAddress.Normalize(one), PersonAddress.Normalize(other));

    /// <summary>What somebody has just typed is not confirmed, not the main one, and has no link yet.</summary>
    [Fact]
    public void A_new_one_counts_for_nothing()
    {
        var added = new PersonAddress { UserId = "u", Address = "Info@example.com", Normalized = "info@example.com" };
        Assert.Equal((null, false, null, null), (added.ConfirmedAt, added.IsMain, added.LinkSha256, added.LinkExpiresAt));
    }
}
