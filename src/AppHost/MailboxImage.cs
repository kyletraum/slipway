namespace Slipway.AppHost;

/// <summary>
/// The local mailbox, Mailpit, pinned by digest as PostgreSQL is. It takes every email the app sends during
/// development and shows it on a page. It delivers nothing. The Integration project links this file.
/// </summary>
public static class MailboxImage
{
    public const string Repository = "axllent/mailpit";
    public const string Tag = "v1.35.1";
    public const string Sha256 = "1f1a10999bb1ff72519f4d2693b1e08d878dd90f3beeb6abb5ecf1889f960721";
    public const string Reference = Repository + ":" + Tag + "@sha256:" + Sha256;

    public const int SmtpPort = 1025, PagePort = 8025;
}
