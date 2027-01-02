using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Slipway.Api;
using Slipway.AppHost;
using Slipway.Naming;
using static Slipway.Integration.TestSupport;

namespace Slipway.Integration;

/// <summary>
/// Two real mail servers: a plain one, and one whose certificate nobody vouches for.
/// </summary>
public sealed class MailServers : IAsyncLifetime
{
    public const string Accepted = "somebody@example.com";

    public IContainer Plain { get; } = Server(("MP_SMTP_ALLOWED_RECIPIENTS", "^somebody@example\\.com$")).Build();
    public IContainer Untrusted { get; } = WithOwnCertificate(Server(("MP_SMTP_TLS_CERT", "/tls/cert.pem"), ("MP_SMTP_TLS_KEY", "/tls/key.pem"))).Build();

    static ContainerBuilder Server(params (string Key, string Value)[] settings) =>
        settings.Append(("MP_DISABLE_VERSION_CHECK", "true")).Aggregate(
            new ContainerBuilder(MailboxImage.Reference)
                .WithPortBinding(MailboxImage.SmtpPort, assignRandomHostPort: true)
                .WithPortBinding(MailboxImage.PagePort, assignRandomHostPort: true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(MailboxImage.PagePort).ForPath("/readyz"))),
            (builder, setting) => builder.WithEnvironment(setting.Item1, setting.Item2));

    /// <summary>Made for each run, for the right name, and signed by itself: only the missing trust is wrong with it.</summary>
    static ContainerBuilder WithOwnCertificate(ContainerBuilder server)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return server
            .WithResourceMapping(Encoding.ASCII.GetBytes(certificate.ExportCertificatePem()), FilePath.Of("/tls/cert.pem"))
            .WithResourceMapping(Encoding.ASCII.GetBytes(key.ExportPkcs8PrivateKeyPem()), FilePath.Of("/tls/key.pem"));
    }

    public async ValueTask InitializeAsync() => await Task.WhenAll(Plain.StartAsync(), Untrusted.StartAsync());

    public async ValueTask DisposeAsync()
    {
        await Plain.DisposeAsync();
        await Untrusted.DisposeAsync();
    }
}

public class MailTests(MailServers servers) : IClassFixture<MailServers>
{
    const string From = "app@mail.example.com";

    static ServiceProvider App(LogCapture logs, params (string Key, string Value)[] settings)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => KeyValuePair.Create("Email:" + s.Key, (string?)s.Value))).Build();
        var services = new ServiceCollection().AddSingleton(TimeProvider.System)
            .AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.AddMail(config);
        return services.BuildServiceProvider();
    }

    static (string, string)[] On(IContainer server, string security = "None") =>
    [
        ("Host", server.Hostname), ("Port", server.GetMappedPublicPort(MailboxImage.SmtpPort).ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ("Security", security), ("From", From),
    ];

    static async Task<MailOutcome> SendAsync(ServiceProvider app, string to, string subject = "Invented subject") =>
        await app.GetRequiredService<IMailer>().SendAsync(new(to, subject, "Invented text\n"), Ct);

    static HttpClient Page(IContainer server) =>
        new() { BaseAddress = new($"http://{server.Hostname}:{server.GetMappedPublicPort(MailboxImage.PagePort)}") };

    static async Task<JsonElement[]> ReceivedAsync(IContainer server, string subject)
    {
        using var page = Page(server);
        var all = await page.GetFromJsonAsync<JsonElement>("/api/v1/messages", Ct);
        return [.. all.GetProperty("messages").EnumerateArray().Where(m => m.GetProperty("Subject").GetString() == subject)];
    }

    [Fact]
    public async Task An_email_arrives_and_does_not_name_the_machine()
    {
        await using var app = App(new(), On(servers.Plain));
        var subject = $"Invented {Guid.NewGuid():N} – ünïcode";

        Assert.Equal(MailOutcome.Sent, await SendAsync(app, MailServers.Accepted, subject));

        var id = Assert.Single(await ReceivedAsync(servers.Plain, subject)).GetProperty("ID").GetString();
        using var page = Page(servers.Plain);
        var message = await page.GetFromJsonAsync<JsonElement>($"/api/v1/message/{id}", Ct);
        Assert.Equal(MailServers.Accepted, message.GetProperty("To")[0].GetProperty("Address").GetString());
        Assert.Equal(From, message.GetProperty("From").GetProperty("Address").GetString());
        Assert.Equal(AppNames.Title, message.GetProperty("From").GetProperty("Name").GetString());
        Assert.Equal("Invented text", message.GetProperty("Text").GetString()!.Trim());

        var raw = await page.GetStringAsync($"/api/v1/message/{id}/raw", Ct);
        Assert.Contains("Auto-Submitted: auto-generated", raw);
        Assert.Matches("Message-I[Dd]: <[^@>]+@mail\\.example\\.com>", raw);
        // The name this machine gave the server, which writes it into the first line.
        Assert.Matches("Received: from mail\\.example\\.com ", raw);
        Assert.DoesNotContain(Environment.MachineName, raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Reply-To:", raw);
    }

    [Fact]
    public async Task An_answer_goes_to_the_address_set_for_it()
    {
        await using var app = App(new(), [.. On(servers.Plain), ("ReplyTo", "answers@example.com")]);
        var subject = $"Invented {Guid.NewGuid():N}";

        Assert.Equal(MailOutcome.Sent, await SendAsync(app, MailServers.Accepted, subject));

        var id = Assert.Single(await ReceivedAsync(servers.Plain, subject)).GetProperty("ID").GetString();
        using var page = Page(servers.Plain);
        var message = await page.GetFromJsonAsync<JsonElement>($"/api/v1/message/{id}", Ct);
        Assert.Equal("answers@example.com", Assert.Single(message.GetProperty("ReplyTo").EnumerateArray()).GetProperty("Address").GetString());
        Assert.Equal(From, message.GetProperty("From").GetProperty("Address").GetString());
    }

    [Fact]
    public async Task With_no_mail_server_the_app_sends_nothing_and_says_so()
    {
        await using var app = App(new());
        Assert.False(app.GetRequiredService<IMailer>().IsOn);
        Assert.Equal(MailOutcome.Off, await SendAsync(app, MailServers.Accepted));
    }

    /// <summary>A server repeats the address in its answer, so the log must not repeat the answer.</summary>
    [Theory]
    [InlineData(550, MailOutcome.Refused)]
    [InlineData(451, MailOutcome.Failed)]
    public async Task No_log_line_holds_the_address_when_the_server_repeats_it(int code, MailOutcome expected)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = RefuseRecipientAsync(listener, code);
        var logs = new LogCapture();
        await using var app = App(logs, ("Host", "127.0.0.1"), ("Port", $"{((IPEndPoint)listener.LocalEndpoint).Port}"), ("Security", "None"), ("From", From));

        Assert.Equal(expected, await SendAsync(app, "private.person@example.org"));

        Assert.Contains("private.person@example.org", await server); // or the test would prove nothing
        Assert.Contains($"(SMTP {code})", Assert.Single(logs.Entries, e => e.Category.EndsWith("SmtpMailer", StringComparison.Ordinal)).Text);
        Assert.DoesNotContain(logs.Entries, e => e.Text.Contains("private.person", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>One conversation, as far as the recipient, whom it refuses by name as many servers do. Returns the refusal.</summary>
    static async Task<string> RefuseRecipientAsync(TcpListener listener, int code)
    {
        using var connection = await listener.AcceptTcpClientAsync(Ct);
        using var reader = new StreamReader(connection.GetStream(), Encoding.ASCII);
        await using var writer = new StreamWriter(connection.GetStream(), Encoding.ASCII) { AutoFlush = true, NewLine = "\r\n" };
        await writer.WriteLineAsync("220 ready");
        while (await reader.ReadLineAsync(Ct) is { } line)
        {
            if (line.StartsWith("RCPT TO:", StringComparison.OrdinalIgnoreCase))
            {
                var refusal = $"{code} {line["RCPT TO:".Length..]} is not accepted";
                await writer.WriteLineAsync(refusal);
                return refusal;
            }
            await writer.WriteLineAsync("250 ok");
        }
        return "";
    }

    [Fact]
    public async Task An_address_that_the_server_refuses_is_reported_as_refused()
    {
        await using var app = App(new(), On(servers.Plain));
        Assert.Equal(MailOutcome.Refused, await SendAsync(app, "other@example.com"));
    }

    /// <summary>Somebody between the app and the server can hide that it offers encryption, or answer in its place.</summary>
    [Fact]
    public async Task Nothing_is_sent_without_encryption_or_to_a_server_nobody_vouches_for()
    {
        var subject = $"Invented {Guid.NewGuid():N}";
        await using (var plain = App(new(), On(servers.Plain, "StartTls")))
            Assert.Equal(MailOutcome.Failed, await SendAsync(plain, MailServers.Accepted, subject));
        var logs = new LogCapture();
        await using (var untrusted = App(logs, On(servers.Untrusted, "StartTls")))
            Assert.Equal(MailOutcome.Failed, await SendAsync(untrusted, MailServers.Accepted, subject));
        Assert.Contains(logs.Entries, e => e.Text.Contains(nameof(SslHandshakeException)));

        Assert.Empty(await ReceivedAsync(servers.Plain, subject));
        Assert.Empty(await ReceivedAsync(servers.Untrusted, subject));
    }

    [Fact]
    public async Task A_server_that_never_answers_is_given_up_on()
    {
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        var port = ((IPEndPoint)silent.LocalEndpoint).Port;
        await using var app = App(new(), ("Host", "127.0.0.1"), ("Port", $"{port}"), ("Security", "None"), ("From", From), ("Timeout", "00:00:01"));

        Assert.Equal(MailOutcome.Failed, await SendAsync(app, MailServers.Accepted).WaitAsync(TimeSpan.FromSeconds(10), Ct));
    }

    [Theory]
    [InlineData("")]
    [InlineData("nobody")]
    [InlineData("@example.com")]
    [InlineData("somebody@")]
    [InlineData("Some Body <somebody@example.com>")]
    [InlineData("somebody@example.com, other@example.com")]
    [InlineData("somebody@example.com\r\nBcc: other@example.com")]
    [InlineData("somebody@example.com\nRCPT TO:<other@example.com>")]
    public async Task Only_one_bare_address_is_accepted(string to)
    {
        Assert.False(Mail.IsAddress(to));
        await using var app = App(new(), On(servers.Plain));
        Assert.Equal(MailOutcome.Refused, await SendAsync(app, to));
    }

    [Fact]
    public async Task A_subject_cannot_add_a_header()
    {
        await using var app = App(new(), On(servers.Plain));
        var mark = Guid.NewGuid().ToString("N");
        await SendAsync(app, MailServers.Accepted, $"{mark}\r\nX-Added: yes");

        using var page = Page(servers.Plain);
        var all = await page.GetFromJsonAsync<JsonElement>("/api/v1/messages", Ct);
        var message = Assert.Single(all.GetProperty("messages").EnumerateArray(), m => m.GetProperty("Subject").GetString()!.Contains(mark));
        Assert.DoesNotContain("\nX-Added:", await page.GetStringAsync($"/api/v1/message/{message.GetProperty("ID").GetString()}/raw", Ct));
    }

    [Theory]
    [InlineData("Email:From", "Host: smtp.example.com")]
    [InlineData("Email:From", "Host: smtp.example.com", "From: Some Body <app@example.com>")]
    [InlineData("Email:ReplyTo", "Host: smtp.example.com", "From: app@example.com", "ReplyTo: Some Body <answers@example.com>")]
    [InlineData("unencrypted", "Host: smtp.example.com", "From: app@example.com", "Security: None", "Password: invented")]
    public async Task Settings_that_cannot_work_or_would_leak_the_password_are_refused(string says, params string[] settings)
    {
        await using var app = App(new(), [.. settings.Select(s => s.Split(": ")).Select(s => (s[0], s[1]))]);

        Assert.Contains(says, Assert.Throws<OptionsValidationException>(() => app.GetRequiredService<IStartupValidator>().Validate()).Message);
        // And the command that tries the settings says so, and does not crash.
        var output = new StringWriter();
        Assert.Equal(1, await MailTest.RunAsync(MailServers.Accepted, app.GetRequiredService<IMailer>(), output, Ct));
        Assert.Contains(says, output.ToString());
    }

    [Fact]
    public async Task The_command_sends_one_email_and_says_how_it_went()
    {
        Assert.Equal(MailServers.Accepted, MailTest.AddressFrom(["test-email", MailServers.Accepted]));
        Assert.Null(MailTest.AddressFrom([]));
        var output = new StringWriter();
        await using (var on = App(new(), On(servers.Plain)))
            Assert.Equal(0, await MailTest.RunAsync(MailServers.Accepted, on.GetRequiredService<IMailer>(), output, Ct));
        Assert.StartsWith("Sent.", output.ToString());
        Assert.NotEmpty(await ReceivedAsync(servers.Plain, $"A test from {AppNames.Title}"));

        await using var off = App(new());
        Assert.Equal(1, await MailTest.RunAsync(MailServers.Accepted, off.GetRequiredService<IMailer>(), output, Ct));
        Assert.Contains("sends no email", output.ToString());
    }
}
