using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ReportBuilder.Service.Reports;
using Xunit;

namespace ReportBuilder.Service.Tests;

public class ReportWriterTests
{
    private static readonly ReportDefinition Report = new() { Id = Guid.NewGuid(), Name = "Weekly", Format = ReportFormat.Csv };
    private static readonly ReportRun Run = new() { Id = Guid.NewGuid(), StartedUtc = new DateTime(2026, 10, 2, 0, 0, 0, DateTimeKind.Utc) };

    private static MetricSection[] Sections() => new[]
    {
        new MetricSection
        {
            Order = 1,
            MetricId = "organizations.companies.list",
            Name = "Organizations > Companies",
            Endpoint = "/api/v3/organizations/companies",
            Items = new JsonNode?[]
            {
                JsonNode.Parse("""{"name":"Acme, Inc.","status":"Active","details":{"city":"Paris"},"tags":["a","b"]}"""),
                JsonNode.Parse("""{"name":"=cmd|' /C calc'!A0","count":-5}"""),
            },
        },
        new MetricSection { Order = 2, MetricId = "alarms.active", Name = "Alarms > Active Alarms", Error = "boom" },
    };

    [Fact]
    public async Task Csv_FlattensEscapesAndOrdersSections()
    {
        using var stream = new MemoryStream();
        await ReportWriter.WriteAsync(stream, ReportFormat.Csv, Report, Run, Sections(), CancellationToken.None);
        var csv = Encoding.UTF8.GetString(stream.ToArray());

        Assert.Contains("name,status,details.city,tags,count", csv);
        Assert.Contains("\"Acme, Inc.\",Active,Paris,\"[\"\"a\"\",\"\"b\"\"]\",", csv);
        Assert.Contains("'=cmd", csv);
        Assert.Contains(",-5", csv);
        Assert.Contains("Error,boom", csv);
        Assert.True(csv.IndexOf("#1", StringComparison.Ordinal) < csv.IndexOf("#2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Json_PreservesOrderAndData()
    {
        using var stream = new MemoryStream();
        await ReportWriter.WriteAsync(stream, ReportFormat.Json, Report, Run, Sections(), CancellationToken.None);
        using var doc = JsonDocument.Parse(stream.ToArray());

        var metrics = doc.RootElement.GetProperty("metrics");
        Assert.Equal(2, metrics.GetArrayLength());
        Assert.Equal("organizations.companies.list", metrics[0].GetProperty("id").GetString());
        Assert.Equal(2, metrics[0].GetProperty("count").GetInt32());
        Assert.Equal("Paris", metrics[0].GetProperty("data")[0].GetProperty("details").GetProperty("city").GetString());
        Assert.Equal("boom", metrics[1].GetProperty("error").GetString());
    }

    [Fact]
    public async Task Json_WritesCharactersAsIs_InsteadOfUnicodeEscapes()
    {
        var sections = new[]
        {
            new MetricSection
            {
                Order = 1,
                MetricId = "GetAboutInformation",
                Name = "About > Get Version",
                Endpoint = "/api/v3/about",
                Items = new[]
                {
                    JsonNode.Parse("""{"installationDate":"2026-11-12T18:22:09.657+00:00","company":"Café Müller & Sons <b>'x'</b>","path":"C:\\data \"quoted\""}"""),
                },
            },
        };

        using var stream = new MemoryStream();
        await ReportWriter.WriteAsync(stream, ReportFormat.Json, Report, Run, sections, CancellationToken.None);
        var text = Encoding.UTF8.GetString(stream.ToArray());

        // No HTML-style or non-ASCII escapes ...
        Assert.DoesNotContain("\\u00", text);
        Assert.Contains("About > Get Version", text);
        Assert.Contains("18:22:09.657+00:00", text);
        Assert.Contains("Café Müller & Sons <b>'x'</b>", text);
        // ... but characters JSON requires escaping still are, so the file stays valid.
        Assert.Contains("C:\\\\data \\\"quoted\\\"", text);

        using var doc = JsonDocument.Parse(stream.ToArray());
        var row = doc.RootElement.GetProperty("metrics")[0].GetProperty("data")[0];
        Assert.Equal("Café Müller & Sons <b>'x'</b>", row.GetProperty("company").GetString());
        Assert.Equal("C:\\data \"quoted\"", row.GetProperty("path").GetString());
    }

    [Fact]
    public async Task Csv_WritesArrayCellsWithoutUnicodeEscapes()
    {
        var sections = new[]
        {
            new MetricSection
            {
                Order = 1,
                MetricId = "m",
                Name = "Tags > All",
                Endpoint = "/api/v3/tags",
                Items = new[] { JsonNode.Parse("""{"tags":["a > b","Café"]}""") },
            },
        };

        using var stream = new MemoryStream();
        await ReportWriter.WriteAsync(stream, ReportFormat.Csv, Report, Run, sections, CancellationToken.None);
        var text = Encoding.UTF8.GetString(stream.ToArray());

        Assert.DoesNotContain("\\u00", text);
        Assert.Contains("Tags > All", text);
        Assert.Contains("a > b", text);
        Assert.Contains("Café", text);
    }
}
