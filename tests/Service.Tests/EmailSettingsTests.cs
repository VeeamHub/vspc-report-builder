using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ReportBuilder.Service;
using ReportBuilder.Service.Email;
using ReportBuilder.Service.Vspc;
using Xunit;

namespace ReportBuilder.Service.Tests;

public class EmailSettingsTests
{
    private sealed class NoVspc : IVspcCollectionReader
    {
        public Task<CollectionResult> GetAllAsync(string apiPath, bool paged, int maxRows, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Custom SMTP must not read VSPC settings: " + apiPath);
    }

    private static (EmailSettingsStore Store, string Directory, IDataProtectionProvider Protection) CreateStore(IDataProtectionProvider? protection = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(directory);
        protection ??= new EphemeralDataProtectionProvider();
        var store = new EmailSettingsStore(Options.Create(new ReportBuilderOptions { DataDirectory = directory }), protection);
        return (store, directory, protection);
    }

    private static EmailSettingsUpdate Custom(string? host, string? from, string? password = null) => new(
        SmtpSource.Custom, VspcPassword: null, ClearVspcPassword: false, VspcFrom: null,
        new CustomSmtpSettings { Host = host, Port = 2525, TlsMode = "none", UserName = "relay", From = from },
        CustomPassword: password, ClearCustomPassword: false);

    [Fact]
    public async Task SettingsFromEarlierVersions_DefaultToVspc_AndKeepTheirPassword()
    {
        var protection = new EphemeralDataProtectionProvider();
        var (store, directory, _) = CreateStore(protection);
        var legacyPassword = protection.CreateProtector("VeeamReportBuilder.Email.SmtpPassword.v1").Protect("old-secret");
        File.WriteAllText(Path.Combine(directory, EmailSettingsStore.FileName), $$"""{ "protectedPassword": "{{legacyPassword}}", "from": "ops@example.com" }""");

        var settings = await store.GetAsync(CancellationToken.None);

        Assert.Equal(SmtpSource.Vspc, settings.Source);
        Assert.Equal("old-secret", store.Unprotect(settings.ProtectedPassword));
        Assert.Equal("ops@example.com", settings.From);
        Assert.NotNull(settings.Custom);
    }

    [Fact]
    public async Task Passwords_AreEncrypted_AndKeptOrClearedIndependently()
    {
        var (store, directory, _) = CreateStore();
        await store.SaveAsync(new EmailSettingsUpdate(SmtpSource.Vspc, "vspc-secret", false, null, null, null, false), CancellationToken.None);
        await store.SaveAsync(Custom("smtp.example.com", "reports@example.com", password: "custom-secret"), CancellationToken.None);

        var raw = File.ReadAllText(Path.Combine(directory, EmailSettingsStore.FileName));
        Assert.DoesNotContain("vspc-secret", raw);
        Assert.DoesNotContain("custom-secret", raw);

        // Saving again without passwords keeps both.
        await store.SaveAsync(Custom("smtp2.example.com", "reports@example.com"), CancellationToken.None);
        var kept = await store.GetAsync(CancellationToken.None);
        Assert.Equal("vspc-secret", store.Unprotect(kept.ProtectedPassword));
        Assert.Equal("custom-secret", store.Unprotect(kept.Custom.ProtectedPassword));
        Assert.Equal("smtp2.example.com", kept.Custom.Host);

        // Clearing the custom password leaves the VSPC one.
        await store.SaveAsync(new EmailSettingsUpdate(SmtpSource.Custom, null, false, null, null, null, ClearCustomPassword: true), CancellationToken.None);
        var cleared = await store.GetAsync(CancellationToken.None);
        Assert.Null(cleared.Custom.ProtectedPassword);
        Assert.Equal("vspc-secret", store.Unprotect(cleared.ProtectedPassword));
    }

    [Fact]
    public async Task CustomSource_ResolvesWithoutReadingVspc()
    {
        var (store, _, _) = CreateStore();
        await store.SaveAsync(Custom("mail.example.com", "reports@example.com", password: "pw"), CancellationToken.None);
        var sender = new EmailSender(new NoVspc(), store, NullLogger<EmailSender>.Instance);

        var smtp = await sender.ResolveAsync(CancellationToken.None);

        Assert.Equal("mail.example.com", smtp.Host);
        Assert.Equal(2525, smtp.Port);
        Assert.Equal("none", smtp.TlsMode);
        Assert.Equal("relay", smtp.UserName);
        Assert.Equal("pw", smtp.Password);
        Assert.Equal("reports@example.com", smtp.From);
        Assert.Null(smtp.CertificateHash);
    }

    private sealed class UnreachableVspc : IVspcCollectionReader
    {
        public Task<CollectionResult> GetAllAsync(string apiPath, bool paged, int maxRows, CancellationToken cancellationToken) =>
            throw new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.Unavailable, "Error connecting to subchannel."));
    }

    [Fact]
    public async Task VspcUnreachable_GivesEmailError_InsteadOfRpcException()
    {
        var (store, _, _) = CreateStore();
        var sender = new EmailSender(new UnreachableVspc(), store, NullLogger<EmailSender>.Instance);

        var error = await Assert.ThrowsAsync<EmailSendException>(() => sender.GetVspcSettingsAsync(CancellationToken.None));
        Assert.StartsWith("Unable to read the SMTP settings from VSPC", error.Message);
    }

    [Theory]
    [InlineData(null, "reports@example.com", "No custom SMTP server is set")]
    [InlineData("mail.example.com", null, "no valid From address")]
    public async Task IncompleteCustomServer_GivesClearError(string? host, string? from, string expected)
    {
        var (store, _, _) = CreateStore();
        await store.SaveAsync(Custom(host, from), CancellationToken.None);
        var sender = new EmailSender(new NoVspc(), store, NullLogger<EmailSender>.Instance);

        var error = await Assert.ThrowsAsync<EmailSendException>(() => sender.ResolveAsync(CancellationToken.None));
        Assert.Contains(expected, error.Message);
    }
}
