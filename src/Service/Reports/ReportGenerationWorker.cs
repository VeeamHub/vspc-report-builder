using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ReportBuilder.Service.Reports;

/// <summary>Processes queued report generations one at a time.</summary>
public sealed class ReportGenerationWorker : BackgroundService
{
    private readonly ReportRunQueue _queue;
    private readonly ReportGenerator _generator;
    private readonly ILogger<ReportGenerationWorker> _logger;

    public ReportGenerationWorker(ReportRunQueue queue, ReportGenerator generator, ILogger<ReportGenerationWorker> logger)
    {
        _queue = queue;
        _generator = generator;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            ReportRunRequest request;
            try
            {
                request = await _queue.DequeueAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                await _generator.GenerateAsync(request.ReportId, request.Trigger, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Unhandled error while generating report {ReportId}.", request.ReportId);
            }
            finally
            {
                _queue.Complete(request.ReportId);
            }
        }
    }
}
