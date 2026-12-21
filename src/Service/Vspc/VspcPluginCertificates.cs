using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;

namespace ReportBuilder.Service.Vspc;

/// <summary>
/// Certificates for the plugin's connections to VSPC. VSPC 9.4 writes vspc_communication.p12 (the certificate issued to
/// this plugin package, which the registry requires the plugin to present) and vspc_communication.cer (the registry's
/// certificate, trusted exactly) next to the service executable; these come first. VSPC_CERT_THUMBPRINT is the thumbprint of the VSPC portal's TLS
/// certificate (in LocalMachine\My); a server presenting exactly that certificate is trusted. VSPC 9.4's registry requires
/// a client certificate: one with a private key found in the plugin's data root (VSPC_PLUGIN_DATA_ROOT) is presented,
/// otherwise the VSPC_CERT_THUMBPRINT certificate. Certificate files named in VSPC_CERTIFICATE_FILE_NAME /
/// VSPC_SERVER_CERTIFICATE_FILE_NAME (PEM, DER or PFX without a password) are also accepted, if VSPC ever sets them: a
/// key-bearing certificate there is presented as the client certificate. VSPC 9.4's plugin registry certificate
/// ("CN=VSPC Plugin gRPC") is handled separately, by the loopback rule in VspcHttpHandlerFactory.
/// </summary>
public sealed class VspcPluginCertificates
{
    public const string ThumbprintVariable = "VSPC_CERT_THUMBPRINT";
    public const string ClientCertificateVariable = "VSPC_CERTIFICATE_FILE_NAME";
    public const string ServerCertificateVariable = "VSPC_SERVER_CERTIFICATE_FILE_NAME";
    public const string DataRootVariable = "VSPC_PLUGIN_DATA_ROOT";
    private static readonly string[] CertificateExtensions = { ".pfx", ".p12", ".pem", ".crt", ".cer", ".der" };

    /// <summary>Finds a certificate by thumbprint; returns it and where it was found.</summary>
    public delegate (X509Certificate2? Certificate, string? Location) CertificateFinder(string thumbprint);

    private static readonly Lazy<VspcPluginCertificates> FromEnvironment = new(() => Load(
        Environment.GetEnvironmentVariable(ClientCertificateVariable),
        Environment.GetEnvironmentVariable(ServerCertificateVariable),
        Environment.GetEnvironmentVariable(ThumbprintVariable),
        dataRoot: Environment.GetEnvironmentVariable(DataRootVariable),
        serviceDirectory: AppContext.BaseDirectory));

    /// <summary>
    /// The certificate (with private key) VSPC 9.4 issues to the plugin package for talking to VSPC, written next to the
    /// service executable. The registry refuses any other client certificate.
    /// </summary>
    public const string VspcClientCertificateFile = "vspc_communication.p12";

    /// <summary>The plugin registry's certificate ("CN=VSPC Plugin gRPC"), written next to the service executable.</summary>
    public const string RegistryCertificateFile = "vspc_communication.cer";

    /// <summary>
    /// The plugin service's own identity for Plugin Agent connections (self-signed "CN=Veeam Software"). VSPC refuses it
    /// for registration, so it is only logged, never presented to VSPC.
    /// </summary>
    public const string AgentServiceCertificateFile = "service_communication.p12";

    private VspcPluginCertificates(X509Certificate2? clientCertificate, IReadOnlyList<X509Certificate2> trusted, string? pinnedThumbprint, IReadOnlyList<string> notes)
    {
        ClientCertificate = clientCertificate;
        TrustedCertificates = trusted;
        PinnedThumbprint = pinnedThumbprint;
        Notes = notes;
    }

    /// <summary>The certificates from this process's environment, loaded once.</summary>
    public static VspcPluginCertificates Current => FromEnvironment.Value;

    /// <summary>Certificate (with private key) the plugin presents to VSPC, or null if VSPC supplied none.</summary>
    public X509Certificate2? ClientCertificate { get; }

    /// <summary>Certificates VSPC supplied, trusted (as themselves or as roots) for connections to VSPC.</summary>
    public IReadOnlyList<X509Certificate2> TrustedCertificates { get; }

    /// <summary>VSPC_CERT_THUMBPRINT, normalized; a server certificate with this thumbprint is trusted.</summary>
    public string? PinnedThumbprint { get; }

    /// <summary>What was found, for the startup log. Never contains key material.</summary>
    public IReadOnlyList<string> Notes { get; }

    public static VspcPluginCertificates Load(
        string? clientPath,
        string? serverPath,
        string? thumbprint = null,
        CertificateFinder? finder = null,
        string? dataRoot = null,
        string? serviceDirectory = null)
    {
        X509Certificate2? thumbprintCertificate = null;
        var notes = new List<string>();
        var trusted = new List<X509Certificate2>();
        X509Certificate2? client = null;

        void Trust(X509Certificate2 certificate)
        {
            if (!trusted.Any(t => t.Thumbprint == certificate.Thumbprint))
            {
                trusted.Add(certificate);
            }
        }

        string Describe(X509Certificate2 c) =>
            $"{c.Subject} | issuer {c.Issuer} | thumbprint {c.Thumbprint} | private key: {(c.HasPrivateKey ? (CanUsePrivateKey(c) ? "yes" : "yes, but not accessible") : "no")} | expires {c.NotAfter:yyyy-MM-dd}";

        // VSPC 9.4 writes the plugin's certificates into the folder the service runs from. "<party>_communication" is the
        // certificate for talking to that party: vspc_communication.p12 is the plugin's certificate for VSPC (presented),
        // vspc_communication.cer the registry's certificate (trusted). service_communication.p12 is for Plugin Agents.
        if (!string.IsNullOrWhiteSpace(serviceDirectory))
        {
            foreach (var (file, role) in new[] { (VspcClientCertificateFile, "client"), (RegistryCertificateFile, "trust"), (AgentServiceCertificateFile, "log") })
            {
                var path = Path.Combine(serviceDirectory, file);
                var isClient = role == "client";
                if (!File.Exists(path))
                {
                    notes.Add($"{Path.GetFileName(path)} is not in '{serviceDirectory}'.");
                    continue;
                }
                try
                {
                    foreach (var certificate in ReadFile(path))
                    {
                        notes.Add($"{file}: {Describe(certificate)}{(role == "log" ? " (for Plugin Agents; not presented to VSPC)" : "")}");
                        if (role == "log")
                        {
                            continue;
                        }
                        if (isClient && certificate.HasPrivateKey && CanUsePrivateKey(certificate))
                        {
                            client ??= certificate;
                        }
                        else
                        {
                            // The registry certificate, or the chain shipped with the plugin's certificate.
                            Trust(certificate);
                        }
                    }
                }
                catch (Exception ex)
                {
                    notes.Add($"{Path.GetFileName(path)} could not be read: {ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        // A certificate in a Windows store, named by thumbprint (the VSPC portal's certificate).
        var pinned = NormalizeThumbprint(thumbprint);
        if (pinned == null)
        {
            notes.Add($"{ThumbprintVariable} is not set.");
        }
        else
        {
            var (certificate, location) = (finder ?? FindInStores)(pinned);
            if (certificate == null)
            {
                notes.Add($"{ThumbprintVariable} = {pinned}, but no certificate with that thumbprint was found in the CurrentUser or LocalMachine stores.");
            }
            else
            {
                // Only this exact certificate is trusted, not its issuers. It is presented only if nothing better is found.
                thumbprintCertificate = certificate;
                notes.Add($"{ThumbprintVariable} = {pinned}: found in {location}: {Describe(certificate)}; trusted as itself.");
            }
        }

        // Certificate files, if VSPC ever passes them. The client path is read first, so its key-bearing certificate is preferred.
        foreach (var (variable, path) in new[] { (ClientCertificateVariable, clientPath), (ServerCertificateVariable, serverPath) })
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }
            if (!File.Exists(path))
            {
                notes.Add($"{variable} = '{path}', but the file does not exist.");
                continue;
            }
            try
            {
                var certificates = ReadFile(path);
                notes.Add($"{variable} = '{path}': {certificates.Count} certificate(s).");
                foreach (var certificate in certificates)
                {
                    notes.Add($"  {Describe(certificate)}");
                    Trust(certificate);
                    if (certificate.HasPrivateKey && CanUsePrivateKey(certificate))
                    {
                        client ??= certificate;
                    }
                }
            }
            catch (Exception ex)
            {
                notes.Add($"{variable} = '{path}', but it could not be read: {ex.GetType().Name}: {ex.Message}");
            }
        }

        // The plugin's data root, where VSPC may keep certificates it generates for the plugin.
        if (!string.IsNullOrWhiteSpace(dataRoot))
        {
            if (!Directory.Exists(dataRoot))
            {
                notes.Add($"{DataRootVariable} = '{dataRoot}', but the folder does not exist.");
            }
            else
            {
                var files = Directory.EnumerateFiles(dataRoot, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true })
                    .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}logs{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                    .Take(50)
                    .ToList();
                notes.Add($"{DataRootVariable} = '{dataRoot}': {files.Count} file(s) outside logs{(files.Count == 50 ? " (first 50)" : "")}.");
                foreach (var file in files)
                {
                    notes.Add($"  {Path.GetRelativePath(dataRoot, file)} ({new FileInfo(file).Length} bytes)");
                    if (!CertificateExtensions.Contains(Path.GetExtension(file).ToLowerInvariant()))
                    {
                        continue;
                    }
                    try
                    {
                        foreach (var certificate in ReadFile(file))
                        {
                            notes.Add($"    {Describe(certificate)}");
                            Trust(certificate);
                            if (certificate.HasPrivateKey && CanUsePrivateKey(certificate))
                            {
                                client ??= certificate;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        notes.Add($"    could not be read: {ex.GetType().Name}: {ex.Message}");
                    }
                }
            }
        }

        // VSPC 9.4's registry wants a client certificate; without a better one, present the certificate VSPC named.
        if (client == null && thumbprintCertificate != null && thumbprintCertificate.HasPrivateKey && CanUsePrivateKey(thumbprintCertificate))
        {
            client = thumbprintCertificate;
        }

        notes.Add(client == null
            ? "No client certificate (with a usable private key) is available; the plugin presents none."
            : $"Client certificate presented to VSPC: {client.Subject} ({client.Thumbprint}).");
        return new VspcPluginCertificates(client, trusted, pinned, notes);
    }

    /// <summary>True if <paramref name="certificate"/> is the certificate VSPC named, one VSPC supplied, or chains to one of them.</summary>
    public bool Trusts(X509Certificate2 certificate)
    {
        if (PinnedThumbprint != null && string.Equals(certificate.Thumbprint, PinnedThumbprint, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (TrustedCertificates.Any(t => t.Thumbprint == certificate.Thumbprint))
        {
            return true;
        }
        return TrustedCertificates.Count > 0 && ChainsTo(certificate, TrustedCertificates);
    }

    private static bool ChainsTo(X509Certificate2 leaf, IEnumerable<X509Certificate2> roots)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.CustomTrustStore.AddRange(roots.ToArray());
        return chain.Build(leaf);
    }

    private static (X509Certificate2?, string?) FindInStores(string thumbprint)
    {
        foreach (var location in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
        {
            foreach (var name in new[] { "My", "Root", "TrustedPeople", "CA", "WebHosting" })
            {
                try
                {
                    using var store = new X509Store(name, location);
                    store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                    var found = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false);
                    if (found.Count > 0)
                    {
                        return (found[0], $@"{location}\{name}");
                    }
                }
                catch
                {
                    // A store that doesn't exist or can't be opened by this account.
                }
            }
        }
        return (null, null);
    }

    private static bool CanUsePrivateKey(X509Certificate2 certificate)
    {
        try
        {
            using var rsa = certificate.GetRSAPrivateKey();
            if (rsa != null)
            {
                return true;
            }
            using var ecdsa = certificate.GetECDsaPrivateKey();
            return ecdsa != null;
        }
        catch
        {
            return false;
        }
    }

    private static string? NormalizeThumbprint(string? thumbprint)
    {
        if (string.IsNullOrWhiteSpace(thumbprint))
        {
            return null;
        }
        var hex = new string(thumbprint.Where(Uri.IsHexDigit).ToArray());
        return hex.Length == 40 ? hex.ToUpperInvariant() : thumbprint.Trim();
    }

    private static List<X509Certificate2> ReadFile(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var text = System.Text.Encoding.ASCII.GetString(bytes);

        if (text.Contains("-----BEGIN", StringComparison.Ordinal))
        {
            var collection = new X509Certificate2Collection();
            collection.ImportFromPemFile(path);
            var certificates = collection.Cast<X509Certificate2>().ToList();
            if (text.Contains("PRIVATE KEY-----", StringComparison.Ordinal) && certificates.Count > 0)
            {
                // The key belongs to the first certificate in the file.
                certificates[0] = UsableForTls(X509Certificate2.CreateFromPemFile(path));
            }
            return certificates;
        }

        // DER-encoded certificate, or PKCS#12 (PFX) with no password or an empty one.
        try
        {
            var imported = new X509Certificate2Collection();
            imported.Import(bytes, null, X509KeyStorageFlags.DefaultKeySet);
            return imported.Cast<X509Certificate2>().ToList();
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            var imported = new X509Certificate2Collection();
            imported.Import(bytes, string.Empty, X509KeyStorageFlags.DefaultKeySet);
            return imported.Cast<X509Certificate2>().ToList();
        }
    }

    // On Windows, SChannel can't present a certificate whose key was loaded from PEM (an ephemeral key);
    // a round trip through PKCS#12 gives it a key it can use.
    private static X509Certificate2 UsableForTls(X509Certificate2 certificate)
    {
        if (!OperatingSystem.IsWindows() || !certificate.HasPrivateKey)
        {
            return certificate;
        }
        using (certificate)
        {
            return new X509Certificate2(certificate.Export(X509ContentType.Pkcs12), (string?)null, X509KeyStorageFlags.DefaultKeySet);
        }
    }
}
