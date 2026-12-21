using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using ReportBuilder.Service.Metrics;

namespace ReportBuilder.Service.Templates;

/// <summary>A template that ships with the plugin. Read-only: it can be used, exported or copied, but not changed.</summary>
public sealed class BuiltInTemplate
{
    /// <summary>Stable ID such as "daily-health-check", kept across plugin releases.</summary>
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string? Description { get; init; }

    /// <summary>Raised in builtin-templates.json whenever a plugin release changes the template.</summary>
    public int Version { get; init; } = 1;

    /// <summary>Metric IDs in report order, limited to metrics the current catalog offers.</summary>
    public List<string> Metrics { get; init; } = new();
}

/// <summary>The templates in the embedded builtin-templates.json, loaded once at startup.</summary>
public sealed class BuiltInTemplates
{
    public const string ResourceName = "ReportBuilder.Service.builtin-templates.json";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public BuiltInTemplates(MetricCatalog catalog, ILogger<BuiltInTemplates> logger)
    {
        All = Load(catalog, logger);
    }

    public IReadOnlyList<BuiltInTemplate> All { get; }

    public static List<BuiltInTemplate> ReadEmbedded()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("Embedded built-in templates not found.");
        return JsonSerializer.Deserialize<List<BuiltInTemplate>>(stream, JsonOptions)
            ?? throw new InvalidOperationException("Embedded built-in templates are empty.");
    }

    // A catalog override in the data directory may leave some metrics out; those are dropped (and logged), and a
    // template left with no metrics is not offered.
    private static List<BuiltInTemplate> Load(MetricCatalog catalog, ILogger logger)
    {
        var templates = new List<BuiltInTemplate>();
        foreach (var template in ReadEmbedded())
        {
            var known = template.Metrics.Where(id => catalog.TryGet(id, out _)).ToList();
            if (known.Count < template.Metrics.Count)
            {
                logger.LogWarning(
                    "Built-in template '{Template}': {Count} metric(s) are not in the metric catalog and were left out: {Metrics}.",
                    template.Name,
                    template.Metrics.Count - known.Count,
                    string.Join(", ", template.Metrics.Except(known)));
            }
            if (known.Count == 0)
            {
                continue;
            }
            templates.Add(new BuiltInTemplate
            {
                Id = template.Id,
                Name = template.Name,
                Category = template.Category,
                Description = template.Description,
                Version = Math.Max(1, template.Version),
                Metrics = known,
            });
        }
        return templates;
    }
}
