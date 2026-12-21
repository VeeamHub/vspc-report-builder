using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ReportBuilder.Service.Metrics;

public sealed class MetricNode
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>VSPC REST API path relative to /api/v3. Only set on leaf (selectable) nodes.</summary>
    public string? Path { get; set; }

    /// <summary>Whether the endpoint accepts limit/offset paging. Defaults to true when omitted.</summary>
    public bool? Paged { get; set; }

    /// <summary>Required when <see cref="Path"/> has parameters: the metric that supplies the last parameter's values.</summary>
    public MetricSourceNode? Source { get; set; }

    public List<MetricNode>? Children { get; set; }
}

public sealed class MetricSourceNode
{
    public string MetricId { get; set; } = string.Empty;
    public string Parameter { get; set; } = string.Empty;

    /// <summary>Property (dot-separated for nested values) read from each item returned by the source metric.</summary>
    public string Field { get; set; } = string.Empty;
}

public sealed record MetricSource(string MetricId, string Parameter, string Field);

public sealed class MetricCatalogDocument
{
    public string? Version { get; set; }
    public List<MetricNode> Sections { get; set; } = new();
}

/// <summary>Selectable metric with its position in the catalog hierarchy.</summary>
public sealed record MetricDefinition(
    string Id,
    string Name,
    string Path,
    bool Paged,
    IReadOnlyList<string> Breadcrumb,
    IReadOnlyList<string> Parameters,
    MetricSource? Source)
{
    public string FullName => string.Join(" > ", Breadcrumb);
}

/// <summary>
/// Hierarchical catalog of VSPC REST API resources that can be included in reports.
/// The built-in catalog can be replaced by placing metric-catalog.json in the plugin data directory.
/// </summary>
public sealed class MetricCatalog
{
    public const string OverrideFileName = "metric-catalog.json";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Regex ParameterPattern = new(@"\{([A-Za-z0-9_]+)\}", RegexOptions.Compiled);

    private readonly Dictionary<string, MetricDefinition> _metrics = new(StringComparer.Ordinal);

    public MetricCatalog(IOptions<ReportBuilderOptions> options, ILogger<MetricCatalog> logger)
    {
        var overridePath = System.IO.Path.Combine(options.Value.ResolveDataDirectory(), OverrideFileName);
        Document = File.Exists(overridePath) ? LoadFromFile(overridePath, logger) : LoadEmbedded();
        foreach (var section in Document.Sections)
        {
            Index(section, new List<string>());
        }
        ValidateSources();
    }

    public MetricCatalogDocument Document { get; }

    public bool TryGet(string metricId, out MetricDefinition definition) => _metrics.TryGetValue(metricId, out definition!);

    private void Index(MetricNode node, List<string> parents)
    {
        if (string.IsNullOrWhiteSpace(node.Id) || string.IsNullOrWhiteSpace(node.Name))
        {
            throw new InvalidOperationException("Every metric catalog node must have an 'id' and 'name'.");
        }

        var breadcrumb = new List<string>(parents) { node.Name };
        if (node.Children is { Count: > 0 })
        {
            if (node.Path != null)
            {
                throw new InvalidOperationException($"Metric catalog node '{node.Id}' cannot have both 'path' and 'children'.");
            }
            foreach (var child in node.Children)
            {
                Index(child, breadcrumb);
            }
            return;
        }

        if (!IsSafeRelativePath(node.Path))
        {
            throw new InvalidOperationException($"Metric catalog node '{node.Id}' has an invalid 'path'. Paths must be relative to /api/v3 and start with '/'.");
        }

        var parameters = ParameterPattern.Matches(node.Path!).Select(m => m.Groups[1].Value).ToList();
        if (node.Path!.Count(c => c == '{') != parameters.Count || node.Path!.Count(c => c == '}') != parameters.Count)
        {
            throw new InvalidOperationException($"Metric catalog node '{node.Id}' has malformed path parameters.");
        }

        MetricSource? source = null;
        if (parameters.Count > 0)
        {
            if (node.Source == null || string.IsNullOrWhiteSpace(node.Source.MetricId) || string.IsNullOrWhiteSpace(node.Source.Field))
            {
                throw new InvalidOperationException($"Metric catalog node '{node.Id}' has path parameters and requires a 'source'.");
            }
            if (node.Source.Parameter != parameters[^1])
            {
                throw new InvalidOperationException($"Metric catalog node '{node.Id}': source must supply the last path parameter '{parameters[^1]}'.");
            }
            source = new MetricSource(node.Source.MetricId, node.Source.Parameter, node.Source.Field);
        }

        if (!_metrics.TryAdd(node.Id, new MetricDefinition(node.Id, node.Name, node.Path!, node.Paged ?? true, breadcrumb, parameters, source)))
        {
            throw new InvalidOperationException($"Duplicate metric catalog id '{node.Id}'.");
        }
    }

    // A source must provide every parameter except the last one through its own path, which also rules out cycles.
    private void ValidateSources()
    {
        foreach (var metric in _metrics.Values.Where(m => m.Source != null))
        {
            if (!_metrics.TryGetValue(metric.Source!.MetricId, out var source))
            {
                throw new InvalidOperationException($"Metric '{metric.Id}' references unknown source metric '{metric.Source.MetricId}'.");
            }
            if (!source.Parameters.SequenceEqual(metric.Parameters.Take(metric.Parameters.Count - 1)))
            {
                throw new InvalidOperationException($"Source metric '{source.Id}' of '{metric.Id}' must have path parameters [{string.Join(", ", metric.Parameters.SkipLast(1))}].");
            }
        }
    }

    // Paths are appended to the VSPC REST base address, so reject anything that could redirect the request elsewhere.
    private static bool IsSafeRelativePath(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && path.StartsWith('/')
        && !path.StartsWith("//", StringComparison.Ordinal)
        && !path.Contains("..", StringComparison.Ordinal)
        && !path.Contains('\\')
        && !path.Contains('#')
        && !path.Contains("://", StringComparison.Ordinal);

    private static MetricCatalogDocument LoadEmbedded()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ReportBuilder.Service.metric-catalog.json")
            ?? throw new InvalidOperationException("Embedded metric catalog not found.");
        return JsonSerializer.Deserialize<MetricCatalogDocument>(stream, JsonOptions)
            ?? throw new InvalidOperationException("Embedded metric catalog is empty.");
    }

    private static MetricCatalogDocument LoadFromFile(string path, ILogger logger)
    {
        logger.LogInformation("Loading metric catalog override from '{Path}'.", path);
        using var stream = File.OpenRead(path);
        var document = JsonSerializer.Deserialize<MetricCatalogDocument>(stream, JsonOptions);
        if (document?.Sections is not { Count: > 0 })
        {
            throw new InvalidOperationException($"Metric catalog '{path}' does not contain any sections.");
        }
        return document;
    }
}
