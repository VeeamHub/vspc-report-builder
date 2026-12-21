using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ReportBuilder.Service.Reports;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ReportFormat
{
    Json,
    Csv,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScheduleFrequency
{
    Hourly,
    Daily,
    Weekly,
    Monthly,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ReportRunStatus
{
    Running,
    Success,
    PartialSuccess,
    Failed,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ReportRunTrigger
{
    Schedule,
    Manual,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ReportScopeMode
{
    /// <summary>All data the plugin's API key can read across the portal.</summary>
    All,

    /// <summary>Only rows that belong to the selected companies and resellers.</summary>
    Selected,
}

/// <summary>Which organizations a report covers.</summary>
public sealed class ReportScope
{
    public ReportScopeMode Mode { get; set; } = ReportScopeMode.All;

    public List<string> CompanyUids { get; set; } = new();

    /// <summary>Resellers are expanded to their companies at generation time, so new companies are picked up automatically.</summary>
    public List<string> ResellerUids { get; set; } = new();
}

/// <summary>Email delivery of generated files.</summary>
public sealed class ReportEmail
{
    /// <summary>Send the file after each scheduled run.</summary>
    public bool Enabled { get; set; }

    public List<string> Recipients { get; set; } = new();

    /// <summary>Optional subject; supports %report% and %date%. A default is used when empty.</summary>
    public string? Subject { get; set; }
}

public sealed class ReportSchedule
{
    public bool Enabled { get; set; }
    public ScheduleFrequency Frequency { get; set; } = ScheduleFrequency.Daily;

    /// <summary>Local time of day in HH:mm. For hourly schedules only the minutes are used.</summary>
    public string Time { get; set; } = "08:00";

    public List<DayOfWeek> DaysOfWeek { get; set; } = new();

    /// <summary>1-31. Clamped to the last day for shorter months.</summary>
    public int DayOfMonth { get; set; } = 1;

    public string TimeZoneId { get; set; } = "UTC";
}

public sealed class ReportDefinition
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public ReportFormat Format { get; set; } = ReportFormat.Json;

    /// <summary>Selected metric IDs; list order is the order in the generated report.</summary>
    public List<string> Metrics { get; set; } = new();

    public ReportSchedule Schedule { get; set; } = new();

    public ReportScope Scope { get; set; } = new();

    public ReportEmail Email { get; set; } = new();

    /// <summary>Number of generated files to keep for this report.</summary>
    public int RetentionCount { get; set; } = 10;

    public DateTime CreatedUtc { get; set; }

    /// <summary>VSPC user UID of the creator; the name is kept too, so it survives the user being renamed or removed.</summary>
    public string? CreatedBy { get; set; }
    public string? CreatedByName { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public string? UpdatedByName { get; set; }
    public DateTime? NextRunUtc { get; set; }
    public DateTime? LastRunUtc { get; set; }
    public ReportRunStatus? LastRunStatus { get; set; }
}

/// <summary>How much a run records in its log. Higher levels include everything below them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RunLogLevel
{
    Error = 0,
    Warning = 1,
    Information = 2,
    Debug = 3,
}

public sealed class RunLogEntry
{
    public DateTime TimeUtc { get; set; }
    public RunLogLevel Level { get; set; }
    public string Message { get; set; } = string.Empty;
}

public sealed class ReportRun
{
    public Guid Id { get; set; }
    public Guid ReportId { get; set; }
    public ReportRunTrigger Trigger { get; set; }
    public ReportRunStatus Status { get; set; }
    public DateTime StartedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
    public ReportFormat Format { get; set; }
    public string? FileName { get; set; }
    public long? FileSizeBytes { get; set; }
    public List<string> Messages { get; set; } = new();

    /// <summary>Timestamped log shown in the run details dialog. Runs from earlier versions have none.</summary>
    public List<RunLogEntry> Log { get; set; } = new();

    /// <summary>The log level in effect when the run was recorded.</summary>
    public RunLogLevel? LogLevel { get; set; }

        /// <summary>When the file was last emailed, and to whom.</summary>
    public DateTime? EmailedUtc { get; set; }
    public List<string> EmailedTo { get; set; } = new();
}

/// <summary>Request body for creating or updating a report.</summary>
public sealed class ReportInput
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public ReportFormat? Format { get; set; }
    public List<string>? Metrics { get; set; }
    public ReportSchedule? Schedule { get; set; }
    public int? RetentionCount { get; set; }
    public ReportScope? Scope { get; set; }
    public ReportEmail? Email { get; set; }
}

public sealed class SchedulingInput
{
    public bool? Enabled { get; set; }
}
