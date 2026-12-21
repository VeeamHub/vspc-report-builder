using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using ReportBuilder.Service.Vspc;

namespace ReportBuilder.Service.Reports;

public static class Plural
{
    /// <summary>"1 row", "2 rows".</summary>
    public static string Of(int count, string noun) => $"{count} {noun}{(count == 1 ? string.Empty : "s")}";
}

/// <summary>
/// Collects a run's log entries at or above the configured level. Safe to call from parallel requests.
/// The number of entries is capped so a Debug-level run over thousands of items can't grow without bound.
/// </summary>
public sealed class RunLog
{
    public const int MaxEntries = 5000;

    private readonly List<RunLogEntry> _entries = new();
    private readonly object _sync = new();
    private bool _capped;

    public RunLog(RunLogLevel level)
    {
        Level = level;
    }

    public RunLogLevel Level { get; }

    public bool IsEnabled(RunLogLevel level) => level <= Level;

    public void Error(string message) => Add(RunLogLevel.Error, message);

    public void Warning(string message) => Add(RunLogLevel.Warning, message);

    public void Information(string message) => Add(RunLogLevel.Information, message);

    public void Debug(string message) => Add(RunLogLevel.Debug, message);

    public void Add(RunLogLevel level, string message)
    {
        if (!IsEnabled(level))
        {
            return;
        }

        lock (_sync)
        {
            if (_entries.Count < MaxEntries)
            {
                _entries.Add(new RunLogEntry { TimeUtc = DateTime.UtcNow, Level = level, Message = message });
            }
            else if (!_capped)
            {
                _capped = true;
                _entries.Add(new RunLogEntry
                {
                    TimeUtc = DateTime.UtcNow,
                    Level = RunLogLevel.Warning,
                    Message = $"The log reached {MaxEntries} entries; later entries were not recorded. Use a lower log level for runs this large.",
                });
            }
        }
    }

    public List<RunLogEntry> Snapshot()
    {
        lock (_sync)
        {
            return new List<RunLogEntry>(_entries);
        }
    }
}

/// <summary>Records every VSPC REST call of a run at Debug level: path, rows, and how long it took.</summary>
public sealed class LoggingCollectionReader : IVspcCollectionReader
{
    private readonly IVspcCollectionReader _inner;
    private readonly RunLog _log;

    public LoggingCollectionReader(IVspcCollectionReader inner, RunLog log)
    {
        _inner = inner;
        _log = log;
    }

    public async Task<CollectionResult> GetAllAsync(string apiPath, bool paged, int maxRows, CancellationToken cancellationToken)
    {
        if (!_log.IsEnabled(RunLogLevel.Debug))
        {
            return await _inner.GetAllAsync(apiPath, paged, maxRows, cancellationToken);
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var result = await _inner.GetAllAsync(apiPath, paged, maxRows, cancellationToken);
            _log.Debug($"GET /api/v3{apiPath}: {Plural.Of(result.Items.Count, "row")}{(result.Truncated ? " (truncated)" : string.Empty)} in {stopwatch.ElapsedMilliseconds} ms.");
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Debug($"GET /api/v3{apiPath} failed after {stopwatch.ElapsedMilliseconds} ms: {ex.Message}");
            throw;
        }
    }
}
