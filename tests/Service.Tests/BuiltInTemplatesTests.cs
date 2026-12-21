using System;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ReportBuilder.Service.Metrics;
using ReportBuilder.Service.Templates;
using Xunit;

namespace ReportBuilder.Service.Tests;

public class BuiltInTemplatesTests
{
    private static MetricCatalog EmbeddedCatalog() => new(
        Options.Create(new ReportBuilderOptions { DataDirectory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()) }),
        NullLogger<MetricCatalog>.Instance);

    [Fact]
    public void EmbeddedFile_HasUniqueIdsAndNames_AndOnlyCatalogMetricsWithoutParameters()
    {
        var catalog = EmbeddedCatalog();
        var templates = BuiltInTemplates.ReadEmbedded();

        Assert.Equal(12, templates.Count);
        Assert.Equal(templates.Count, templates.Select(t => t.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(templates.Count, templates.Select(t => t.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var template in templates)
        {
            Assert.False(string.IsNullOrWhiteSpace(template.Category), template.Id);
            Assert.True(template.Version >= 1, template.Id);
            Assert.NotEmpty(template.Metrics);
            Assert.Equal(template.Metrics.Count, template.Metrics.Distinct(StringComparer.Ordinal).Count());
            foreach (var id in template.Metrics)
            {
                Assert.True(catalog.TryGet(id, out var metric), $"{template.Id}: {id} is not in the catalog");
                // Built-in templates must run as they are, so no metric may need a parameter.
                Assert.DoesNotContain("{", metric.Path);
            }
        }
    }

    [Fact]
    public void Load_KeepsMetricOrder_FromTheFile()
    {
        var builtIn = new BuiltInTemplates(EmbeddedCatalog(), NullLogger<BuiltInTemplates>.Instance);

        var health = Assert.Single(builtIn.All, t => t.Id == "daily-health-check");
        Assert.Equal("GetActiveAlarms", health.Metrics[0]);
        Assert.Equal(BuiltInTemplates.ReadEmbedded().Single(t => t.Id == "daily-health-check").Metrics, health.Metrics);
    }
}
