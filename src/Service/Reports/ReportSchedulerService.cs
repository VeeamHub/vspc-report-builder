using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ReportBuilder.Service.Reports;

/// <summary>Periodically queues reports whose next scheduled run is due.</summary>
public sealed class ReportSchedulerService : BackgroundService
{
    private readonly ReportStore _store;
    private readonly ReportRunQueue _queue;
    private readonly ReportBuilderOptions _options;
    private readonly ILogger<ReportSchedulerService> _logger;

    public ReportSchedulerService(ReportStore store, ReportRunQueue queue, IOptions<ReportBuilderOptions> options, ILogger<ReportSchedulerService> logger)
    {
        _store = store;
        _queue = queue;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _store.RecoverInterruptedRunsAsync(stoppingToken);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Failed to recover interrupted report runs.");
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, _options.SchedulerIntervalSeconds)));
        do
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Report scheduler iteration failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task TickAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        foreach (var report in await _store.GetReportsAsync(ct))
        {
            if (!report.Schedule.Enabled)
            {
                continue;
            }

            if (report.NextRunUtc == null)
            {
                await _store.UpdateReportAsync(report.Id, r => r.NextRunUtc = ScheduleCalculator.GetNextRunUtc(r.Schedule, now), ct);
                continue;
            }

            if (report.NextRunUtc > now)
            {
                continue;
            }

            if (_queue.TryEnqueue(report.Id, ReportRunTrigger.Schedule))
            {
                _logger.LogInformation("Scheduled run of report {ReportId} queued (due {DueUtc:u}).", report.Id, report.NextRunUtc);
            }
            else
            {
                _logger.LogWarning("Skipping scheduled run of report {ReportId}: previous generation is still in progress.", report.Id);
            }

            await _store.UpdateReportAsync(report.Id, r => r.NextRunUtc = ScheduleCalculator.GetNextRunUtc(r.Schedule, now), ct);
        }
    }
}
