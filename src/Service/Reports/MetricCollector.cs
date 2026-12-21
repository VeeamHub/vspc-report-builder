using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ReportBuilder.Service.Metrics;
using ReportBuilder.Service.Vspc;

namespace ReportBuilder.Service.Reports;

public sealed record MetricData(IReadOnlyList<JsonNode?> Items, bool Truncated, IReadOnlyList<string> Warnings);

/// <summary>Path parameter values for one call, plus the organizations the source items they came from belong to.</summary>
internal sealed record Binding(IReadOnlyDictionary<string, string> Values, IReadOnlyCollection<string> Organizations)
{
    public static readonly Binding Empty = new(new Dictionary<string, string>(), Array.Empty<string>());
}

/// <summary>
/// Collects metric data for one report run. Metrics with path parameters are resolved by first reading their
/// source metric and calling the endpoint once per source item. Responses are cached for the lifetime of the run.
/// </summary>
public sealed class MetricCollector
{
    /// <summary>Property added to each row of a parameterized metric with the path parameter values used.</summary>
    public const string ParametersProperty = "_parameters";

    private const int MaxParameterValueLength = 512;
    private static readonly Regex ParameterPattern = new(@"\{([A-Za-z0-9_]+)\}", RegexOptions.Compiled);

    private readonly IVspcCollectionReader _reader;
    private readonly MetricCatalog _catalog;
    private readonly int _maxRows;
    private readonly int _maxRequests;
    private readonly int _parallelism;
    private readonly ScopeFilter _scope;
    private readonly RunLog? _log;
    private readonly ConcurrentDictionary<string, Lazy<Task<CollectionResult>>> _cache = new(StringComparer.Ordinal);

    public MetricCollector(IVspcCollectionReader reader, MetricCatalog catalog, ReportBuilderOptions options, ScopeFilter? scope = null, RunLog? log = null)
    {
        _scope = scope ?? ScopeFilter.Unrestricted;
        _log = log;
        _reader = reader;
        _catalog = catalog;
        _maxRows = Math.Max(1, options.MaxRowsPerMetric);
        _maxRequests = Math.Max(1, options.MaxRequestsPerMetric);
        _parallelism = Math.Clamp(options.MaxParallelRequests, 1, 16);
    }

    public async Task<MetricData> CollectAsync(MetricDefinition metric, CancellationToken ct)
    {
        var warnings = new List<string>();
        var rowsAreOrganizations = ScopeFilter.IsOrganizationListPath(metric.Path);

        if (metric.Source == null)
        {
            var single = await FetchAsync(metric, Binding.Empty, ct);
            var kept = single.Items.Where(item => _scope.Allows(ScopeFilter.GetOrganizations(item, rowsAreOrganizations))).ToList();
            WarnAboutScope(single.Items.Count, kept.Count, warnings);
            return new MetricData(kept, single.Truncated, warnings);
        }

        var bindings = await ResolveBindingsAsync(metric, warnings, ct);
        if (bindings.Count == 0)
        {
            warnings.Add(_scope.IsRestricted
                ? "No source items belong to the selected companies, so this endpoint was not called."
                : "The source endpoint returned no items, so this endpoint was not called.");
            return new MetricData(Array.Empty<JsonNode?>(), false, warnings);
        }

        var truncated = false;
        if (bindings.Count > _maxRequests)
        {
            warnings.Add($"Called for the first {_maxRequests} of {bindings.Count} source items (MaxRequestsPerMetric).");
            bindings = bindings.Take(_maxRequests).ToList();
            truncated = true;
        }

        var (results, errors) = await FetchManyAsync(metric, bindings, ct);
        ThrowOrWarnOnFailures(errors, bindings.Count, null, warnings);

        var items = new List<JsonNode?>();
        int total = 0, excluded = 0;
        for (var i = 0; i < bindings.Count; i++)
        {
            if (results[i] is not { } result)
            {
                continue;
            }
            truncated |= result.Truncated;
            foreach (var item in result.Items)
            {
                total++;
                // A row that names its own organization is judged by it; otherwise it belongs to its source item's organization.
                var own = ScopeFilter.GetOrganizations(item, rowsAreOrganizations);
                if (!_scope.Allows(own.Count > 0 ? own : bindings[i].Organizations))
                {
                    excluded++;
                    continue;
                }
                if (items.Count >= _maxRows)
                {
                    truncated = true;
                    break;
                }
                items.Add(WithParameters(item, bindings[i]));
            }
        }

        WarnAboutScope(total, total - excluded, warnings);
        return new MetricData(items, truncated, warnings);
    }

    private void WarnAboutScope(int total, int kept, List<string> warnings)
    {
        if (_scope.IsRestricted && kept < total)
        {
            warnings.Add(kept == 0
                ? (total == 1
                    ? "The only row was excluded: it does not belong to the selected companies, or it has no company information."
                    : $"All {total} rows were excluded: none belong to the selected companies, or the rows have no company information.")
                : $"{total - kept} of {total} rows were excluded because they belong to other organizations or have no company information.");
        }
    }

    /// <summary>Returns every combination of path parameter values for <paramref name="metric"/>, in source order.</summary>
    private async Task<List<Binding>> ResolveBindingsAsync(MetricDefinition metric, List<string> warnings, CancellationToken ct)
    {
        var sourceRef = metric.Source!;
        if (!_catalog.TryGet(sourceRef.MetricId, out var source))
        {
            throw new InvalidOperationException($"Source metric '{sourceRef.MetricId}' is not available.");
        }

        var parentBindings = source.Source == null
            ? new List<Binding> { Binding.Empty }
            : await ResolveBindingsAsync(source, warnings, ct);
        if (parentBindings.Count > _maxRequests)
        {
            warnings.Add($"Source '{source.FullName}' was called for the first {_maxRequests} of {parentBindings.Count} items (MaxRequestsPerMetric).");
            parentBindings = parentBindings.Take(_maxRequests).ToList();
        }

        var (results, errors) = await FetchManyAsync(source, parentBindings, ct);
        ThrowOrWarnOnFailures(errors, parentBindings.Count, source.FullName, warnings);

        var sourceRowsAreOrganizations = ScopeFilter.IsOrganizationListPath(source.Path);
        var bindings = new List<Binding>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var sourceItems = 0;
        var outOfScope = 0;
        for (var i = 0; i < parentBindings.Count; i++)
        {
            foreach (var item in results[i]?.Items ?? Array.Empty<JsonNode?>())
            {
                sourceItems++;
                var value = ReadField(item, sourceRef.Field);
                if (!IsValidParameterValue(value))
                {
                    continue;
                }

                // Out-of-scope source items are skipped here, so their child endpoints are never called.
                var own = ScopeFilter.GetOrganizations(item, sourceRowsAreOrganizations);
                var organizations = new HashSet<string>(own.Count > 0 ? own : parentBindings[i].Organizations, StringComparer.OrdinalIgnoreCase);
                if (ScopeFilter.IsOrganizationParameter(sourceRef.Parameter))
                {
                    organizations.Add(value!);
                }
                if (!_scope.Allows(organizations))
                {
                    outOfScope++;
                    continue;
                }

                var values = new Dictionary<string, string>(parentBindings[i].Values, StringComparer.Ordinal) { [sourceRef.Parameter] = value! };
                if (seen.Add(string.Join('\u001f', metric.Parameters.Select(p => values.GetValueOrDefault(p)))))
                {
                    bindings.Add(new Binding(values, organizations));
                }
            }
        }

        _log?.Debug($"{metric.FullName}: {Plural.Of(sourceItems, "item")} from '{source.FullName}' give {Plural.Of(bindings.Count, "call")} to {metric.Path}"
            + (outOfScope > 0 ? $"; {Plural.Of(outOfScope, "item")} skipped as outside the selected companies." : "."));
        return bindings;
    }

    private async Task<(CollectionResult?[] Results, string?[] Errors)> FetchManyAsync(
        MetricDefinition metric, IReadOnlyList<Binding> bindings, CancellationToken ct)
    {
        var results = new CollectionResult?[bindings.Count];
        var errors = new string?[bindings.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, bindings.Count),
            new ParallelOptions { MaxDegreeOfParallelism = _parallelism, CancellationToken = ct },
            async (i, token) =>
            {
                try
                {
                    results[i] = await FetchAsync(metric, bindings[i], token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    errors[i] = ex.Message;
                }
            });
        return (results, errors);
    }

    private Task<CollectionResult> FetchAsync(MetricDefinition metric, Binding binding, CancellationToken ct)
    {
        var path = ParameterPattern.Replace(metric.Path, m => Uri.EscapeDataString(binding.Values[m.Groups[1].Value]));
        var lazy = _cache.GetOrAdd(
            $"{path}|{metric.Paged}",
            _ => new Lazy<Task<CollectionResult>>(() => _reader.GetAllAsync(path, metric.Paged, _maxRows, ct)));
        return lazy.Value;
    }

    private static void ThrowOrWarnOnFailures(string?[] errors, int total, string? sourceName, List<string> warnings)
    {
        var failed = errors.Count(e => e != null);
        if (failed == 0)
        {
            return;
        }

        var target = sourceName == null ? "requests" : $"requests to source '{sourceName}'";
        var message = $"{failed} of {total} {target} failed. First error: {errors.First(e => e != null)}";
        if (failed == total)
        {
            throw new InvalidOperationException(message);
        }
        warnings.Add(message);
    }

    private static string? ReadField(JsonNode? item, string field)
    {
        var node = item;
        foreach (var part in field.Split('.'))
        {
            node = node is JsonObject obj && obj.TryGetPropertyValue(part, out var child) ? child : null;
        }

        return node switch
        {
            JsonValue v when v.TryGetValue<string>(out var s) => s,
            JsonValue v => v.ToJsonString(),
            _ => null,
        };
    }

    // Values are inserted into the request path, so reject anything that could change which resource is addressed.
    private static bool IsValidParameterValue(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= MaxParameterValueLength && value != "." && value != "..";

    private static JsonNode WithParameters(JsonNode? item, Binding binding)
    {
        var parameters = new JsonObject();
        foreach (var (name, value) in binding.Values)
        {
            parameters[name] = value;
        }

        var row = new JsonObject { [ParametersProperty] = parameters };
        if (item is JsonObject obj)
        {
            foreach (var (key, value) in obj)
            {
                if (key != ParametersProperty)
                {
                    row[key] = value?.DeepClone();
                }
            }
        }
        else
        {
            row["value"] = item?.DeepClone();
        }
        return row;
    }
}
