using System;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ReportBuilder.Service.Email;
using Xunit;

namespace ReportBuilder.Service.Tests;

public class EmailSenderTests
{
    [Theory]
    [InlineData("ops@example.com", true)]
    [InlineData("first.last+reports@sub.example.co.uk", true)]
    [InlineData("not-an-address", false)]
    [InlineData("Ops Team <ops@example.com>", false)]
    [InlineData("a@b.com, c@d.com", false)]
    [InlineData("", false)]
    public void IsValidAddress_AcceptsOnlyBareAddresses(string address, bool expected) =>
        Assert.Equal(expected, EmailSender.IsValidAddress(address));

    [Theory]
    [InlineData("none", 25, true)]
    [InlineData("startTlsWhenAvailable", 587, true)]
    [InlineData("auto", 587, true)]
    [InlineData("auto", 25, true)]
    [InlineData(null, 25, true)]
    [InlineData("auto", 465, false)]
    [InlineData("startTls", 587, false)]
    [InlineData("sslOnConnect", 465, false)]
    public void UnencryptedReason_FlagsModesThatCanSendInClearText(string? tlsMode, int port, bool unencrypted) =>
        Assert.Equal(unencrypted, EmailSender.UnencryptedReason(tlsMode, port) != null);

    [Theory]
    [InlineData("smtp://mail.example.com:587", 587)]
    [InlineData("smtp://mail.example.com", 25)]
    [InlineData("smtps://mail.example.com", 465)]
    public void PortOf_UsesTheSchemeDefaultWhenNoneIsGiven(string address, int expected) =>
        Assert.Equal(expected, EmailSender.PortOf(new Uri(address)));

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=smtp.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    [Fact]
    public void IsTrusted_AcceptsValidCertificates_AndOnlyPinnedUntrustedOnes()
    {
        using var certificate = CreateCertificate();
        var sha256 = Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256));

        Assert.True(EmailSender.IsTrusted(certificate, SslPolicyErrors.None, null));
        Assert.False(EmailSender.IsTrusted(certificate, SslPolicyErrors.RemoteCertificateChainErrors, null));
        Assert.True(EmailSender.IsTrusted(certificate, SslPolicyErrors.RemoteCertificateChainErrors, $"sha256:{sha256.ToLowerInvariant()}"));
        Assert.False(EmailSender.IsTrusted(certificate, SslPolicyErrors.RemoteCertificateChainErrors, "sha256:" + new string('0', 64)));
        Assert.False(EmailSender.IsTrusted(certificate, SslPolicyErrors.RemoteCertificateChainErrors, "md5:" + sha256));
    }
}
