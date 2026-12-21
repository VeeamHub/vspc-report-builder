using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ReportBuilder.Service.Vspc;

internal static class VspcHttpHandlerFactory
{
    /// <summary>Receives one-off diagnostics about TLS handshakes with VSPC (set to the service log at startup).</summary>
    public static Action<string>? Diagnostics { get; set; }

    private static readonly ConcurrentDictionary<string, bool> Reported = new();

    private static void ReportOnce(string key, Func<string> message)
    {
        if (Diagnostics != null && Reported.TryAdd(key, true))
        {
            Diagnostics(message());
        }
    }

    /// <summary>
    /// Handler for connections to VSPC. A server certificate is accepted if it passes standard validation, matches the
    /// SHA-1 hash VSPC reported as trusted for the endpoint, is (or chains to) a certificate VSPC told the plugin to
    /// trust, or is VSPC 9.4's plugin registry certificate on a loopback connection (see <see cref="IsVspcLoopbackCertificate"/>).
    /// With <paramref name="presentClientCertificate"/>, a client certificate VSPC supplied as a file is presented.
    /// </summary>
    public static HttpMessageHandler Create(string? trustedCertificateHash, bool presentClientCertificate = false, VspcPluginCertificates? certificates = null)
    {
        certificates ??= VspcPluginCertificates.Current;
        var trustedHash = Normalize(trustedCertificateHash);
        var sslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (sender, certificate, chain, errors) => IsTrusted(
                certificate as X509Certificate2 ?? (certificate == null ? null : new X509Certificate2(certificate)),
                errors, trustedHash, certificates, TargetHost(sender), chain),
        };
        if (presentClientCertificate)
        {
            var client = certificates.ClientCertificate;
            if (client != null)
            {
                sslOptions.ClientCertificates = new X509CertificateCollection { client };
            }
            // Also records what the server asks for, so a refused handshake can be diagnosed from the log.
            sslOptions.LocalCertificateSelectionCallback = (_, targetHost, _, _, acceptableIssuers) =>
            {
                ReportOnce("select:" + targetHost, () =>
                    $"Client certificate requested by {targetHost}; acceptable issuers: "
                    + (acceptableIssuers.Length == 0 ? "(any)" : string.Join("; ", acceptableIssuers))
                    + $". Presenting: {(client == null ? "none" : $"{client.Subject} ({client.Thumbprint})")}.");
                return client!;
            };
        }

        return new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            SslOptions = sslOptions,
        };
    }

    internal static bool IsTrusted(
        X509Certificate2? certificate,
        SslPolicyErrors errors,
        string? normalizedTrustedHash,
        VspcPluginCertificates certificates,
        string? targetHost = null,
        X509Chain? chain = null)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }
        if (certificate == null)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(normalizedTrustedHash))
        {
            var hash = certificate.GetCertHash(HashAlgorithmName.SHA1);
            if (string.Equals(Convert.ToHexString(hash), normalizedTrustedHash, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Normalize(Convert.ToBase64String(hash)), normalizedTrustedHash, StringComparison.Ordinal))
            {
                return true;
            }
        }

        // Past this point only the chain may fail, never the host name.
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            return false;
        }
        if (certificates.Trusts(certificate))
        {
            return true;
        }
        if (IsVspcLoopbackCertificate(certificate, errors, targetHost, chain))
        {
            ReportOnce("loopback:" + certificate.Thumbprint, () =>
                $"Accepted the VSPC registry certificate {certificate.Subject} ({certificate.Thumbprint}) on loopback host {targetHost}.");
            return true;
        }
        return false;
    }

    /// <summary>Subject of the self-signed certificate VSPC 9.4 generates for its plugin registry.</summary>
    internal const string RegistryCertificateSubject = "CN=VSPC Plugin gRPC";

    /// <summary>
    /// VSPC 9.4's plugin registry serves a self-signed "CN=VSPC Plugin gRPC" certificate, valid only for localhost,
    /// 127.0.0.1 and ::1, and gives plugins no way to verify it (no thumbprint, file or trusted store). It is accepted
    /// only on a loopback connection, only if it is that self-signed certificate, valid for the host, and its sole chain
    /// problem is the untrusted self-signed root (so it is in date and otherwise sound). Traffic stays encrypted; the only
    /// exposure is another program on the VSPC server itself.
    /// </summary>
    internal static bool IsVspcLoopbackCertificate(X509Certificate2 certificate, SslPolicyErrors errors, string? targetHost, X509Chain? chain)
    {
        if (string.IsNullOrEmpty(targetHost) || !IsLoopback(targetHost) || errors != SslPolicyErrors.RemoteCertificateChainErrors)
        {
            return false;
        }
        if (certificate.Subject != RegistryCertificateSubject || certificate.Issuer != RegistryCertificateSubject)
        {
            return false;
        }
        var now = DateTime.Now;
        if (now < certificate.NotBefore || now > certificate.NotAfter)
        {
            return false;
        }
        // A chain that came with the handshake must fail for the self-signed root alone.
        return chain == null || chain.ChainStatus.All(s => s.Status is X509ChainStatusFlags.UntrustedRoot or X509ChainStatusFlags.NoError);
    }

    // In SocketsHttpHandler's SslOptions the callback's sender is the SslStream, which knows the host the handshake is for.
    private static string? TargetHost(object? sender) => sender switch
    {
        SslStream stream => stream.TargetHostName,
        HttpRequestMessage request => request.RequestUri?.Host,
        _ => null,
    };

    private static bool IsLoopback(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));

    internal static string? Normalize(string? hash)
    {
        if (string.IsNullOrWhiteSpace(hash))
        {
            return null;
        }

        var trimmed = hash.Trim();
        var hexCandidate = new string(trimmed.Where(c => c != ':' && c != '-' && c != ' ').ToArray());
        return hexCandidate.Length == 40 && hexCandidate.All(Uri.IsHexDigit) ? hexCandidate.ToUpperInvariant() : trimmed;
    }
}
