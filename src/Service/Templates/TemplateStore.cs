using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;

namespace ReportBuilder.Service.Templates;

/// <summary>A reusable report starting point: a name, a description, a version and the ordered metric list.</summary>
public sealed class ReportTemplate
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>
    /// Starts at 1 and goes up by one each time the template is changed. Set by the plugin, never by the user.
    /// Templates saved before 1.0.20 may hold text such as "2.0" or nothing; they read as 2 and 1.
    /// </summary>
    [JsonConverter(typeof(TemplateVersionConverter))]
    public int Version { get; set; } = 1;

    /// <summary>Metric IDs; list order is the order in reports created from the template.</summary>
    public List<string> Metrics { get; set; } = new();

    /// <summary>When the template was last saved, edited or imported. Null for templates saved before 1.0.17.</summary>
    public DateTime? ModifiedUtc { get; set; }

    /// <summary>VSPC user UID of whoever last changed the template; the name is kept so it survives a rename.</summary>
    public string? ModifiedBy { get; set; }
    public string? ModifiedByName { get; set; }
}

/// <summary>The part of a template a user writes.</summary>
public sealed record TemplateContent(string Name, string? Description, IReadOnlyList<string> Metrics);

/// <summary>Reads template versions leniently: a whole number, or the whole-number part of text such as "2.0"; anything else is 1.</summary>
public static class TemplateVersion
{
    public static int Parse(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetDecimal(out var number) => Clamp(number),
        JsonValueKind.String => Parse(value.GetString()),
        _ => 1,
    };

    public static int Parse(string? text)
    {
        var digits = new string((text ?? string.Empty).Trim().TrimStart('v', 'V').TakeWhile(char.IsDigit).ToArray());
        return decimal.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? Clamp(number) : 1;
    }

    private static int Clamp(decimal number) => number < 1 ? 1 : number > int.MaxValue ? int.MaxValue : (int)decimal.Truncate(number);
}

public sealed class TemplateVersionConverter : JsonConverter<int>
{
    public override bool HandleNull => true;

    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        return TemplateVersion.Parse(document.RootElement);
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}

/// <summary>Who is changing a template, from the request.</summary>
public sealed record TemplateAuthor(string? UserUid, string? UserName);

public enum TemplateUpdateResult
{
    Updated,
    NotFound,
    NameTaken,
}

/// <summary>Template storage in templates.json in the plugin data directory.</summary>
public sealed class TemplateStore
{
    public const string FileName = "templates.json";
    public const int MaxNameLength = 128;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _path;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public TemplateStore(IOptions<ReportBuilderOptions> options)
    {
        _path = Path.Combine(options.Value.ResolveDataDirectory(), FileName);
    }

    public Task<List<ReportTemplate>> GetAllAsync(CancellationToken ct) =>
        WithLockAsync(templates => Task.FromResult(templates.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Select(Copy).ToList()), ct);

    public Task<ReportTemplate?> GetAsync(Guid id, CancellationToken ct) =>
        WithLockAsync(templates => Task.FromResult(templates.FirstOrDefault(t => t.Id == id) is { } t ? Copy(t) : null), ct);

    /// <summary>
    /// Adds a template at <paramref name="version"/> (1 unless an imported file says otherwise). With <paramref name="renameIfTaken"/>,
    /// a taken name gets a " (2)", " (3)" ... suffix; otherwise a taken name returns null.
    /// </summary>
    public Task<ReportTemplate?> AddAsync(TemplateContent content, bool renameIfTaken, TemplateAuthor? author, CancellationToken ct, int version = 1) =>
        WithLockAsync(async templates =>
        {
            var name = content.Name;
            if (IsTaken(templates, name, null))
            {
                if (!renameIfTaken)
                {
                    return null;
                }
                name = UniqueName(templates, content.Name);
            }

            var template = new ReportTemplate { Id = Guid.NewGuid(), Version = Math.Max(1, version) };
            Apply(template, content with { Name = name }, author);
            templates.Add(template);
            await SaveAsync(templates, ct);
            return (ReportTemplate?)Copy(template);
        }, ct);

    /// <summary>Changes a template's name, description and metrics, and raises its version by one. The new name must not belong to another template.</summary>
    public Task<(TemplateUpdateResult Result, ReportTemplate? Template)> UpdateAsync(Guid id, TemplateContent content, TemplateAuthor? author, CancellationToken ct) =>
        WithLockAsync(async templates =>
        {
            var template = templates.FirstOrDefault(t => t.Id == id);
            if (template == null)
            {
                return (TemplateUpdateResult.NotFound, (ReportTemplate?)null);
            }
            if (IsTaken(templates, content.Name, id))
            {
                return (TemplateUpdateResult.NameTaken, null);
            }

            Apply(template, content, author);
            template.Version = NextVersion(template.Version);
            await SaveAsync(templates, ct);
            return (TemplateUpdateResult.Updated, Copy(template));
        }, ct);

    /// <summary>
    /// Replaces the content of the template with the same name (ignoring case), keeping its ID and name; adds it when there is none.
    /// The version becomes the file's <paramref name="fileVersion"/> or one more than the existing version, whichever is higher, so a
    /// template copied between servers keeps its version number and a version never goes down.
    /// Returns the saved template and whether an existing one was replaced.
    /// </summary>
    public Task<(ReportTemplate Template, bool Overwritten)> AddOrOverwriteAsync(TemplateContent content, TemplateAuthor? author, CancellationToken ct, int fileVersion = 1) =>
        WithLockAsync(async templates =>
        {
            var template = templates.FirstOrDefault(t => string.Equals(t.Name, content.Name, StringComparison.OrdinalIgnoreCase));
            var overwritten = template != null;
            if (template == null)
            {
                template = new ReportTemplate { Id = Guid.NewGuid(), Version = Math.Max(1, fileVersion) };
                templates.Add(template);
            }
            else
            {
                // Only the content is replaced; the template keeps its name as written, whatever the file's capitalization.
                content = content with { Name = template.Name };
                template.Version = Math.Max(NextVersion(template.Version), fileVersion);
            }

            Apply(template, content, author);
            await SaveAsync(templates, ct);
            return (Copy(template), overwritten);
        }, ct);

    public Task<bool> DeleteAsync(Guid id, CancellationToken ct) =>
        WithLockAsync(async templates =>
        {
            if (templates.RemoveAll(t => t.Id == id) == 0)
            {
                return false;
            }
            await SaveAsync(templates, ct);
            return true;
        }, ct);

    public void Purge()
    {
        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }

    private static void Apply(ReportTemplate template, TemplateContent content, TemplateAuthor? author)
    {
        template.Name = content.Name;
        template.Description = content.Description;
        template.Metrics = content.Metrics.ToList();
        template.ModifiedUtc = DateTime.UtcNow;
        template.ModifiedBy = author?.UserUid;
        template.ModifiedByName = author?.UserName;
    }

    private static int NextVersion(int version) => version == int.MaxValue ? version : version + 1;

    private static string UniqueName(List<ReportTemplate> templates, string name)
    {
        var candidate = name;
        for (var n = 2; IsTaken(templates, candidate, null); n++)
        {
            var suffix = $" ({n})";
            candidate = (name.Length + suffix.Length > MaxNameLength ? name[..(MaxNameLength - suffix.Length)] : name) + suffix;
        }
        return candidate;
    }

    private static bool IsTaken(IEnumerable<ReportTemplate> templates, string name, Guid? exceptId) =>
        templates.Any(t => t.Id != exceptId && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

    private static ReportTemplate Copy(ReportTemplate t) =>
        new()
        {
            Id = t.Id,
            Name = t.Name,
            Description = t.Description,
            Version = t.Version,
            Metrics = t.Metrics.ToList(),
            ModifiedUtc = t.ModifiedUtc,
            ModifiedBy = t.ModifiedBy,
            ModifiedByName = t.ModifiedByName,
        };

    // The file is small, so it is read for every operation; that keeps it correct after a purge or manual edit.
    private async Task<T> WithLockAsync<T>(Func<List<ReportTemplate>, Task<T>> action, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var templates = new List<ReportTemplate>();
            if (File.Exists(_path))
            {
                await using var stream = File.OpenRead(_path);
                templates = await JsonSerializer.DeserializeAsync<List<ReportTemplate>>(stream, JsonOptions, ct) ?? new List<ReportTemplate>();
            }
            return await action(templates);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task SaveAsync(List<ReportTemplate> templates, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tempPath = _path + ".tmp";
        await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(stream, templates, JsonOptions, ct);
        }
        File.Move(tempPath, _path, overwrite: true);
    }
}
