using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MimeKit;
using ReportBuilder.Service.Vspc;

namespace ReportBuilder.Service.Email;

/// <summary>SMTP settings as configured in VSPC (Configuration &gt; Notifications), minus the password VSPC never returns.</summary>
public sealed record VspcSmtpSettings(
    string? ServerAddress,
    string? TlsMode,
    TimeSpan? Timeout,
    string? UserName,
    bool UsesOAuth2,
    string? CertificateHash,
    string? DefaultFrom,
    string? DefaultSenderName)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ServerAddress);
}

public sealed record EmailAttachment(string FilePath, string FileName, string ContentType);

public sealed class EmailSendException : Exception
{
    public EmailSendException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

public sealed class EmailSender
{
    private readonly IVspcCollectionReader _vspc;
    private readonly EmailSettingsStore _store;
    private readonly ILogger<EmailSender> _logger;

    public EmailSender(VspcRestClient vspc, EmailSettingsStore store, ILogger<EmailSender> logger)
        : this((IVspcCollectionReader)vspc, store, logger)
    {
    }

    internal EmailSender(IVspcCollectionReader vspc, EmailSettingsStore store, ILogger<EmailSender> logger)
    {
        _vspc = vspc;
        _store = store;
        _logger = logger;
    }

    public static bool IsValidAddress(string address) =>
        System.Net.Mail.MailAddress.TryCreate(address, out var parsed) && parsed.Address == address && string.IsNullOrEmpty(parsed.DisplayName);

    /// <summary>Reads the current SMTP settings from VSPC, so changes made there apply without touching the plugin.</summary>
    public async Task<VspcSmtpSettings> GetVspcSettingsAsync(CancellationToken ct)
    {
        try
        {
            return await ReadVspcSettingsAsync(ct);
        }
        catch (Exception ex) when (ex is VspcRestException or Grpc.Core.RpcException or System.Net.Http.HttpRequestException or System.Net.Sockets.SocketException)
        {
            // The plugin registry, REST API or network can be briefly unavailable; report it rather than failing the caller.
            throw new EmailSendException($"Unable to read the SMTP settings from VSPC: {ex.Message}", ex);
        }
    }

    private async Task<VspcSmtpSettings> ReadVspcSettingsAsync(CancellationToken ct)
    {
        var provider = (await _vspc.GetAllAsync("/organizations/provider", paged: false, maxRows: 1, ct)).Items.FirstOrDefault();
        var providerUid = provider?["instanceUid"]?.GetValue<string>()
            ?? throw new EmailSendException("Unable to identify the service provider organization in VSPC.");

        var settings = (await _vspc.GetAllAsync($"/organizations/{Uri.EscapeDataString(providerUid)}/configuration/notification", paged: false, maxRows: 1, ct))
            .Items.FirstOrDefault();
        var smtp = settings?["smtp"];

        return new VspcSmtpSettings(
            ServerAddress: Text(smtp?["serverAddress"]),
            TlsMode: Text(smtp?["tlsMode"]),
            Timeout: TimeSpan.TryParse(Text(smtp?["timeout"]), out var timeout) ? timeout : null,
            UserName: Text(smtp?["passwordCredential"]?["userName"]),
            UsesOAuth2: smtp?["oAuth2Credential"] is JsonObject,
            CertificateHash: Text(smtp?["exclusivelyAcceptedCertificateHash"]),
            DefaultFrom: Text(settings?["defaultFrom"]),
            DefaultSenderName: Text(settings?["defaultSenderName"]));
    }

    /// <summary>The server, credentials and sender to use, from VSPC or from the plugin's custom SMTP settings.</summary>
    internal sealed record ResolvedSmtp(
        string Host,
        int Port,
        string? TlsMode,
        TimeSpan? Timeout,
        string? UserName,
        string? Password,
        string? CertificateHash,
        string From,
        string SenderName,
        string Description);

    public static readonly string[] TlsModes = { "auto", "none", "sslOnConnect", "startTls", "startTlsWhenAvailable" };

    /// <summary>
    /// Why a TLS mode can send the SMTP password and reports unencrypted, or null if it always encrypts.
    /// MailKit's "auto" uses SSL on port 465 and otherwise STARTTLS only when the server offers it.
    /// </summary>
    public static string? UnencryptedReason(string? tlsMode, int port) => tlsMode switch
    {
        "none" => "TLS mode 'none' sends the SMTP password and reports unencrypted",
        "startTlsWhenAvailable" => "TLS mode 'startTlsWhenAvailable' falls back to unencrypted delivery when the server doesn't offer STARTTLS, which anyone on the network path can arrange",
        "sslOnConnect" or "startTls" => null,
        _ when port == 465 => null,
        _ => $"TLS mode '{tlsMode ?? "auto"}' on port {port} falls back to unencrypted delivery when the server doesn't offer STARTTLS, which anyone on the network path can arrange",
    };

    /// <summary>The port in a VSPC SMTP address such as smtp://host:587, with the scheme's default if there is none.</summary>
    public static int PortOf(Uri server) =>
        server.Port > 0 ? server.Port : server.Scheme.Equals("smtps", StringComparison.OrdinalIgnoreCase) ? 465 : 25;

    internal async Task<ResolvedSmtp> ResolveAsync(CancellationToken ct)
    {
        var stored = await _store.GetAsync(ct);
        return stored.Source == SmtpSource.Custom ? ResolveCustom(stored.Custom) : await ResolveVspcAsync(stored, ct);
    }

    private ResolvedSmtp ResolveCustom(CustomSmtpSettings custom)
    {
        if (string.IsNullOrWhiteSpace(custom.Host))
        {
            throw new EmailSendException("No custom SMTP server is set. Enter one in Report Builder settings, or switch back to the VSPC SMTP server.");
        }
        if (string.IsNullOrWhiteSpace(custom.From) || !IsValidAddress(custom.From))
        {
            throw new EmailSendException("The custom SMTP server has no valid From address. Set one in Report Builder settings.");
        }
        return new ResolvedSmtp(
            custom.Host, custom.Port, custom.TlsMode, Timeout: TimeSpan.FromSeconds(60), custom.UserName, _store.Unprotect(custom.ProtectedPassword),
            CertificateHash: null, custom.From, custom.SenderName ?? "Report Builder", Description: $"{custom.Host}:{custom.Port}");
    }

    private async Task<ResolvedSmtp> ResolveVspcAsync(StoredEmailSettings stored, CancellationToken ct)
    {
        var smtp = await GetVspcSettingsAsync(ct);
        if (!smtp.IsConfigured)
        {
            throw new EmailSendException("No SMTP server is configured in VSPC. Configure it in Configuration > Notifications, or set a custom SMTP server in Report Builder settings.");
        }
        if (smtp.UsesOAuth2)
        {
            throw new EmailSendException("VSPC signs in to its SMTP server with OAuth 2.0, which Report Builder does not support. Set a custom SMTP server in Report Builder settings instead.");
        }
        if (!Uri.TryCreate(smtp.ServerAddress, UriKind.Absolute, out var server))
        {
            throw new EmailSendException($"The SMTP server address '{smtp.ServerAddress}' configured in VSPC is not valid.");
        }

        var from = stored.From ?? smtp.DefaultFrom;
        if (string.IsNullOrWhiteSpace(from) || !IsValidAddress(from))
        {
            throw new EmailSendException("No sender address is available. Set a default From address in VSPC or in Report Builder settings.");
        }

        // VSPC stores the server as a URI such as smtp://host:587; .NET has no default port for these schemes.
        var port = PortOf(server);
        return new ResolvedSmtp(
            server.Host, port, smtp.TlsMode, smtp.Timeout, smtp.UserName, _store.Unprotect(stored.ProtectedPassword),
            smtp.CertificateHash, from, smtp.DefaultSenderName ?? "Report Builder", Description: smtp.ServerAddress!);
    }

    public async Task SendAsync(IReadOnlyCollection<string> recipients, string subject, string body, EmailAttachment? attachment, CancellationToken ct)
    {
        if (recipients.Count == 0)
        {
            throw new EmailSendException("The report has no email recipients.");
        }

        var smtp = await ResolveAsync(ct);
        if (UnencryptedReason(smtp.TlsMode, smtp.Port) is { } unencrypted)
        {
            _logger.LogWarning("Sending email through {Server} insecurely: {Reason}. Choose STARTTLS or SSL/TLS on connect.", smtp.Description, unencrypted);
        }

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(smtp.SenderName, smtp.From));
        foreach (var recipient in recipients)
        {
            message.To.Add(MailboxAddress.Parse(recipient));
        }
        message.Subject = subject;

        var builder = new BodyBuilder { TextBody = body };
        if (attachment != null)
        {
            await using var stream = File.OpenRead(attachment.FilePath);
            await builder.Attachments.AddAsync(attachment.FileName, stream, ContentType.Parse(attachment.ContentType), ct);
        }
        message.Body = builder.ToMessageBody();

        using var client = new SmtpClient();
        if (smtp.Timeout is { } timeout && timeout > TimeSpan.Zero)
        {
            client.Timeout = (int)Math.Min(int.MaxValue, timeout.TotalMilliseconds);
        }
        client.ServerCertificateValidationCallback = (_, certificate, _, errors) => IsTrusted(certificate, errors, smtp.CertificateHash);

        try
        {
            await client.ConnectAsync(smtp.Host, smtp.Port, MapTlsMode(smtp.TlsMode), ct);
            if (!string.IsNullOrEmpty(smtp.UserName) && !string.IsNullOrEmpty(smtp.Password))
            {
                await client.AuthenticateAsync(smtp.UserName, smtp.Password, ct);
            }
            await client.SendAsync(message, ct);
            await client.DisconnectAsync(quit: true, ct);
        }
        catch (AuthenticationException ex)
        {
            throw new EmailSendException("The SMTP server rejected the sign-in. Check the SMTP user name and password in Report Builder settings.", ex);
        }
        catch (ServiceNotAuthenticatedException ex)
        {
            throw new EmailSendException("The SMTP server requires a sign-in. Enter the SMTP password in Report Builder settings.", ex);
        }
        catch (Exception ex) when (ex is SmtpCommandException or SmtpProtocolException or SslHandshakeException or IOException or System.Net.Sockets.SocketException)
        {
            throw new EmailSendException($"Unable to send email through {smtp.Description}: {ex.Message}", ex);
        }

        _logger.LogInformation("Sent email '{Subject}' to {Count} recipients through {Server}.", subject, recipients.Count, smtp.Description);
    }

    private static SecureSocketOptions MapTlsMode(string? tlsMode) => tlsMode switch
    {
        "none" => SecureSocketOptions.None,
        "sslOnConnect" => SecureSocketOptions.SslOnConnect,
        "startTls" => SecureSocketOptions.StartTls,
        "startTlsWhenAvailable" => SecureSocketOptions.StartTlsWhenAvailable,
        _ => SecureSocketOptions.Auto,
    };

    // VSPC can pin a self-signed SMTP certificate by hash ("<algorithm>:<hex>"); honor the same pin.
    internal static bool IsTrusted(X509Certificate? certificate, SslPolicyErrors errors, string? pinnedHash)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }
        if (certificate == null || string.IsNullOrWhiteSpace(pinnedHash))
        {
            return false;
        }

        var parts = pinnedHash.Split(':', 2);
        var (algorithm, expected) = parts.Length == 2 ? (parts[0], parts[1]) : ("sha1", parts[0]);
        HashAlgorithmName name = algorithm.ToLowerInvariant().Replace("-", string.Empty) switch
        {
            "sha256" => HashAlgorithmName.SHA256,
            "sha384" => HashAlgorithmName.SHA384,
            "sha512" => HashAlgorithmName.SHA512,
            "sha1" => HashAlgorithmName.SHA1,
            _ => default,
        };
        if (name == default)
        {
            return false;
        }

        var actual = Convert.ToHexString(new X509Certificate2(certificate).GetCertHash(name));
        return string.Equals(actual, expected.Replace(":", string.Empty).Replace("-", string.Empty), StringComparison.OrdinalIgnoreCase);
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;
}
