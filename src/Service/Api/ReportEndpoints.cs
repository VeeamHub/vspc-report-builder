using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ReportBuilder.Service.Email;
using ReportBuilder.Service.Metrics;
using ReportBuilder.Service.Reports;
using ReportBuilder.Service.Settings;
using ReportBuilder.Service.Vspc;

namespace ReportBuilder.Service.Api;

public static class ReportEndpoints
{
    private const int MaxMetricsPerReport = 100;
    private const int MaxRecipients = 50;
    private const int MaxScopeOrganizations = 1000;
    private const long MaxInlineContentBytes = 50 * 1024 * 1024;

    public static IEndpointRouteBuilder MapReportBuilderApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").AddEndpointFilter<PortalAdministratorFilter>();
        api.MapTemplateApi();

        api.MapGet("/metrics", (MetricCatalog catalog) => ApiResults.Data(catalog.Document));

        // Companies and resellers a report can be limited to.
        api.MapGet("/organizations", async (VspcRestClient vspc, CancellationToken ct) =>
        {
            var organizations = await vspc.GetAllAsync("/organizations", paged: true, maxRows: 100_000, ct);
            var companies = await vspc.GetAllAsync("/organizations/companies", paged: true, maxRows: 100_000, ct);
            var resellerOf = companies.Items
                .Select(c => (Uid: c?["instanceUid"]?.GetValue<string>(), Reseller: c?["resellerUid"]?.GetValue<string>()))
                .Where(c => c.Uid != null)
                .ToDictionary(c => c.Uid!, c => c.Reseller, StringComparer.OrdinalIgnoreCase);
            var names = organizations.Items
                .Where(o => o?["instanceUid"] != null)
                .ToDictionary(o => o!["instanceUid"]!.GetValue<string>(), o => o!["name"]?.GetValue<string>() ?? string.Empty, StringComparer.OrdinalIgnoreCase);

            return ApiResults.Data(organizations.Items
                .Select(o => new
                {
                    uid = o?["instanceUid"]?.GetValue<string>(),
                    name = o?["name"]?.GetValue<string>(),
                    type = o?["type"]?.GetValue<string>(),
                })
                .Where(o => o.uid != null && (o.type == "Company" || o.type == "Reseller"))
                .Select(o =>
                {
                    var resellerUid = o.type == "Company" && resellerOf.TryGetValue(o.uid!, out var r) && Guid.TryParse(r, out var g) && g != Guid.Empty ? r : null;
                    return new
                    {
                        o.uid,
                        o.name,
                        o.type,
                        resellerName = resellerUid != null && names.TryGetValue(resellerUid, out var n) ? n : null,
                    };
                })
                .OrderBy(o => o.name, StringComparer.OrdinalIgnoreCase)
                .ToList());
        });

        // The plugin service runs on the VSPC server, so its local time zone is the server's; new reports default to it.
        api.MapGet("/timezones", () =>
        {
            var serverZoneId = TimeZoneInfo.Local.Id;
            return ApiResults.Data(
                TimeZoneInfo.GetSystemTimeZones()
                    .Select(z => new { id = z.Id, displayName = z.DisplayName })
                    .Prepend(new { id = "UTC", displayName = "(UTC) Coordinated Universal Time" })
                    .DistinctBy(z => z.id)
                    .Select(z => new { z.id, z.displayName, isServerTimeZone = string.Equals(z.id, serverZoneId, StringComparison.OrdinalIgnoreCase) })
                    .ToList());
        });

        api.MapGet("/reports", async (ReportStore store, ReportRunQueue queue, VspcUsersAccess users, CancellationToken ct) =>
            ApiResults.Data(await WithUserNamesAsync((await store.GetReportsAsync(ct)).Select(r => ReportView.From(r, queue)), users, ct)));

        api.MapGet("/reports/{reportId:guid}", async (Guid reportId, ReportStore store, ReportRunQueue queue, VspcUsersAccess users, CancellationToken ct) =>
        {
            var report = await store.GetReportAsync(reportId, ct);
            return report == null ? NotFound() : ApiResults.Data((await WithUserNamesAsync(new[] { ReportView.From(report, queue) }, users, ct))[0]);
        });

        api.MapPost("/reports", async (ReportInput input, HttpContext http, ReportStore store, MetricCatalog catalog, ReportRunQueue queue, CancellationToken ct) =>
        {
            var error = Validate(input, catalog);
            if (error != null)
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, error);
            }

            var now = DateTime.UtcNow;
            var user = GetUser(http);
            var userName = GetUserName(http);
            var report = new ReportDefinition
            {
                Id = Guid.NewGuid(),
                CreatedUtc = now,
                CreatedBy = user,
                CreatedByName = userName,
                UpdatedUtc = now,
                UpdatedBy = user,
                UpdatedByName = userName,
            };
            Apply(input, report, now);
            await store.AddReportAsync(report, ct);
            return ApiResults.Data(ReportView.From(report, queue));
        });

        api.MapPut("/reports/{reportId:guid}", async (Guid reportId, ReportInput input, HttpContext http, ReportStore store, MetricCatalog catalog, ReportRunQueue queue, CancellationToken ct) =>
        {
            var error = Validate(input, catalog);
            if (error != null)
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, error);
            }

            var now = DateTime.UtcNow;
            var updated = await store.UpdateReportAsync(reportId, report =>
            {
                Apply(input, report, now);
                report.UpdatedUtc = now;
                report.UpdatedBy = GetUser(http);
                report.UpdatedByName = GetUserName(http);
            }, ct);
            return updated == null ? NotFound() : ApiResults.Data(ReportView.From(updated, queue));
        });

        api.MapDelete("/reports/{reportId:guid}", async (Guid reportId, ReportStore store, ReportRunQueue queue, CancellationToken ct) =>
        {
            if (queue.IsActive(reportId))
            {
                return ApiResults.Error(StatusCodes.Status409Conflict, "The report is being generated. Try again when generation completes.");
            }
            return await store.DeleteReportAsync(reportId, ct) ? ApiResults.Data(new { id = reportId }) : NotFound();
        });

        api.MapPut("/reports/{reportId:guid}/scheduling", async (Guid reportId, SchedulingInput input, HttpContext http, ReportStore store, ReportRunQueue queue, CancellationToken ct) =>
        {
            if (input.Enabled == null)
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, "'enabled' is required.");
            }

            var now = DateTime.UtcNow;
            var updated = await store.UpdateReportAsync(reportId, report =>
            {
                report.Schedule.Enabled = input.Enabled.Value;
                report.NextRunUtc = ScheduleCalculator.GetNextRunUtc(report.Schedule, now);
                report.UpdatedUtc = now;
                report.UpdatedBy = GetUser(http);
                report.UpdatedByName = GetUserName(http);
            }, ct);
            return updated == null ? NotFound() : ApiResults.Data(ReportView.From(updated, queue));
        });

        api.MapPost("/reports/{reportId:guid}/run", async (Guid reportId, ReportStore store, ReportRunQueue queue, CancellationToken ct) =>
        {
            var report = await store.GetReportAsync(reportId, ct);
            if (report == null)
            {
                return NotFound();
            }
            if (!queue.TryEnqueue(reportId, ReportRunTrigger.Manual))
            {
                return ApiResults.Error(StatusCodes.Status409Conflict, "The report is already queued or being generated.");
            }
            return ApiResults.Data(ReportView.From(report, queue));
        });

        api.MapGet("/reports/{reportId:guid}/runs", async (Guid reportId, ReportStore store, CancellationToken ct) =>
        {
            if (await store.GetReportAsync(reportId, ct) == null)
            {
                return NotFound();
            }
            return ApiResults.Data(await store.GetRunsAsync(reportId, ct));
        });

        api.MapGet("/reports/{reportId:guid}/runs/{runId:guid}/content", async (Guid reportId, Guid runId, ReportStore store, CancellationToken ct) =>
        {
            var run = await store.GetRunAsync(reportId, runId, ct);
            if (run?.FileName == null)
            {
                return NotFound();
            }

            var path = store.GetRunFilePath(run);
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                return NotFound();
            }
            if (file.Length > MaxInlineContentBytes)
            {
                return ApiResults.Error(StatusCodes.Status413PayloadTooLarge,
                    $"The report file is too large to download through the portal ({file.Length / (1024 * 1024)} MB). Retrieve it from the plugin data directory on the server.");
            }

            var content = await File.ReadAllTextAsync(path, Encoding.UTF8, ct);
            return ApiResults.Data(new
            {
                fileName = run.FileName,
                contentType = run.Format == ReportFormat.Csv ? "text/csv" : "application/json",
                content,
            });
        });

        // Email delivery reuses VSPC's SMTP settings; only the password (which VSPC never returns) is stored by the plugin.
        // Email goes through VSPC's SMTP server by default (only its password is stored here), or through a custom server.
        api.MapGet("/settings/email", async (EmailSender sender, EmailSettingsStore settings, CancellationToken ct) =>
        {
            var stored = await settings.GetAsync(ct);
            VspcSmtpSettings? smtp = null;
            string? error = null;
            try
            {
                smtp = await sender.GetVspcSettingsAsync(ct);
            }
            catch (Exception ex) when (ex is VspcRestException or EmailSendException or System.Net.Http.HttpRequestException)
            {
                error = ex.Message;
            }
            return ApiResults.Data(new
            {
                source = stored.Source,
                vspcConfigured = smtp?.IsConfigured ?? false,
                serverAddress = smtp?.ServerAddress,
                tlsMode = smtp?.TlsMode,
                // The UI warns about custom settings as they are edited; VSPC's port is only known here.
                tlsUnencrypted = smtp?.ServerAddress is { } address && Uri.TryCreate(address, UriKind.Absolute, out var server)
                    && EmailSender.UnencryptedReason(smtp.TlsMode, EmailSender.PortOf(server)) != null,
                userName = smtp?.UserName,
                usesOAuth2 = smtp?.UsesOAuth2 ?? false,
                vspcFrom = smtp?.DefaultFrom,
                from = stored.From,
                passwordSet = stored.ProtectedPassword != null,
                error,
                custom = new
                {
                    host = stored.Custom.Host,
                    port = stored.Custom.Port,
                    tlsMode = stored.Custom.TlsMode,
                    userName = stored.Custom.UserName,
                    from = stored.Custom.From,
                    senderName = stored.Custom.SenderName,
                    passwordSet = stored.Custom.ProtectedPassword != null,
                },
            });
        });

        api.MapPut("/settings/email", async (EmailSettingsInput input, EmailSettingsStore settings, CancellationToken ct) =>
        {
            var source = input.Source ?? SmtpSource.Vspc;
            if (!Enum.IsDefined(source))
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, "SMTP source is not valid.");
            }
            if (input.From is { Length: > 0 } from && !EmailSender.IsValidAddress(from.Trim()))
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, $"'{from}' is not a valid email address.");
            }
            if (input.Password?.Length > 1024 || input.Custom?.Password?.Length > 1024)
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, "Password is too long.");
            }

            CustomSmtpSettings? custom = null;
            if (input.Custom is { } c)
            {
                var host = c.Host?.Trim();
                // Only a custom server that is in use has to be complete; an unused one can be saved half-filled.
                if (source == SmtpSource.Custom && string.IsNullOrEmpty(host))
                {
                    return ApiResults.Error(StatusCodes.Status400BadRequest, "Enter the SMTP server name.");
                }
                if (!string.IsNullOrEmpty(host) && (host.Length > 255 || host.Contains("://") || host.Any(ch => char.IsWhiteSpace(ch) || ch is '/' or '\\')))
                {
                    return ApiResults.Error(StatusCodes.Status400BadRequest, "Enter the SMTP server as a host name or IP address, without a protocol or path.");
                }
                if (c.Port is < 1 or > 65535)
                {
                    return ApiResults.Error(StatusCodes.Status400BadRequest, "Port must be between 1 and 65535.");
                }
                if (c.TlsMode != null && !EmailSender.TlsModes.Contains(c.TlsMode))
                {
                    return ApiResults.Error(StatusCodes.Status400BadRequest, "TLS mode is not valid.");
                }
                var customFrom = c.From?.Trim();
                if (source == SmtpSource.Custom && string.IsNullOrEmpty(customFrom))
                {
                    return ApiResults.Error(StatusCodes.Status400BadRequest, "Enter the From address for the custom SMTP server.");
                }
                if (!string.IsNullOrEmpty(customFrom) && !EmailSender.IsValidAddress(customFrom))
                {
                    return ApiResults.Error(StatusCodes.Status400BadRequest, $"'{customFrom}' is not a valid email address.");
                }
                if (c.UserName?.Length > 256 || c.SenderName?.Length > 256)
                {
                    return ApiResults.Error(StatusCodes.Status400BadRequest, "User name and sender name must be 256 characters or fewer.");
                }
                custom = new CustomSmtpSettings
                {
                    Host = host,
                    Port = c.Port ?? 587,
                    TlsMode = c.TlsMode ?? "startTls",
                    UserName = c.UserName,
                    From = customFrom,
                    SenderName = c.SenderName,
                };
            }
            else if (source == SmtpSource.Custom && string.IsNullOrEmpty((await settings.GetAsync(ct)).Custom.Host))
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, "Enter the custom SMTP server settings.");
            }

            await settings.SaveAsync(new EmailSettingsUpdate(
                source,
                input.Password,
                input.ClearPassword == true,
                input.From,
                custom,
                input.Custom?.Password,
                input.Custom?.ClearPassword == true), ct);
            return ApiResults.Data(new { saved = true });
        });

        api.MapGet("/settings/general", async (PluginSettingsStore settings, CancellationToken ct) =>
            ApiResults.Data(await settings.GetAsync(ct)));

        api.MapPut("/settings/general", async (GeneralSettingsInput input, PluginSettingsStore settings, CancellationToken ct) =>
        {
            if (input.RunLogLevel is not { } level || !Enum.IsDefined(level))
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, "Log level must be Error, Warning, Information or Debug.");
            }
            var current = await settings.GetAsync(ct);
            current.RunLogLevel = level;
            await settings.SaveAsync(current, ct);
            return ApiResults.Data(current);
        });

        api.MapPost("/settings/email/test", async (TestEmailInput input, EmailSender sender, CancellationToken ct) =>
        {
            var to = input.To?.Trim();
            if (string.IsNullOrEmpty(to) || !EmailSender.IsValidAddress(to))
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, "Enter a valid email address to send the test message to.");
            }
            try
            {
                await sender.SendAsync(new[] { to }, "Report Builder test message",
                    "This test message confirms that Report Builder can send email through the SMTP server configured in Veeam Service Provider Console.",
                    attachment: null, ct);
                return ApiResults.Data(new { sent = true });
            }
            catch (EmailSendException ex)
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, ex.Message);
            }
        });

        // The body is optional: without recipients the file goes to the report's own recipients. Recipients given here are
        // for this send only and are not saved to the report.
        api.MapPost("/reports/{reportId:guid}/runs/{runId:guid}/send", async (Guid reportId, Guid runId, SendRunInput? input, HttpContext http, ReportStore store, ReportMailer mailer, CancellationToken ct) =>
        {
            var report = await store.GetReportAsync(reportId, ct);
            var run = report == null ? null : await store.GetRunAsync(reportId, runId, ct);
            if (report == null || run == null)
            {
                return NotFound();
            }
            var recipients = (input?.Recipients ?? report.Email.Recipients)
                .Select(r => r.Trim())
                .Where(r => r.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (recipients.Count == 0)
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, "Add at least one email recipient.");
            }
            if (recipients.Count > MaxRecipients)
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, $"A report can be sent to at most {MaxRecipients} email recipients.");
            }
            if (recipients.FirstOrDefault(r => !EmailSender.IsValidAddress(r)) is { } invalid)
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, $"'{invalid}' is not a valid email address.");
            }
            try
            {
                var sent = await mailer.SendAsync(report, run, ct, recipients);
                // Manual sends are always recorded, whatever the log level, so the details show who got the file.
                sent.Log.Add(new RunLogEntry
                {
                    TimeUtc = DateTime.UtcNow,
                    Level = RunLogLevel.Information,
                    Message = $"Sent manually to {string.Join(", ", sent.EmailedTo)}" + (GetUserName(http) is { } by ? $" by {by}." : "."),
                });
                await store.SaveRunAsync(sent, CancellationToken.None);
                return ApiResults.Data(sent);
            }
            catch (EmailSendException ex)
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, ex.Message);
            }
        });

        return app;
    }

    private static IResult NotFound() => ApiResults.Error(StatusCodes.Status404NotFound, "The requested report was not found.");

    private static string? GetUser(HttpContext http) => http.Items[PortalAdministratorFilter.UserUidItemKey] as string;

    private static string? GetUserName(HttpContext http) => http.Items[PortalAdministratorFilter.UserNameItemKey] as string;

    /// <summary>
    /// Fills in names for reports saved before names were recorded. Lookups go through the same 60-second cache as
    /// the role check; a user that can't be found keeps showing its UID.
    /// </summary>
    private static async Task<List<ReportView>> WithUserNamesAsync(IEnumerable<ReportView> views, VspcUsersAccess users, CancellationToken ct)
    {
        var list = views.ToList();
        var missing = list
            .SelectMany(v => new[] { v.CreatedByName == null ? v.CreatedBy : null, v.UpdatedByName == null ? v.UpdatedBy : null })
            .Where(uid => uid != null && Guid.TryParse(uid, out _))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (missing.Count == 0)
        {
            return list;
        }

        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var uid in missing)
        {
            try
            {
                if (await users.GetUserAsync(Guid.Parse(uid!), ct) is { } user && PortalAdministratorFilter.DisplayName(user) is { } name)
                {
                    names[uid!] = name;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Names are cosmetic; the list still loads if VSPC can't be reached.
                break;
            }
        }

        return list.Select(v => v with
        {
            CreatedByName = v.CreatedByName ?? (v.CreatedBy != null && names.TryGetValue(v.CreatedBy, out var c) ? c : null),
            UpdatedByName = v.UpdatedByName ?? (v.UpdatedBy != null && names.TryGetValue(v.UpdatedBy, out var u) ? u : null),
        }).ToList();
    }

    private static void Apply(ReportInput input, ReportDefinition report, DateTime now)
    {
        report.Name = input.Name!.Trim();
        report.Description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim();
        report.Format = input.Format!.Value;
        report.Metrics = input.Metrics!.ToList();
        report.RetentionCount = input.RetentionCount ?? 10;

        var schedule = input.Schedule!;
        report.Schedule = new ReportSchedule
        {
            Enabled = schedule.Enabled,
            Frequency = schedule.Frequency,
            Time = schedule.Time,
            DaysOfWeek = schedule.DaysOfWeek.Distinct().OrderBy(d => d).ToList(),
            DayOfMonth = schedule.DayOfMonth,
            TimeZoneId = schedule.TimeZoneId,
        };

        var scope = input.Scope ?? new ReportScope();
        report.Scope = scope.Mode == ReportScopeMode.All
            ? new ReportScope()
            : new ReportScope
            {
                Mode = ReportScopeMode.Selected,
                CompanyUids = NormalizeUids(scope.CompanyUids),
                ResellerUids = NormalizeUids(scope.ResellerUids),
            };

        var email = input.Email ?? new ReportEmail();
        report.Email = new ReportEmail
        {
            Enabled = email.Enabled,
            Recipients = (email.Recipients ?? new List<string>())
                .Select(r => r.Trim())
                .Where(r => r.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            Subject = string.IsNullOrWhiteSpace(email.Subject) ? null : email.Subject.Trim(),
        };
        report.NextRunUtc = ScheduleCalculator.GetNextRunUtc(report.Schedule, now);
    }

    private static string? Validate(ReportInput input, MetricCatalog catalog)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 128)
        {
            return "Report name is required and must be 128 characters or fewer.";
        }
        if (input.Description?.Length > 1024)
        {
            return "Description must be 1024 characters or fewer.";
        }
        if (input.Format == null || !Enum.IsDefined(input.Format.Value))
        {
            return "Output format must be 'Json' or 'Csv'.";
        }
        if (input.RetentionCount is < 1 or > 100)
        {
            return "Retention must be between 1 and 100 generated reports.";
        }
        if (input.Metrics is not { Count: > 0 })
        {
            return "Select at least one metric.";
        }
        if (input.Metrics.Count > MaxMetricsPerReport)
        {
            return $"A report can include at most {MaxMetricsPerReport} metrics.";
        }
        if (input.Metrics.Distinct(StringComparer.Ordinal).Count() != input.Metrics.Count)
        {
            return "Each metric can be included only once.";
        }
        if (input.Metrics.Any(id => string.IsNullOrEmpty(id) || !catalog.TryGet(id, out _)))
        {
            return "One or more selected metrics are not available.";
        }

        var schedule = input.Schedule;
        if (schedule == null)
        {
            return "Schedule is required.";
        }
        if (!Enum.IsDefined(schedule.Frequency))
        {
            return "Schedule frequency is not valid.";
        }
        if (!ScheduleCalculator.TryParseTime(schedule.Time, out _))
        {
            return "Schedule time must be in HH:mm (24-hour) format.";
        }
        if (schedule.Frequency == ScheduleFrequency.Weekly && (schedule.DaysOfWeek is not { Count: > 0 } || schedule.DaysOfWeek.Any(d => !Enum.IsDefined(d))))
        {
            return "Select at least one day of the week for a weekly schedule.";
        }
        if (schedule.Frequency == ScheduleFrequency.Monthly && schedule.DayOfMonth is < 1 or > 31)
        {
            return "Day of month must be between 1 and 31.";
        }
        if (!ScheduleCalculator.TryFindTimeZone(schedule.TimeZoneId, out _))
        {
            return "Time zone is not valid.";
        }
        schedule.DaysOfWeek ??= new List<DayOfWeek>();

        if (input.Scope is { Mode: ReportScopeMode.Selected } scope)
        {
            var uids = (scope.CompanyUids ?? new List<string>()).Concat(scope.ResellerUids ?? new List<string>()).ToList();
            if (uids.Count == 0)
            {
                return "Select at least one company or reseller, or include all organizations.";
            }
            if (uids.Count > MaxScopeOrganizations)
            {
                return $"A report can be limited to at most {MaxScopeOrganizations} organizations.";
            }
            if (uids.Any(uid => !Guid.TryParse(uid, out var g) || g == Guid.Empty))
            {
                return "One or more selected organizations are not valid.";
            }
        }
        else if (input.Scope != null && !Enum.IsDefined(input.Scope.Mode))
        {
            return "Scope is not valid.";
        }

        if (input.Email is { } email)
        {
            var recipients = (email.Recipients ?? new List<string>()).Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
            if (recipients.Count > MaxRecipients)
            {
                return $"A report can have at most {MaxRecipients} email recipients.";
            }
            if (recipients.FirstOrDefault(r => !EmailSender.IsValidAddress(r)) is { } invalid)
            {
                return $"'{invalid}' is not a valid email address.";
            }
            if (email.Enabled && recipients.Count == 0)
            {
                return "Add at least one email recipient, or turn off email delivery.";
            }
            if (email.Subject?.Length > 256)
            {
                return "Email subject must be 256 characters or fewer.";
            }
        }
        return null;
    }

    private static List<string> NormalizeUids(IEnumerable<string>? uids) =>
        (uids ?? Enumerable.Empty<string>())
            .Select(uid => Guid.Parse(uid).ToString())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}

public sealed record ReportView
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public ReportFormat Format { get; init; }
    public List<string> Metrics { get; init; } = new();
    public ReportSchedule Schedule { get; init; } = new();
    public ReportScope Scope { get; init; } = new();
    public ReportEmail Email { get; init; } = new();
    public int RetentionCount { get; init; }
    public DateTime CreatedUtc { get; init; }
    public string? CreatedBy { get; init; }
    public string? CreatedByName { get; init; }
    public DateTime UpdatedUtc { get; init; }
    public string? UpdatedBy { get; init; }
    public string? UpdatedByName { get; init; }
    public DateTime? NextRunUtc { get; init; }
    public DateTime? LastRunUtc { get; init; }
    public ReportRunStatus? LastRunStatus { get; init; }
    public bool IsRunning { get; init; }

    public static ReportView From(ReportDefinition r, ReportRunQueue queue) => new()
    {
        Id = r.Id,
        Name = r.Name,
        Description = r.Description,
        Format = r.Format,
        Metrics = r.Metrics,
        Schedule = r.Schedule,
        Scope = r.Scope,
        Email = r.Email,
        RetentionCount = r.RetentionCount,
        CreatedUtc = r.CreatedUtc,
        CreatedBy = r.CreatedBy,
        CreatedByName = r.CreatedByName,
        UpdatedUtc = r.UpdatedUtc,
        UpdatedBy = r.UpdatedBy,
        UpdatedByName = r.UpdatedByName,
        NextRunUtc = r.NextRunUtc,
        LastRunUtc = r.LastRunUtc,
        LastRunStatus = r.LastRunStatus,
        IsRunning = queue.IsActive(r.Id),
    };
}

public sealed class EmailSettingsInput
{
    public SmtpSource? Source { get; set; }

    /// <summary>Password for VSPC's SMTP server; omit or null to keep the current one.</summary>
    public string? Password { get; set; }
    public bool? ClearPassword { get; set; }

    /// <summary>Sender override for VSPC's SMTP server.</summary>
    public string? From { get; set; }

    public CustomSmtpInput? Custom { get; set; }
}

public sealed class CustomSmtpInput
{
    public string? Host { get; set; }
    public int? Port { get; set; }
    public string? TlsMode { get; set; }
    public string? UserName { get; set; }

    /// <summary>Omit or null to keep the current password.</summary>
    public string? Password { get; set; }
    public bool? ClearPassword { get; set; }
    public string? From { get; set; }
    public string? SenderName { get; set; }
}

public sealed class TestEmailInput
{
    public string? To { get; set; }
}

public sealed class GeneralSettingsInput
{
    public RunLogLevel? RunLogLevel { get; set; }
}

public sealed class SendRunInput
{
    /// <summary>Who gets the file this time; null sends to the report's recipients.</summary>
    public List<string>? Recipients { get; set; }
}
