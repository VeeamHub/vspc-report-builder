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

public class ScopeFilterTests
{
    private const string CompanyA = "aaaaaaaa-0000-0000-0000-000000000001";
    private const string CompanyB = "bbbbbbbb-0000-0000-0000-000000000002";
    private const string CompanyC = "cccccccc-0000-0000-0000-000000000003";
    private const string ResellerR = "dddddddd-0000-0000-0000-000000000004";
    private const string ServerA = "eeeeeeee-0000-0000-0000-00000000000a";
    private const string ServerB = "eeeeeeee-0000-0000-0000-00000000000b";

    private const string Catalog = """
    {
      "sections": [
        {
          "id": "s", "name": "S",
          "children": [
            { "id": "GetCompanies", "name": "Companies", "path": "/organizations/companies" },
            { "id": "GetAlarms", "name": "Alarms", "path": "/alarms/active" },
            { "id": "GetAbout", "name": "About", "path": "/about", "paged": false },
            { "id": "GetBackupServers", "name": "Backup Servers", "path": "/infrastructure/backupServers" },
            { "id": "GetJobs", "name": "Jobs", "path": "/infrastructure/backupServers/{backupServerUid}/jobs",
              "source": { "metricId": "GetBackupServers", "parameter": "backupServerUid", "field": "instanceUid" } }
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
            string[] rows = apiPath switch
            {
                "/organizations/companies" => new[]
                {
                    $$"""{"instanceUid":"{{CompanyA}}","name":"A","resellerUid":"00000000-0000-0000-0000-000000000000"}""",
                    $$"""{"instanceUid":"{{CompanyB}}","name":"B","resellerUid":"{{ResellerR}}"}""",
                    $$"""{"instanceUid":"{{CompanyC}}","name":"C","resellerUid":"00000000-0000-0000-0000-000000000000"}""",
                },
                "/organizations" => new[]
                {
                    $$"""{"instanceUid":"{{CompanyA}}","name":"Company A","type":"Company"}""",
                    $$"""{"instanceUid":"{{ResellerR}}","name":"Reseller R","type":"Reseller"}""",
                },
                "/alarms/active" => new[]
                {
                    "{\"name\":\"a1\",\"object\":{\"organizationUid\":\"" + CompanyA + "\"}}",
                    "{\"name\":\"a2\",\"object\":{\"organizationUid\":\"" + CompanyC + "\"}}",
                    """{"name":"a3"}""",
                },
                "/about" => new[] { """{"version":"9.0"}""" },
                "/infrastructure/backupServers" => new[]
                {
                    $$"""{"instanceUid":"{{ServerA}}","organizationUid":"{{CompanyA}}"}""",
                    $$"""{"instanceUid":"{{ServerB}}","organizationUid":"{{CompanyC}}"}""",
                },
                // Jobs have no organization field of their own; they belong to their backup server's company.
                $"/infrastructure/backupServers/{ServerA}/jobs" => new[] { """{"name":"job-a"}""" },
                $"/infrastructure/backupServers/{ServerB}/jobs" => new[] { """{"name":"job-c"}""" },
                _ => throw new InvalidOperationException("Unexpected path " + apiPath),
            };
            return Task.FromResult(new CollectionResult(rows.Select(r => JsonNode.Parse(r)).ToList(), false));
        }
    }

    private static (MetricCatalog Catalog, ReportBuilderOptions Options) CreateCatalog()
    {
        var dataDirectory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(dataDirectory);
        File.WriteAllText(Path.Combine(dataDirectory, MetricCatalog.OverrideFileName), Catalog);
        var options = new ReportBuilderOptions { DataDirectory = dataDirectory };
        return (new MetricCatalog(Options.Create(options), NullLogger<MetricCatalog>.Instance), options);
    }

    private static async Task<(MetricData Data, FakeReader Reader)> CollectAsync(string metricId, ReportScope scope)
    {
        var (catalog, options) = CreateCatalog();
        var reader = new FakeReader();
        var filter = await ScopeFilter.CreateAsync(scope, reader, CancellationToken.None);
        catalog.TryGet(metricId, out var metric);
        var data = await new MetricCollector(reader, catalog, options, filter).CollectAsync(metric, CancellationToken.None);
        return (data, reader);
    }

    private static ReportScope Companies(params string[] uids) => new() { Mode = ReportScopeMode.Selected, CompanyUids = uids.ToList() };

    private static string[] Names(MetricData data) => data.Items.Select(i => i!["name"]!.GetValue<string>()).ToArray();

    [Fact]
    public void GetOrganizations_ReadsKnownFields_NestedObjects_AndIgnoresEmptyGuid()
    {
        var row = JsonNode.Parse($$"""
            {"instanceUid":"{{CompanyC}}","companyUid":"{{CompanyA}}","resellerUid":"00000000-0000-0000-0000-000000000000",
             "object":{"organizationUid":"{{CompanyB}}"},"name":"not-a-guid"}
            """);

        Assert.Equal(new[] { CompanyA, CompanyB }.OrderBy(x => x), ScopeFilter.GetOrganizations(row, rowIsOrganization: false).OrderBy(x => x));
        Assert.Contains(CompanyC, ScopeFilter.GetOrganizations(row, rowIsOrganization: true));
    }

    [Theory]
    [InlineData("/organizations/companies", true)]
    [InlineData("/organizations/resellers/{resellerUid}", true)]
    [InlineData("/organizations", true)]
    [InlineData("/organizations/companies/{companyUid}/sites", false)]
    [InlineData("/infrastructure/backupServers", false)]
    public void OrganizationListPaths_AreRecognized(string path, bool expected) =>
        Assert.Equal(expected, ScopeFilter.IsOrganizationListPath(path));

    [Fact]
    public async Task AllScope_KeepsEveryRow_AndReadsNoOrganizationData()
    {
        var (data, reader) = await CollectAsync("GetAlarms", new ReportScope());

        Assert.Equal(new[] { "a1", "a2", "a3" }, Names(data));
        Assert.Empty(data.Warnings);
        Assert.DoesNotContain("/organizations", reader.Calls);
    }

    [Fact]
    public async Task SelectedCompany_KeepsItsRows_AndExcludesUnattributableRows()
    {
        var (data, _) = await CollectAsync("GetAlarms", Companies(CompanyA));

        Assert.Equal(new[] { "a1" }, Names(data));
        Assert.Contains(data.Warnings, w => w.Contains("2 of 3 rows were excluded"));
    }

    [Fact]
    public async Task MetricWithoutCompanyInformation_IsEmptyInScopedReport()
    {
        var (data, _) = await CollectAsync("GetAbout", Companies(CompanyA));

        Assert.Empty(data.Items);
        Assert.Contains(data.Warnings, w => w.Contains("The only row was excluded"));
    }

    [Fact]
    public async Task OrganizationList_MatchesCompaniesByTheirOwnUid()
    {
        var (data, _) = await CollectAsync("GetCompanies", Companies(CompanyC));

        Assert.Equal(new[] { "C" }, Names(data));
    }

    [Fact]
    public async Task SelectedReseller_IncludesItsCompanies()
    {
        var scope = new ReportScope { Mode = ReportScopeMode.Selected, ResellerUids = { ResellerR } };
        var (catalog, _) = CreateCatalog();
        var filter = await ScopeFilter.CreateAsync(scope, new FakeReader(), CancellationToken.None);

        Assert.True(filter.Allows(new[] { CompanyB }));
        Assert.False(filter.Allows(new[] { CompanyA }));
        Assert.Equal(new[] { "Reseller R (reseller and its companies)" }, filter.Description);
    }

    [Fact]
    public async Task DebugLog_ReportsCallsAndSkippedSources()
    {
        var (catalog, options) = CreateCatalog();
        var reader = new FakeReader();
        var filter = await ScopeFilter.CreateAsync(Companies(CompanyA), reader, CancellationToken.None);
        var log = new RunLog(RunLogLevel.Debug);
        catalog.TryGet("GetJobs", out var jobs);

        await new MetricCollector(reader, catalog, options, filter, log).CollectAsync(jobs, CancellationToken.None);

        Assert.Contains(log.Snapshot(), e => e.Message.Contains("2 items from 'S > Backup Servers' give 1 call ") && e.Message.Contains("1 item skipped"));
    }

    [Fact]
    public async Task ParameterizedMetric_SkipsOutOfScopeSources_AndRowsInheritTheirSourceCompany()
    {
        var (data, reader) = await CollectAsync("GetJobs", Companies(CompanyA));

        Assert.Equal(new[] { "job-a" }, Names(data));
        Assert.Contains($"/infrastructure/backupServers/{ServerA}/jobs", reader.Calls);
        Assert.DoesNotContain($"/infrastructure/backupServers/{ServerB}/jobs", reader.Calls);
    }
}
