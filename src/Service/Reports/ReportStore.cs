using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ReportBuilder.Service.Reports;

/// <summary>File-based persistence for report definitions, run history and generated files.</summary>
public sealed class ReportStore : IDisposable
{
    public static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    private readonly string _dataDirectory;
    private readonly string _outputDirectory;
    private readonly string _reportsFile;
    private readonly string _runsFile;
    private readonly ILogger<ReportStore> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);

    private List<ReportDefinition>? _reports;
    private List<ReportRun>? _runs;

    public ReportStore(IOptions<ReportBuilderOptions> options, ILogger<ReportStore> logger)
    {
        _dataDirectory = options.Value.ResolveDataDirectory();
        _outputDirectory = Path.Combine(_dataDirectory, "Output");
        _reportsFile = Path.Combine(_dataDirectory, "reports.json");
        _runsFile = Path.Combine(_dataDirectory, "runs.json");
        _logger = logger;
    }

    public static JsonSerializerOptions CreateJsonOptions()
    {
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        jsonOptions.Converters.Add(new JsonStringEnumConverter());
        return jsonOptions;
    }

    public Task<List<ReportDefinition>> GetReportsAsync(CancellationToken ct) =>
        WithLock(() => Clone(_reports!.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList())!, ct);

    public Task<ReportDefinition?> GetReportAsync(Guid id, CancellationToken ct) =>
        WithLock(() => Clone(_reports!.FirstOrDefault(r => r.Id == id)), ct);

    public Task AddReportAsync(ReportDefinition report, CancellationToken ct) =>
        WithLockAsync(async () =>
        {
            _reports!.Add(Clone(report)!);
            await SaveReportsAsync(ct);
            return true;
        }, ct);

    /// <summary>Applies <paramref name="update"/> to the stored report and persists it. Returns the updated copy, or null if not found.</summary>
    public Task<ReportDefinition?> UpdateReportAsync(Guid id, Action<ReportDefinition> update, CancellationToken ct) =>
        WithLockAsync(async () =>
        {
            var report = _reports!.FirstOrDefault(r => r.Id == id);
            if (report == null)
            {
                return null;
            }

            update(report);
            await SaveReportsAsync(ct);
            return Clone(report);
        }, ct);

    public Task<bool> DeleteReportAsync(Guid id, CancellationToken ct) =>
        WithLockAsync(async () =>
        {
            if (_reports!.RemoveAll(r => r.Id == id) == 0)
            {
                return false;
            }

            _runs!.RemoveAll(r => r.ReportId == id);
            await SaveReportsAsync(ct);
            await SaveRunsAsync(ct);
            TryDeleteDirectory(GetReportOutputDirectory(id));
            return true;
        }, ct);

    public Task<List<ReportRun>> GetRunsAsync(Guid reportId, CancellationToken ct) =>
        WithLock(() => Clone(_runs!.Where(r => r.ReportId == reportId).OrderByDescending(r => r.StartedUtc).ToList())!, ct);

    public Task<ReportRun?> GetRunAsync(Guid reportId, Guid runId, CancellationToken ct) =>
        WithLock(() => Clone(_runs!.FirstOrDefault(r => r.ReportId == reportId && r.Id == runId)), ct);

    public Task SaveRunAsync(ReportRun run, CancellationToken ct) =>
        WithLockAsync(async () =>
        {
            _runs!.RemoveAll(r => r.Id == run.Id);
            _runs.Add(Clone(run)!);
            await SaveRunsAsync(ct);
            return true;
        }, ct);

    /// <summary>Removes the oldest completed runs (and their files) beyond <paramref name="keep"/>.</summary>
    public Task ApplyRetentionAsync(Guid reportId, int keep, CancellationToken ct) =>
        WithLockAsync(async () =>
        {
            var expired = _runs!
                .Where(r => r.ReportId == reportId && r.Status != ReportRunStatus.Running)
                .OrderByDescending(r => r.StartedUtc)
                .Skip(Math.Max(1, keep))
                .ToList();
            if (expired.Count == 0)
            {
                return true;
            }

            foreach (var run in expired)
            {
                _runs!.Remove(run);
                TryDeleteFile(GetRunFilePath(run));
            }
            await SaveRunsAsync(ct);
            return true;
        }, ct);

    /// <summary>Marks runs left in the Running state by a previous process as failed.</summary>
    public Task RecoverInterruptedRunsAsync(CancellationToken ct) =>
        WithLockAsync(async () =>
        {
            var interrupted = _runs!.Where(r => r.Status == ReportRunStatus.Running).ToList();
            foreach (var run in interrupted)
            {
                run.Status = ReportRunStatus.Failed;
                run.FinishedUtc = DateTime.UtcNow;
                run.Messages.Add("Report generation was interrupted by a service restart.");
            }
            if (interrupted.Count > 0)
            {
                await SaveRunsAsync(ct);
            }
            return true;
        }, ct);

    public Task PurgeAsync(CancellationToken ct) =>
        WithLock(() =>
        {
            _reports = new List<ReportDefinition>();
            _runs = new List<ReportRun>();
            TryDeleteFile(_reportsFile);
            TryDeleteFile(_runsFile);
            TryDeleteDirectory(_outputDirectory);
            return true;
        }, ct);

    public string GetRunFilePath(ReportRun run)
    {
        var extension = run.Format == ReportFormat.Csv ? "csv" : "json";
        return Path.Combine(GetReportOutputDirectory(run.ReportId), $"{run.Id:N}.{extension}");
    }

    private string GetReportOutputDirectory(Guid reportId) => Path.Combine(_outputDirectory, reportId.ToString("N"));

    private async Task<T> WithLock<T>(Func<T> action, CancellationToken ct) =>
        await WithLockAsync(() => Task.FromResult(action()), ct);

    private async Task<T> WithLockAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (_reports == null || _runs == null)
            {
                Directory.CreateDirectory(_dataDirectory);
                _reports = await LoadAsync<ReportDefinition>(_reportsFile, ct);
                _runs = await LoadAsync<ReportRun>(_runsFile, ct);
            }
            return await action();
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<List<T>> LoadAsync<T>(string path, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return new List<T>();
        }

        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<List<T>>(stream, JsonOptions, ct) ?? new List<T>();
    }

    private Task SaveReportsAsync(CancellationToken ct) => WriteAtomicAsync(_reportsFile, _reports!, ct);

    private Task SaveRunsAsync(CancellationToken ct) => WriteAtomicAsync(_runsFile, _runs!, ct);

    private static async Task WriteAtomicAsync<T>(string path, T value, CancellationToken ct)
    {
        var tempPath = path + ".tmp";
        await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(stream, value, JsonOptions, ct);
        }
        File.Move(tempPath, path, overwrite: true);
    }

    private static T? Clone<T>(T? value) where T : class =>
        value == null ? null : JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions), JsonOptions);

    private void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to delete file '{Path}'.", path);
        }
    }

    private void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to delete directory '{Path}'.", path);
        }
    }

    public void Dispose() => _lock.Dispose();
}
