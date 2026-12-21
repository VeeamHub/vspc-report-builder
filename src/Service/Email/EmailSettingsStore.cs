using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace ReportBuilder.Service.Email;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SmtpSource
{
    /// <summary>Use the SMTP server configured in VSPC (Configuration &gt; Notifications).</summary>
    Vspc,

    /// <summary>Use an SMTP server configured only in Report Builder.</summary>
    Custom,
}

/// <summary>An SMTP server configured in Report Builder instead of VSPC.</summary>
public sealed class CustomSmtpSettings
{
    public string? Host { get; set; }
    public int Port { get; set; } = 587;

    /// <summary>Same values VSPC uses: auto, none, sslOnConnect, startTls, startTlsWhenAvailable.</summary>
    public string TlsMode { get; set; } = "startTls";

    public string? UserName { get; set; }
    public string? ProtectedPassword { get; set; }
    public string? From { get; set; }
    public string? SenderName { get; set; }
}

/// <summary>Plugin-side email settings. Passwords are encrypted with ASP.NET Data Protection (keys protected with DPAPI on Windows).</summary>
public sealed class StoredEmailSettings
{
    public SmtpSource Source { get; set; } = SmtpSource.Vspc;

    /// <summary>Password for VSPC's SMTP server, which VSPC never returns to plugins.</summary>
    public string? ProtectedPassword { get; set; }

    /// <summary>Optional sender address for the VSPC server; VSPC's default From address is used when empty.</summary>
    public string? From { get; set; }

    public CustomSmtpSettings Custom { get; set; } = new();
}

/// <summary>A change to the stored settings. Null password fields keep the current password.</summary>
public sealed record EmailSettingsUpdate(
    SmtpSource Source,
    string? VspcPassword,
    bool ClearVspcPassword,
    string? VspcFrom,
    CustomSmtpSettings? Custom,
    string? CustomPassword,
    bool ClearCustomPassword);

public sealed class EmailSettingsStore
{
    public const string FileName = "email-settings.json";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _path;
    private readonly IDataProtector _protector;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public EmailSettingsStore(IOptions<ReportBuilderOptions> options, IDataProtectionProvider dataProtection)
    {
        _path = Path.Combine(options.Value.ResolveDataDirectory(), FileName);
        // Same purpose string as before custom servers existed, so passwords saved by earlier versions still decrypt.
        // Purpose string from before the project was renamed; changing it would make stored passwords unreadable.
        _protector = dataProtection.CreateProtector("VeeamReportBuilder.Email.SmtpPassword.v1");
    }

    public async Task<StoredEmailSettings> GetAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            return await ReadAsync(ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    public string? Unprotect(string? protectedPassword) => protectedPassword == null ? null : _protector.Unprotect(protectedPassword);

    public async Task SaveAsync(EmailSettingsUpdate update, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var current = await ReadAsync(ct);
            current.Source = update.Source;
            current.ProtectedPassword = NextPassword(current.ProtectedPassword, update.VspcPassword, update.ClearVspcPassword);
            current.From = Trimmed(update.VspcFrom);

            if (update.Custom != null)
            {
                current.Custom = new CustomSmtpSettings
                {
                    Host = Trimmed(update.Custom.Host),
                    Port = update.Custom.Port,
                    TlsMode = update.Custom.TlsMode,
                    UserName = Trimmed(update.Custom.UserName),
                    ProtectedPassword = current.Custom.ProtectedPassword,
                    From = Trimmed(update.Custom.From),
                    SenderName = Trimmed(update.Custom.SenderName),
                };
            }
            current.Custom.ProtectedPassword = NextPassword(current.Custom.ProtectedPassword, update.CustomPassword, update.ClearCustomPassword);

            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tempPath = _path + ".tmp";
            await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, current, JsonOptions, ct);
            }
            File.Move(tempPath, _path, overwrite: true);
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Purge()
    {
        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }

    private string? NextPassword(string? current, string? replacement, bool clear) =>
        clear ? null : replacement != null ? _protector.Protect(replacement) : current;

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<StoredEmailSettings> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(_path))
        {
            return new StoredEmailSettings();
        }
        await using var stream = File.OpenRead(_path);
        var settings = await JsonSerializer.DeserializeAsync<StoredEmailSettings>(stream, JsonOptions, ct) ?? new StoredEmailSettings();
        settings.Custom ??= new CustomSmtpSettings();
        return settings;
    }
}
