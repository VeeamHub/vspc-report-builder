using System;
using System.IO;

namespace ReportBuilder.Service;

public sealed class ReportBuilderOptions
{
    public const string SectionName = "ReportBuilder";

    // REPORT_BUILDER_ROOT allows running outside Windows/ProgramData (e.g. local development).
    public static readonly string DefaultRootDirectory =
        Environment.GetEnvironmentVariable("REPORT_BUILDER_ROOT") is { Length: > 0 } root
            ? root
            // Keeps the folder name from before the project was renamed, so existing installations keep their data.
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "VeeamReportBuilder");

    public string? DataDirectory { get; set; }

    public int SchedulerIntervalSeconds { get; set; } = 30;

    public int MaxRowsPerMetric { get; set; } = 100_000;

    /// <summary>Cap on per-item calls for metrics whose path parameters come from a source endpoint.</summary>
    public int MaxRequestsPerMetric { get; set; } = 1_000;

    public int MaxParallelRequests { get; set; } = 4;

    /// <summary>Files larger than this are not attached to report emails; the email says to download them instead.</summary>
    public int MaxEmailAttachmentMegabytes { get; set; } = 20;

    // Only honored when ASPNETCORE_ENVIRONMENT=Development; allows UI testing without a VSPC server.
    public bool DisableAuthorizationInDevelopment { get; set; }

    // Only honored when ASPNETCORE_ENVIRONMENT=Development: a stand-in VSPC REST API (e.g. http://localhost:3600/api/v3) for local testing.
    public string? DevelopmentVspcRestUrl { get; set; }

    /// <summary>Extra remote IP addresses allowed to call /api endpoints, besides this machine's own addresses.</summary>
    public string[] AllowedRemoteAddresses { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Accept the X-User-Uid header from a program on this machine only if it runs as SYSTEM, a built-in service
    /// account or a local administrator, as VSPC does. Turn off only if VSPC runs under an account that is none of these.
    /// </summary>
    public bool RequirePrivilegedLocalCaller { get; set; } = true;

    public string ResolveDataDirectory() =>
        string.IsNullOrWhiteSpace(DataDirectory) ? Path.Combine(DefaultRootDirectory, "Data") : DataDirectory;
}
