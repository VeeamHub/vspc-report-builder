using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace ReportBuilder.Service.Reports;

public sealed record ReportRunRequest(Guid ReportId, ReportRunTrigger Trigger);

/// <summary>Queue of pending report generations. A report can be queued or running only once at a time.</summary>
public sealed class ReportRunQueue
{
    private readonly Channel<ReportRunRequest> _channel = Channel.CreateUnbounded<ReportRunRequest>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<Guid, byte> _active = new();

    public bool TryEnqueue(Guid reportId, ReportRunTrigger trigger)
    {
        if (!_active.TryAdd(reportId, 0))
        {
            return false;
        }

        if (!_channel.Writer.TryWrite(new ReportRunRequest(reportId, trigger)))
        {
            _active.TryRemove(reportId, out _);
            return false;
        }
        return true;
    }

    public bool IsActive(Guid reportId) => _active.ContainsKey(reportId);

    public ValueTask<ReportRunRequest> DequeueAsync(CancellationToken ct) => _channel.Reader.ReadAsync(ct);

    public void Complete(Guid reportId) => _active.TryRemove(reportId, out _);
}
