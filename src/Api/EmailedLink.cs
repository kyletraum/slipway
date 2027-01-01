using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Slipway.Api;

/// <summary>
/// The secret in a link that is sent by email. It goes after the <c>#</c>, which a browser keeps to itself, so it is in
/// no server's log. The database gets the hash alone.
/// </summary>
public static class EmailedLink
{
    public static string NewSecret() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    /// <summary>No salt and no slow hash: a secret of 256 random bits cannot be guessed from its hash.</summary>
    public static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    /// <summary>At the page's own address, from the settings. The request's Host header is the caller's to choose.</summary>
    public static string To(IConfiguration config, string action, string secret) =>
        $"{AuthServices.PageAddress(config)}/#{action}={secret}";
}
