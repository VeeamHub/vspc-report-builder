using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ReportBuilder.Service.Metrics;
using ReportBuilder.Service.Reports;
using ReportBuilder.Service.Vspc;
using Xunit;

namespace ReportBuilder.Service.Tests;

public class MetricCollectorTests
{
    private const string Catalog = """
    {
      "sections": [
        {
          "id": "companies",
          "name": "Companies",
          "children": [
            { "id": "GetCompanies", "name": "Companies", "path": "/organizations/companies", "paged": true },
            { "id": "GetSites", "name": "Sites", "path": "/organizations/companies/{companyUid}/sites", "paged": true,
              "source": { "metricId": "GetCompanies", "parameter": "companyUid", "field": "instanceUid" } },
            { "id": "GetSiteUsage", "name": "Site Usage", "path": "/organizations/companies/{companyUid}/sites/{siteUid}/usage", "paged": false,
              "source": { "metricId": "GetSites", "parameter": "siteUid", "field": "site.uid" } }
          ]
        }
      ]
    }
    """;

    private sealed class FakeReader : IVspcCollectionReader
    {
        public ConcurrentBag<string> Calls { get; } = new();

        public Task<CollectionResult> GetAllAsync(string apiPath, bool paged, int maxRows, CancellationToken cancellationToken)
        {
            Calls.Add(apiPath);
            JsonNode?[] items = apiPath switch
            {
                "/organizations/companies" => new JsonNode?[]
                {
                    JsonNode.Parse("""{"instanceUid":"c1"}"""),
                    JsonNode.Parse("""{"instanceUid":"c 2"}"""),
                    JsonNode.Parse("""{"instanceUid":".."}"""),
                    JsonNode.Parse("""{"instanceUid":"c1"}"""),
                },
                "/organizations/companies/c1/sites" => new JsonNode?[] { JsonNode.Parse("""{"site":{"uid":"s1"},"name":"Site 1"}""") },
                "/organizations/companies/c%202/sites" => throw new VspcRestException(403, "Forbidden"),
                "/organizations/companies/c1/sites/s1/usage" => new JsonNode?[] { JsonNode.Parse("""{"used":42}""") },
                _ => throw new InvalidOperationException("Unexpected path " + apiPath),
            };
            return Task.FromResult(new CollectionResult(items, false));
        }
    }

    private static (MetricCollector Collector, MetricCatalog Catalog, FakeReader Reader) Create()
    {
        var dataDirectory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(Path.Combine(dataDirectory, MetricCatalog.OverrideFileName), Catalog);
        var options = new ReportBuilderOptions { DataDirectory = dataDirectory };
        var catalog = new MetricCatalog(Options.Create(options), NullLogger<MetricCatalog>.Instance);
        var reader = new FakeReader();
        return (new MetricCollector(reader, catalog, options), catalog, reader);
    }

    [Fact]
    public async Task ParameterizedMetric_CallsEndpointPerSourceItem()
    {
        var (collector, catalog, reader) = Create();
        catalog.TryGet("GetSites", out var sites);

        var result = await collector.CollectAsync(sites, CancellationToken.None);

        var row = Assert.Single(result.Items)!.AsObject();
        Assert.Equal("c1", row[MetricCollector.ParametersProperty]!["companyUid"]!.GetValue<string>());
        Assert.Equal("Site 1", row["name"]!.GetValue<string>());
        Assert.Contains(result.Warnings, w => w.Contains("1 of 2 requests failed") && w.Contains("Forbidden"));
        Assert.DoesNotContain(reader.Calls, c => c.Contains(".."));
    }

    [Fact]
    public async Task NestedParameters_ResolveThroughSourceChain_AndReuseCachedSources()
    {
        var (collector, catalog, reader) = Create();
        catalog.TryGet("GetSites", out var sites);
        catalog.TryGet("GetSiteUsage", out var usage);

        await collector.CollectAsync(sites, CancellationToken.None);
        var result = await collector.CollectAsync(usage, CancellationToken.None);

        var row = Assert.Single(result.Items)!.AsObject();
        var parameters = row[MetricCollector.ParametersProperty]!;
        Assert.Equal("c1", parameters["companyUid"]!.GetValue<string>());
        Assert.Equal("s1", parameters["siteUid"]!.GetValue<string>());
        Assert.Equal(42, row["used"]!.GetValue<int>());
        Assert.Equal(1, reader.Calls.Count(c => c == "/organizations/companies"));
        Assert.Equal(1, reader.Calls.Count(c => c == "/organizations/companies/c1/sites"));
    }

    [Fact]
    public void Catalog_RejectsSourceWithMismatchedParameters()
    {
        var dataDirectory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(
            Path.Combine(dataDirectory, MetricCatalog.OverrideFileName),
            Catalog.Replace("\"metricId\": \"GetSites\"", "\"metricId\": \"GetCompanies\""));

        Assert.Throws<InvalidOperationException>(() =>
            new MetricCatalog(Options.Create(new ReportBuilderOptions { DataDirectory = dataDirectory }), NullLogger<MetricCatalog>.Instance));
    }
}
