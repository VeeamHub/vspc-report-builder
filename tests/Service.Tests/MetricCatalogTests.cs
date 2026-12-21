using System.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ReportBuilder.Service.Metrics;
using Xunit;

namespace ReportBuilder.Service.Tests;

public class MetricCatalogTests
{
    [Fact]
    public void EmbeddedCatalog_LoadsAndIndexesMetrics()
    {
        var options = Options.Create(new ReportBuilderOptions { DataDirectory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()) });
        var catalog = new MetricCatalog(options, NullLogger<MetricCatalog>.Instance);

        Assert.True(catalog.Document.Sections.Count > 30);
        Assert.True(catalog.TryGet("GetCompanies", out var companies));
        Assert.Equal("/organizations/companies", companies.Path);
        Assert.True(companies.Paged);
        Assert.True(catalog.TryGet("GetAboutInformation", out var about));
        Assert.False(about.Paged);
    }
}
