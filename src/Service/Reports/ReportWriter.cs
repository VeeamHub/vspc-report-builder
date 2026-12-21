using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace ReportBuilder.Service.Reports;

public sealed class MetricSection
{
    public int Order { get; init; }
    public string MetricId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Endpoint { get; init; }
    public IReadOnlyList<JsonNode?> Items { get; init; } = Array.Empty<JsonNode?>();
    public bool Truncated { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public string? Error { get; init; }
}

public static class ReportWriter
{
    // Arrays and other non-text values in CSV cells are written as JSON, without escaping characters such as '>' or 'é'.
    private static readonly JsonSerializerOptions CellJsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <param name="scope">Names of the selected organizations, or null for a portal-wide report.</param>
    public static async Task WriteAsync(
        Stream output, ReportFormat format, ReportDefinition report, ReportRun run, IReadOnlyList<MetricSection> sections, CancellationToken ct,
        IReadOnlyList<string>? scope = null)
    {
        if (format == ReportFormat.Csv)
        {
            await WriteCsvAsync(output, report, run, sections, scope, ct);
        }
        else
        {
            await WriteJsonAsync(output, report, run, sections, scope, ct);
        }
    }

    private static async Task WriteJsonAsync(
        Stream output, ReportDefinition report, ReportRun run, IReadOnlyList<MetricSection> sections, IReadOnlyList<string>? scope, CancellationToken ct)
    {
        // The default encoder escapes HTML-sensitive and non-ASCII characters (\u003E for '>', \u00E9 for 'é').
        // Report files are downloaded, not embedded in HTML, so write them as-is; JSON-required escapes still apply.
        await using var writer = new Utf8JsonWriter(output, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
        writer.WriteStartObject();

        writer.WriteStartObject("report");
        writer.WriteString("id", report.Id);
        writer.WriteString("name", report.Name);
        writer.WriteString("description", report.Description);
        writer.WriteString("runId", run.Id);
        writer.WriteString("trigger", run.Trigger.ToString());
        writer.WriteString("generatedUtc", run.StartedUtc);
        writer.WriteStartArray("scope");
        foreach (var organization in scope ?? Array.Empty<string>())
        {
            writer.WriteStringValue(organization);
        }
        writer.WriteEndArray();
        writer.WriteEndObject();

        writer.WriteStartArray("metrics");
        foreach (var section in sections)
        {
            writer.WriteStartObject();
            writer.WriteNumber("order", section.Order);
            writer.WriteString("id", section.MetricId);
            writer.WriteString("name", section.Name);
            writer.WriteString("endpoint", section.Endpoint);
            writer.WriteNumber("count", section.Items.Count);
            writer.WriteBoolean("truncated", section.Truncated);
            if (section.Error != null)
            {
                writer.WriteString("error", section.Error);
            }
            if (section.Warnings.Count > 0)
            {
                writer.WriteStartArray("warnings");
                foreach (var warning in section.Warnings)
                {
                    writer.WriteStringValue(warning);
                }
                writer.WriteEndArray();
            }

            writer.WriteStartArray("data");
            foreach (var item in section.Items)
            {
                if (item == null)
                {
                    writer.WriteNullValue();
                }
                else
                {
                    item.WriteTo(writer);
                }
            }
            writer.WriteEndArray();
            writer.WriteEndObject();

            await writer.FlushAsync(ct);
        }
        writer.WriteEndArray();

        writer.WriteEndObject();
        await writer.FlushAsync(ct);
    }

    private static async Task WriteCsvAsync(
        Stream output, ReportDefinition report, ReportRun run, IReadOnlyList<MetricSection> sections, IReadOnlyList<string>? scope, CancellationToken ct)
    {
        await using var writer = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true);

        await WriteRowAsync(writer, new[] { "Report", report.Name });
        await WriteRowAsync(writer, new[] { "Generated (UTC)", run.StartedUtc.ToString("u", CultureInfo.InvariantCulture) });
        await WriteRowAsync(writer, new[] { "Scope", scope == null ? "All organizations" : string.Join("; ", scope) });
        await writer.WriteLineAsync();

        foreach (var section in sections)
        {
            ct.ThrowIfCancellationRequested();

            await WriteRowAsync(writer, new[] { $"#{section.Order}", section.Name, section.Endpoint ?? string.Empty });
            if (section.Error != null)
            {
                await WriteRowAsync(writer, new[] { "Error", section.Error });
            }
            else if (section.Truncated)
            {
                await WriteRowAsync(writer, new[] { "Warning", $"Output truncated to {section.Items.Count} rows." });
            }
            foreach (var warning in section.Warnings)
            {
                await WriteRowAsync(writer, new[] { "Warning", warning });
            }

            var rows = section.Items.Select(Flatten).ToList();
            var columns = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in rows.SelectMany(r => r.Keys))
            {
                if (seen.Add(key))
                {
                    columns.Add(key);
                }
            }

            if (columns.Count > 0)
            {
                await WriteRowAsync(writer, columns);
                foreach (var row in rows)
                {
                    await WriteRowAsync(writer, columns.Select(c => row.TryGetValue(c, out var v) ? v : string.Empty));
                }
            }

            await writer.WriteLineAsync();
        }

        await writer.FlushAsync(ct);
    }

    /// <summary>Flattens nested objects into dot-separated columns; arrays are kept as compact JSON.</summary>
    private static Dictionary<string, string> Flatten(JsonNode? node)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (node is JsonObject obj)
        {
            FlattenInto(obj, null, result);
        }
        else
        {
            result["value"] = ToCell(node);
        }
        return result;
    }

    private static void FlattenInto(JsonObject obj, string? prefix, Dictionary<string, string> result)
    {
        foreach (var (key, value) in obj)
        {
            var name = prefix == null ? key : $"{prefix}.{key}";
            if (value is JsonObject child)
            {
                FlattenInto(child, name, result);
            }
            else
            {
                result[name] = ToCell(value);
            }
        }
    }

    private static string ToCell(JsonNode? value) => value switch
    {
        null => string.Empty,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        _ => value.ToJsonString(CellJsonOptions),
    };

    private static Task WriteRowAsync(TextWriter writer, IEnumerable<string> cells) =>
        writer.WriteLineAsync(string.Join(",", cells.Select(EscapeCell)));

    private static string EscapeCell(string value)
    {
        // Neutralize spreadsheet formula injection (OWASP CSV injection guidance).
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0]) && !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            value = "'" + value;
        }

        return value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 || value.StartsWith(' ') || value.EndsWith(' ')
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }
}
