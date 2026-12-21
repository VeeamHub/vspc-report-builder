using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using ReportBuilder.Service.Reports;

namespace ReportBuilder.Service.Settings;

/// <summary>General plugin settings changed from the Settings page.</summary>
public sealed class PluginSettings
{
    /// <summary>How much detail each run records for the run details dialog.</summary>
    public RunLogLevel RunLogLevel { get; set; } = RunLogLevel.Information;
}

public sealed class PluginSettingsStore
{
    public const string FileName = "settings.json";

    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    private readonly string _path;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public PluginSettingsStore(IOptions<ReportBuilderOptions> options)
    {
        _path = Path.Combine(options.Value.ResolveDataDirectory(), FileName);
    }

    public async Task<PluginSettings> GetAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (!File.Exists(_path))
            {
                return new PluginSettings();
            }
            await using var stream = File.OpenRead(_path);
            return await JsonSerializer.DeserializeAsync<PluginSettings>(stream, JsonOptions, ct) ?? new PluginSettings();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SaveAsync(PluginSettings settings, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tempPath = _path + ".tmp";
            await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, ct);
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

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
