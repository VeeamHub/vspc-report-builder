using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ReportBuilder.Service.Email;
using ReportBuilder.Service.Metrics;
using ReportBuilder.Service.Settings;
using ReportBuilder.Service.Vspc;

namespace ReportBuilder.Service.Reports;

public sealed class ReportGenerator
{
    private readonly ReportStore _store;
    private readonly MetricCatalog _catalog;
    private readonly VspcRestClient _restClient;
    private readonly ReportMailer _mailer;
    private readonly PluginSettingsStore _settings;
    private readonly ReportBuilderOptions _options;
    private readonly ILogger<ReportGenerator> _logger;

    public ReportGenerator(
        ReportStore store,
        MetricCatalog catalog,
        VspcRestClient restClient,
        ReportMailer mailer,
        PluginSettingsStore settings,
        IOptions<ReportBuilderOptions> options,
        ILogger<ReportGenerator> logger)
    {
        _store = store;
        _catalog = catalog;
        _restClient = restClient;
        _mailer = mailer;
        _settings = settings;
        _options = options.Value;
        _logger = logger;
    }

    public async Task GenerateAsync(Guid reportId, ReportRunTrigger trigger, CancellationToken ct)
    {
        var report = await _store.GetReportAsync(reportId, ct);
        if (report == null)
        {
            _logger.LogInformation("Skipping generation of deleted report {ReportId}.", reportId);
            return;
        }

        var level = (await _settings.GetAsync(ct)).RunLogLevel;
        var log = new RunLog(level);
        var run = new ReportRun
        {
            Id = Guid.NewGuid(),
            ReportId = report.Id,
            Trigger = trigger,
            Status = ReportRunStatus.Running,
            StartedUtc = DateTime.UtcNow,
            Format = report.Format,
            LogLevel = level,
        };
        log.Information($"{(trigger == ReportRunTrigger.Schedule ? "Scheduled" : "Manual")} run started: {Plural.Of(report.Metrics.Count, "metric")}, {report.Format.ToString().ToUpperInvariant()} output.");
        await _store.SaveRunAsync(run, ct);
        _logger.LogInformation("Generating report '{ReportName}' ({ReportId}), run {RunId}, trigger {Trigger}.", report.Name, report.Id, run.Id, trigger);

        // Debug level records every VSPC REST call; at other levels the wrapper passes calls straight through.
        IVspcCollectionReader reader = new LoggingCollectionReader(_restClient, log);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            // A scope that cannot be resolved fails the run rather than falling back to portal-wide data.
            var scope = await ScopeFilter.CreateAsync(report.Scope, reader, ct);
            log.Information(scope.IsRestricted
                ? $"Limited to: {string.Join("; ", scope.Description)}."
                : "Includes all organizations.");

            var sections = await CollectAsync(report, run, scope, reader, log, ct);
            var failed = sections.Count(s => s.Error != null);

            var filePath = _store.GetRunFilePath(run);
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            var tempPath = filePath + ".tmp";
            await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await ReportWriter.WriteAsync(stream, report.Format, report, run, sections, ct, scope.IsRestricted ? scope.Description : null);
            }
            File.Move(tempPath, filePath, overwrite: true);

            run.FileName = BuildDownloadFileName(report, run);
            run.FileSizeBytes = new FileInfo(filePath).Length;
            log.Information($"Wrote {run.FileName} ({FormatSize(run.FileSizeBytes.Value)}).");
            run.Status = failed == 0 ? ReportRunStatus.Success
                : failed == sections.Count ? ReportRunStatus.Failed
                : ReportRunStatus.PartialSuccess;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            run.Status = ReportRunStatus.Failed;
            Note(run, log, RunLogLevel.Error, "Report generation was cancelled because the service is stopping.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Report generation failed for report {ReportId}, run {RunId}.", report.Id, run.Id);
            run.Status = ReportRunStatus.Failed;
            Note(run, log, RunLogLevel.Error, $"Report generation failed: {ex.Message}");
        }

        log.Information($"Finished with status {run.Status} in {stopwatch.Elapsed.TotalSeconds:0.0} s.");
        run.FinishedUtc = DateTime.UtcNow;
        run.Log = log.Snapshot();
        await _store.SaveRunAsync(run, CancellationToken.None);
        await _store.UpdateReportAsync(report.Id, r =>
        {
            r.LastRunUtc = run.StartedUtc;
            r.LastRunStatus = run.Status;
        }, CancellationToken.None);
        await _store.ApplyRetentionAsync(report.Id, report.RetentionCount, CancellationToken.None);

        // Scheduled runs are delivered by email when the report asks for it; manual runs are sent with the Send action.
        if (trigger == ReportRunTrigger.Schedule && report.Email.Enabled && run.FileName != null && run.Status != ReportRunStatus.Failed)
        {
            try
            {
                await _mailer.SendAsync(report, run, CancellationToken.None);
                log.Information($"Emailed to {string.Join(", ", report.Email.Recipients)}.");
                _logger.LogInformation("Emailed report {ReportId}, run {RunId} to {Count} recipients.", report.Id, run.Id, report.Email.Recipients.Count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Email delivery failed for report {ReportId}, run {RunId}.", report.Id, run.Id);
                Note(run, log, RunLogLevel.Error, $"Email delivery failed: {ex.Message}");
            }
            run.Log = log.Snapshot();
            await _store.SaveRunAsync(run, CancellationToken.None);
        }

        _logger.LogInformation("Report {ReportId}, run {RunId} finished with status {Status}.", report.Id, run.Id, run.Status);
    }

    /// <summary>Warnings and errors also go to the run's message list, which the History grid and report emails show.</summary>
    private static void Note(ReportRun run, RunLog log, RunLogLevel level, string message)
    {
        run.Messages.Add(message);
        log.Add(level, message);
    }

    private async Task<List<MetricSection>> CollectAsync(
        ReportDefinition report, ReportRun run, ScopeFilter scope, IVspcCollectionReader reader, RunLog log, CancellationToken ct)
    {
        var sections = new List<MetricSection>();
        var collector = new MetricCollector(reader, _catalog, _options, scope, log);
        var order = 0;
        foreach (var metricId in report.Metrics)
        {
            order++;
            if (!_catalog.TryGet(metricId, out var metric))
            {
                var message = $"Metric '{metricId}' is no longer available in the metric catalog.";
                Note(run, log, RunLogLevel.Error, message);
                sections.Add(new MetricSection { Order = order, MetricId = metricId, Name = metricId, Error = message });
                continue;
            }

            var endpoint = "/api/v3" + metric.Path;
            var stopwatch = Stopwatch.StartNew();
            log.Debug($"{metric.FullName}: collecting from {endpoint}.");
            try
            {
                var result = await collector.CollectAsync(metric, ct);
                if (result.Truncated)
                {
                    Note(run, log, RunLogLevel.Warning, $"{metric.FullName}: output truncated (MaxRowsPerMetric {_options.MaxRowsPerMetric}).");
                }
                foreach (var warning in result.Warnings)
                {
                    Note(run, log, RunLogLevel.Warning, $"{metric.FullName}: {warning}");
                }
                log.Information($"{metric.FullName}: {Plural.Of(result.Items.Count, "row")} in {stopwatch.Elapsed.TotalSeconds:0.0} s.");
                sections.Add(new MetricSection
                {
                    Order = order,
                    MetricId = metric.Id,
                    Name = metric.FullName,
                    Endpoint = endpoint,
                    Items = result.Items,
                    Truncated = result.Truncated,
                    Warnings = result.Warnings,
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Failed to collect metric {MetricId} from {Endpoint}.", metric.Id, endpoint);
                Note(run, log, RunLogLevel.Error, $"{metric.FullName}: {ex.Message}");
                sections.Add(new MetricSection { Order = order, MetricId = metric.Id, Name = metric.FullName, Endpoint = endpoint, Error = ex.Message });
            }
        }
        return sections;
    }

    private static string FormatSize(long bytes) =>
        bytes < 1024 ? $"{bytes} B" : bytes < 1024 * 1024 ? $"{bytes / 1024.0:0.0} KB" : $"{bytes / (1024.0 * 1024):0.0} MB";

    private static string BuildDownloadFileName(ReportDefinition report, ReportRun run)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safeName = new string(report.Name.Select(c => invalid.Contains(c) || char.IsWhiteSpace(c) ? '_' : c).ToArray()).Trim('_', '.');
        if (string.IsNullOrEmpty(safeName))
        {
            safeName = "report";
        }
        var extension = run.Format == ReportFormat.Csv ? "csv" : "json";
        return $"{safeName}_{run.StartedUtc:yyyyMMdd_HHmmss}.{extension}";
    }
}
