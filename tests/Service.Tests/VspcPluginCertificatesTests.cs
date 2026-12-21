using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ReportBuilder.Service.Vspc;
using Xunit;

namespace ReportBuilder.Service.Tests;

/// <summary>VSPC 9.4 serves the plugin registry over TLS with a self-signed certificate and requires a client certificate.</summary>
public class VspcPluginCertificatesTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("vspc-certs-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    // Like VSPC's "CN=VSPC Plugin gRPC": self-signed, for localhost and the loopback addresses.
    private static X509Certificate2 SelfSigned(string subject, bool server)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (server)
        {
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("localhost");
            san.AddIpAddress(IPAddress.Loopback);
            san.AddIpAddress(IPAddress.IPv6Loopback);
            request.CertificateExtensions.Add(san.Build());
        }
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid(server ? "1.3.6.1.5.5.7.3.1" : "1.3.6.1.5.5.7.3.2") }, false));
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        // Round trip through PKCS#12 so the key is usable for TLS on every OS, keeping it exportable for the file helpers.
        return new X509Certificate2(created.Export(X509ContentType.Pkcs12), (string?)null, X509KeyStorageFlags.Exportable);
    }

    private string WritePem(X509Certificate2 certificate, bool withKey)
    {
        var path = Path.Combine(_directory, Guid.NewGuid() + ".pem");
        var pem = certificate.ExportCertificatePem();
        if (withKey)
        {
            using var rsa = RSA.Create();
            rsa.ImportParameters(certificate.GetRSAPrivateKey()!.ExportParameters(true));
            pem += "\n" + rsa.ExportPkcs8PrivateKeyPem();
        }
        File.WriteAllText(path, pem);
        return path;
    }

    private string WriteBytes(byte[] bytes, string extension)
    {
        var path = Path.Combine(_directory, Guid.NewGuid() + extension);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void Load_PemWithKeyBecomesClientCertificate_AndPublicCertificateIsTrusted()
    {
        using var client = SelfSigned("CN=Report Builder plugin", server: false);
        using var server = SelfSigned("CN=VSPC Plugin gRPC", server: true);

        var loaded = VspcPluginCertificates.Load(WritePem(client, withKey: true), WriteBytes(server.Export(X509ContentType.Cert), ".cer"));

        Assert.NotNull(loaded.ClientCertificate);
        Assert.True(loaded.ClientCertificate!.HasPrivateKey);
        Assert.Equal(client.Thumbprint, loaded.ClientCertificate.Thumbprint);
        Assert.Contains(loaded.TrustedCertificates, c => c.Thumbprint == server.Thumbprint);
        Assert.True(loaded.Trusts(server));
    }

    [Fact]
    public void Load_PfxWithoutPassword_AndEitherVariableOrder()
    {
        using var client = SelfSigned("CN=Report Builder plugin", server: false);
        using var server = SelfSigned("CN=VSPC Plugin gRPC", server: true);

        // Swapped on purpose: the key-bearing file is found whichever variable holds it.
        var loaded = VspcPluginCertificates.Load(WritePem(server, withKey: false), WriteBytes(client.Export(X509ContentType.Pkcs12), ".pfx"));

        Assert.Equal(client.Thumbprint, loaded.ClientCertificate?.Thumbprint);
        Assert.True(loaded.Trusts(server));
    }

    [Fact]
    public void Load_MissingVariablesAndFiles_TrustNothingExtra()
    {
        var loaded = VspcPluginCertificates.Load(null, Path.Combine(_directory, "missing.pem"));
        using var other = SelfSigned("CN=Someone else", server: true);

        Assert.Null(loaded.ClientCertificate);
        Assert.Empty(loaded.TrustedCertificates);
        Assert.False(loaded.Trusts(other));
        Assert.Contains(loaded.Notes, n => n.Contains("does not exist"));
        Assert.False(VspcHttpHandlerFactory.IsTrusted(other, SslPolicyErrors.RemoteCertificateChainErrors, null, loaded));
    }

    [Fact]
    public void IsTrusted_OnlyVspcSuppliedOrChainedCertificates_AndNeverAWrongHost()
    {
        using var caKey = RSA.Create(2048);
        var caRequest = new CertificateRequest("CN=VSPC Plugin CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        using var ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        using var leafKey = RSA.Create(2048);
        var leafRequest = new CertificateRequest("CN=localhost", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var leaf = leafRequest.Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddMonths(6), new byte[] { 1, 2, 3, 4 });
        using var stranger = SelfSigned("CN=VSPC Plugin gRPC", server: true);

        var loaded = VspcPluginCertificates.Load(null, WriteBytes(ca.Export(X509ContentType.Cert), ".cer"));
        var chainError = SslPolicyErrors.RemoteCertificateChainErrors;

        Assert.True(VspcHttpHandlerFactory.IsTrusted(leaf, chainError, null, loaded));
        Assert.False(VspcHttpHandlerFactory.IsTrusted(stranger, chainError, null, loaded));
        Assert.False(VspcHttpHandlerFactory.IsTrusted(leaf, chainError | SslPolicyErrors.RemoteCertificateNameMismatch, null, loaded));
        Assert.True(VspcHttpHandlerFactory.IsTrusted(stranger, chainError, VspcHttpHandlerFactory.Normalize(stranger.Thumbprint), loaded));
        Assert.True(VspcHttpHandlerFactory.IsTrusted(stranger, SslPolicyErrors.None, null, loaded));
    }

    [Fact]
    public async Task Handler_ConnectsToSelfSignedServerRequiringClientCertificate_OnlyWithVspcCertificates()
    {
        using var server = SelfSigned("CN=VSPC Plugin gRPC", server: true);
        using var client = SelfSigned("CN=Report Builder plugin", server: false);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(https =>
        {
            https.ServerCertificate = server;
            https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
            https.ClientCertificateValidation = (presented, _, _) => presented.Thumbprint == client.Thumbprint;
        })));
        await using var app = builder.Build();
        app.MapGet("/", (HttpContext context) => context.Connection.ClientCertificate?.Thumbprint ?? "none");
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses
            .First(a => a.StartsWith("https://", StringComparison.Ordinal))
            .Replace("127.0.0.1", "localhost");

        var supplied = VspcPluginCertificates.Load(WritePem(client, withKey: true), WritePem(server, withKey: false));
        using (var http = new HttpClient(VspcHttpHandlerFactory.Create(null, presentClientCertificate: true, certificates: supplied)))
        {
            Assert.Equal(client.Thumbprint, await http.GetStringAsync(address));
        }

        var none = VspcPluginCertificates.Load(null, null);
        using (var http = new HttpClient(VspcHttpHandlerFactory.Create(null, presentClientCertificate: true, certificates: none)))
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => http.GetStringAsync(address));
        }

        await app.StopAsync();
    }

    private static X509Certificate2 SelfSignedServer(string subject, DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        san.AddIpAddress(IPAddress.IPv6Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var created = request.CreateSelfSigned(notBefore, notAfter);
        return new X509Certificate2(created.Export(X509ContentType.Pkcs12), (string?)null, X509KeyStorageFlags.Exportable);
    }

    [Fact]
    public void Thumbprint_PinsExactlyThatCertificate_AndIsPresentedWhenNothingBetterExists()
    {
        // VSPC_CERT_THUMBPRINT names the VSPC portal's TLS certificate, which has a private key in LocalMachine\My.
        using var portal = SelfSigned("CN=spc.example.com", server: true);
        using var stranger = SelfSigned("CN=spc.example.com", server: true);

        var spaced = string.Join(" ", Enumerable.Range(0, 20).Select(i => portal.Thumbprint.Substring(i * 2, 2))).ToLowerInvariant();
        var loaded = VspcPluginCertificates.Load(null, null, spaced, t => t == portal.Thumbprint ? (portal, @"LocalMachine\My") : (null, null));

        Assert.Equal(portal.Thumbprint, loaded.ClientCertificate?.Thumbprint);
        Assert.True(loaded.Trusts(portal));
        Assert.False(loaded.Trusts(stranger));
        Assert.Contains(loaded.Notes, n => n.Contains(@"found in LocalMachine\My") && n.Contains("trusted as itself"));
    }

    [Fact]
    public void Thumbprint_NotFound_IsLogged_ButAServerWithThatThumbprintIsStillTrusted()
    {
        using var server = SelfSigned("CN=VSPC Plugin gRPC", server: true);

        var loaded = VspcPluginCertificates.Load(null, null, server.Thumbprint, _ => (null, null));

        Assert.Null(loaded.ClientCertificate);
        Assert.True(loaded.Trusts(server));
        Assert.Contains(loaded.Notes, n => n.Contains("no certificate with that thumbprint was found"));
    }

    [Theory]
    [InlineData("https://localhost:5017", true)]
    [InlineData("https://127.0.0.1:5017", true)]
    [InlineData("https://[::1]:5017", true)]
    [InlineData("https://spc.example.com:5017", false)]
    [InlineData("https://10.0.0.5:5017", false)]
    public void LoopbackRule_AcceptsTheRegistryCertificate_OnlyOnLoopback(string target, bool expected)
    {
        using var registry = SelfSignedServer("CN=VSPC Plugin gRPC", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        var none = VspcPluginCertificates.Load(null, null);

        Assert.Equal(expected, VspcHttpHandlerFactory.IsTrusted(registry, SslPolicyErrors.RemoteCertificateChainErrors, null, none, new Uri(target).Host));
    }

    [Fact]
    public void LoopbackRule_RejectsLookAlikes()
    {
        var none = VspcPluginCertificates.Load(null, null);
        var localhost = "localhost";
        var chainError = SslPolicyErrors.RemoteCertificateChainErrors;
        using var registry = SelfSignedServer("CN=VSPC Plugin gRPC", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        using var otherName = SelfSignedServer("CN=Something Else", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        using var expired = SelfSignedServer("CN=VSPC Plugin gRPC", DateTimeOffset.UtcNow.AddYears(-2), DateTimeOffset.UtcNow.AddDays(-1));

        // Issued by another certificate rather than self-signed.
        using var caKey = RSA.Create(2048);
        var caRequest = new CertificateRequest("CN=Other CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        using var leafKey = RSA.Create(2048);
        using var issued = new CertificateRequest("CN=VSPC Plugin gRPC", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddMonths(6), new byte[] { 5, 6, 7, 8 });

        Assert.True(VspcHttpHandlerFactory.IsTrusted(registry, chainError, null, none, localhost));
        Assert.False(VspcHttpHandlerFactory.IsTrusted(registry, chainError | SslPolicyErrors.RemoteCertificateNameMismatch, null, none, localhost));
        Assert.False(VspcHttpHandlerFactory.IsTrusted(registry, chainError, null, none, targetHost: null));
        Assert.False(VspcHttpHandlerFactory.IsTrusted(otherName, chainError, null, none, localhost));
        Assert.False(VspcHttpHandlerFactory.IsTrusted(expired, chainError, null, none, localhost));
        Assert.False(VspcHttpHandlerFactory.IsTrusted(issued, chainError, null, none, localhost));
    }

    private static async Task<(WebApplication App, string Address)> StartRegistry(X509Certificate2 certificate)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
        var app = builder.Build();
        app.MapGet("/", () => "registered");
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses
            .First(a => a.StartsWith("https://", StringComparison.Ordinal))
            .Replace("127.0.0.1", "localhost");
        return (app, address);
    }

    [Fact]
    public async Task Handler_ConnectsToVspc94Registry_OverLoopback_AndRefusesALookAlike()
    {
        using var registry = SelfSignedServer("CN=VSPC Plugin gRPC", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        using var lookAlike = SelfSignedServer("CN=Not VSPC", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        var none = VspcPluginCertificates.Load(null, null);

        var (app, address) = await StartRegistry(registry);
        await using (app)
        {
            using var http = new HttpClient(VspcHttpHandlerFactory.Create(null, presentClientCertificate: true, certificates: none));
            Assert.Equal("registered", await http.GetStringAsync(address));
        }

        var (fake, fakeAddress) = await StartRegistry(lookAlike);
        await using (fake)
        {
            using var http = new HttpClient(VspcHttpHandlerFactory.Create(null, presentClientCertificate: true, certificates: none));
            await Assert.ThrowsAsync<HttpRequestException>(() => http.GetStringAsync(fakeAddress));
        }
    }
    [Fact]
    public void DataRoot_KeyBearingCertificateIsPreferredOverTheThumbprint_AndFilesAreListed()
    {
        using var portal = SelfSigned("CN=spc.example.com", server: true);
        using var pluginCertificate = SelfSigned("CN=Report Builder", server: false);
        var dataRoot = Directory.CreateDirectory(Path.Combine(_directory, "Report Builder")).FullName;
        Directory.CreateDirectory(Path.Combine(dataRoot, "logs"));
        File.WriteAllText(Path.Combine(dataRoot, "logs", "ignored.pem"), "not read");
        File.WriteAllBytes(Path.Combine(dataRoot, "plugin.pfx"), pluginCertificate.Export(X509ContentType.Pkcs12));
        File.WriteAllText(Path.Combine(dataRoot, "settings.json"), "{}");

        var loaded = VspcPluginCertificates.Load(null, null, portal.Thumbprint, t => t == portal.Thumbprint ? (portal, @"LocalMachine\My") : (null, null), dataRoot);

        Assert.Equal(pluginCertificate.Thumbprint, loaded.ClientCertificate?.Thumbprint);
        Assert.Contains(loaded.Notes, n => n.Contains("plugin.pfx"));
        Assert.Contains(loaded.Notes, n => n.Contains("settings.json"));
        Assert.DoesNotContain(loaded.Notes, n => n.Contains("ignored.pem"));
    }

    [Fact]
    public async Task Handler_PresentsTheThumbprintCertificate_ToARegistryThatRequiresOne_AndLogsIt()
    {
        using var registry = SelfSignedServer("CN=VSPC Plugin gRPC", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        using var portal = SelfSigned("CN=spc.example.com", server: false);
        var loaded = VspcPluginCertificates.Load(null, null, portal.Thumbprint, t => t == portal.Thumbprint ? (portal, @"LocalMachine\My") : (null, null));
        var messages = new System.Collections.Concurrent.ConcurrentQueue<string>();
        VspcHttpHandlerFactory.Diagnostics = messages.Enqueue;

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(https =>
        {
            https.ServerCertificate = registry;
            https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
            https.ClientCertificateValidation = (presented, _, _) => presented.Thumbprint == portal.Thumbprint;
        })));
        await using var app = builder.Build();
        app.MapGet("/", (HttpContext context) => context.Connection.ClientCertificate?.Subject ?? "none");
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses
            .First(a => a.StartsWith("https://", StringComparison.Ordinal))
            .Replace("127.0.0.1", "localhost");

        try
        {
            using var http = new HttpClient(VspcHttpHandlerFactory.Create(null, presentClientCertificate: true, certificates: loaded));
            Assert.Equal("CN=spc.example.com", await http.GetStringAsync(address));
            Assert.Contains(messages, m => m.Contains("Accepted the VSPC registry certificate"));
        }
        finally
        {
            VspcHttpHandlerFactory.Diagnostics = null;
            await app.StopAsync();
        }
    }
    // VSPC 9.4 writes vspc_communication.p12/.cer (and service_communication.p12 for agents) next to the plugin's service executable.
    private string ServiceDirectory(X509Certificate2 issued, X509Certificate2 registry, string? password)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_directory, "deploy-" + Guid.NewGuid())).FullName;
        File.WriteAllBytes(Path.Combine(directory, VspcPluginCertificates.VspcClientCertificateFile), issued.Export(X509ContentType.Pkcs12, password));
        File.WriteAllBytes(Path.Combine(directory, VspcPluginCertificates.RegistryCertificateFile), registry.Export(X509ContentType.Cert));
        // The Plugin Agent identity VSPC also writes; it has a private key but must never be presented to VSPC.
        using var agentIdentity = SelfSigned("CN=Veeam Software", server: true);
        File.WriteAllBytes(Path.Combine(directory, VspcPluginCertificates.AgentServiceCertificateFile), agentIdentity.Export(X509ContentType.Pkcs12));
        return directory;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void ServiceDirectory_IssuedCertificateIsPresented_AheadOfTheThumbprint_AndRegistryIsTrusted(string? password)
    {
        using var issued = SelfSigned("CN=Report Builder", server: false);
        using var registry = SelfSignedServer("CN=Some VSPC registry", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        using var portal = SelfSigned("CN=spc.example.com", server: true);
        using var stranger = SelfSignedServer("CN=Some VSPC registry", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));

        var loaded = VspcPluginCertificates.Load(null, null, portal.Thumbprint, t => t == portal.Thumbprint ? (portal, @"LocalMachine\My") : (null, null),
            serviceDirectory: ServiceDirectory(issued, registry, password));

        Assert.Equal(issued.Thumbprint, loaded.ClientCertificate?.Thumbprint);
        Assert.True(loaded.Trusts(registry));
        Assert.False(loaded.Trusts(stranger));
        Assert.Contains(loaded.Notes, n => n.StartsWith(VspcPluginCertificates.VspcClientCertificateFile));
        Assert.Contains(loaded.Notes, n => n.StartsWith(VspcPluginCertificates.AgentServiceCertificateFile) && n.Contains("not presented"));
    }

    [Fact]
    public async Task Handler_PresentsTheIssuedCertificate_AndTrustsTheRegistryByItsCerFile()
    {
        using var issued = SelfSigned("CN=Report Builder", server: false);
        // Not "CN=VSPC Plugin gRPC", so only vspc_communication.cer can make the plugin trust it.
        using var registry = SelfSignedServer("CN=Some VSPC registry", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        var loaded = VspcPluginCertificates.Load(null, null, serviceDirectory: ServiceDirectory(issued, registry, null));

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(https =>
        {
            https.ServerCertificate = registry;
            https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
            https.ClientCertificateValidation = (presented, _, _) => presented.Thumbprint == issued.Thumbprint;
        })));
        await using var app = builder.Build();
        app.MapGet("/", (HttpContext context) => context.Connection.ClientCertificate?.Subject ?? "none");
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses
            .First(a => a.StartsWith("https://", StringComparison.Ordinal))
            .Replace("127.0.0.1", "localhost");

        using var http = new HttpClient(VspcHttpHandlerFactory.Create(null, presentClientCertificate: true, certificates: loaded));
        Assert.Equal("CN=Report Builder", await http.GetStringAsync(address));
        await app.StopAsync();
    }
}
