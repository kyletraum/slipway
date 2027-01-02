using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using MimeKit.Utils;
using Slipway.Domain;
using Slipway.Naming;

namespace Slipway.Api;

/// <summary>What the app sends: plain text, to one address.</summary>
public sealed record MailMessage(string To, string Subject, string Text);

/// <summary>Off: this copy sends no email. Refused: the address is not one, or its server will not take it. Failed: try again later.</summary>
public enum MailOutcome { Sent, Off, Refused, Failed }

/// <summary>Every email leaves through here. It never throws because of the mail server: the caller says what the person should do.</summary>
public interface IMailer
{
    /// <summary>Whether this copy can send email at all. A page offers nothing that needs it otherwise.</summary>
    bool IsOn { get; }

    Task<MailOutcome> SendAsync(MailMessage message, CancellationToken ct = default);
}

/// <summary>
/// The mail server, from the settings under <c>Email</c>. Any provider that takes SMTP will do, and nearly all of
/// them do. With no host the app sends no email, which is right for an app that one person uses.
/// </summary>
public sealed class MailSettings
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;

    /// <summary>The first two refuse to go on without encryption. None is for a mailbox on the same machine.</summary>
    public MailSecurity Security { get; set; } = MailSecurity.StartTls;
    public string UserName { get; set; } = "";
    public string Password { get; set; } = "";

    /// <summary>The address the app sends from, which the provider must have been told about.</summary>
    public string From { get; set; } = "";

    /// <summary>Where an answer goes, if not to <see cref="From"/>, which often has no mailbox. May be empty.</summary>
    public string ReplyTo { get; set; } = "";

    /// <summary>Long enough for a slow server, and short enough for a person who waits for the page.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);

    public bool IsOn => Host.Length > 0;
}

public enum MailSecurity { StartTls, Tls, None }

public static class Mail
{
    public static void AddMail(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<MailSettings>().Bind(config.GetSection("Email"))
            .Validate(s => !s.IsOn || IsAddress(s.From), "Email:From must be the address that the app sends from.")
            .Validate(s => !s.IsOn || s.ReplyTo.Length == 0 || IsAddress(s.ReplyTo), "Email:ReplyTo must be one address, or empty.")
            .Validate(s => !s.IsOn || s.Security != MailSecurity.None || s.Password.Length == 0,
                "Email:Security is None, which would send Email:Password unencrypted. Use StartTls or Tls.")
            .ValidateOnStart();
        services.AddSingleton<IMailer, SmtpMailer>();
    }

    /// <summary>
    /// One bare address, and nothing around it: no name, no second address, and no line break that could start a
    /// header or a command of its own.
    /// </summary>
    public static bool IsAddress(string? text) =>
        text is { Length: > 2 and <= PersonAddress.MaxLength }
        && !text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '"' or '<' or '>' or '(' or ')' or ',' or ';')
        && text.IndexOf('@') is > 0 and var at && at == text.LastIndexOf('@') && at < text.Length - 1
        && MailboxAddress.TryParse(text, out var parsed) && parsed.Address == text;
}

/// <remarks>
/// A log line names the kind of failure and the server's code. Never the address, and not the exception either: a server
/// repeats the address in its answer, and that is the exception's message.
/// </remarks>
sealed partial class SmtpMailer(IOptions<MailSettings> settings, TimeProvider clock, ILogger<SmtpMailer> logger) : IMailer
{
    public bool IsOn => settings.Value.IsOn;

    public async Task<MailOutcome> SendAsync(MailMessage message, CancellationToken ct = default)
    {
        var server = settings.Value;
        if (!server.IsOn)
            return MailOutcome.Off;
        if (!Mail.IsAddress(message.To))
            return MailOutcome.Refused;

        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(server.Timeout);
        try
        {
            using var mime = Compose(message, server);
            // The sender's domain, and not this machine's name, which the library would give to the server.
            using var client = new SmtpClient { LocalDomain = Domain(server) };
            await client.ConnectAsync(server.Host, server.Port, server.Security switch
            {
                MailSecurity.Tls => SecureSocketOptions.SslOnConnect,
                MailSecurity.None => SecureSocketOptions.None,
                _ => SecureSocketOptions.StartTls, // not StartTlsWhenAvailable, which somebody in between can turn off
            }, patience.Token);
            if (server.UserName.Length > 0)
                await client.AuthenticateAsync(server.UserName, server.Password, patience.Token);
            await client.SendAsync(new SmtpSendRequest(mime), patience.Token);
            try { await client.DisconnectAsync(quit: true, patience.Token); }
            catch (Exception) when (!ct.IsCancellationRequested) { } // the server has the message already
            return MailOutcome.Sent;
        }
        // The address itself is refused for good. Any other answer is about the server or its settings.
        catch (SmtpCommandException e) when (e.ErrorCode == SmtpErrorCode.RecipientNotAccepted && (int)e.StatusCode >= 500)
        {
            LogRefused((int)e.StatusCode);
            return MailOutcome.Refused;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            LogFailed(e.GetType().Name, e is SmtpCommandException answered ? (int)answered.StatusCode : 0);
            return MailOutcome.Failed;
        }
    }

    MimeMessage Compose(MailMessage message, MailSettings server)
    {
        var mime = new MimeMessage
        {
            Subject = message.Subject,
            Date = clock.GetUtcNow(),
            MessageId = MimeUtils.GenerateMessageId(Domain(server)),
            Body = new TextPart("plain") { Text = message.Text },
        };
        mime.From.Add(new MailboxAddress(AppNames.Title, server.From));
        if (server.ReplyTo.Length > 0)
            mime.ReplyTo.Add(new MailboxAddress(null, server.ReplyTo));
        mime.To.Add(new MailboxAddress(null, message.To));
        // Asks a mailbox not to answer by itself, as an out-of-office message does.
        mime.Headers.Add(HeaderId.AutoSubmitted, "auto-generated");
        return mime;
    }

    static string Domain(MailSettings server) => server.From[(server.From.IndexOf('@') + 1)..];

    [LoggerMessage(LogLevel.Information, "An email was refused: the address is not accepted (SMTP {Code}).")]
    partial void LogRefused(int code);

    [LoggerMessage(LogLevel.Warning, "An email was not sent: {Reason} (SMTP {Code}).")]
    partial void LogFailed(string reason, int code);
}

/// <summary>
/// Tries the mail server's settings, from the host:
///
///     docker compose run --rm api test-email somebody@example.com
/// </summary>
public static class MailTest
{
    public const string Command = "test-email";

    public static string? AddressFrom(string[] args) => args is [Command, var address] ? address : null;

    public static async Task<int> RunAsync(string address, IMailer mailer, TextWriter output, CancellationToken ct = default)
    {
        MailOutcome outcome;
        try
        {
            outcome = await mailer.SendAsync(new(address, $"A test from {AppNames.Title}", $"{AppNames.Title} can send email.\n"), ct);
        }
        catch (OptionsValidationException e)
        {
            output.WriteLine(e.Message);
            return 1;
        }
        output.WriteLine(outcome switch
        {
            MailOutcome.Sent => "Sent. If it does not arrive, look in the spam folder.",
            MailOutcome.Off => "This copy sends no email, because Email__Host is not set.",
            MailOutcome.Refused => "Not sent: that is not an address, or its server does not accept it.",
            _ => "Not sent: the mail server did not answer, or refused these settings. The log line says which.",
        });
        return outcome == MailOutcome.Sent ? 0 : 1;
    }
}
