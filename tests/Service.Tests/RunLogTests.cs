using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ReportBuilder.Service.Reports;
using ReportBuilder.Service.Vspc;
using Xunit;

namespace ReportBuilder.Service.Tests;

public class RunLogTests
{
    private static RunLog Fill(RunLogLevel level)
    {
        var log = new RunLog(level);
        log.Error("e");
        log.Warning("w");
        log.Information("i");
        log.Debug("d");
        return log;
    }

    [Theory]
    [InlineData(RunLogLevel.Error, "e")]
    [InlineData(RunLogLevel.Warning, "e,w")]
    [InlineData(RunLogLevel.Information, "e,w,i")]
    [InlineData(RunLogLevel.Debug, "e,w,i,d")]
    public void Level_KeepsThatLevelAndMoreSevere(RunLogLevel level, string expected) =>
        Assert.Equal(expected, string.Join(",", Fill(level).Snapshot().Select(e => e.Message)));

    [Fact]
    public void Log_StopsAtTheCap_WithOneNotice()
    {
        var log = new RunLog(RunLogLevel.Debug);
        Parallel.For(0, RunLog.MaxEntries + 500, i => log.Debug($"call {i}"));

        var entries = log.Snapshot();
        Assert.Equal(RunLog.MaxEntries + 1, entries.Count);
        var notice = Assert.Single(entries, e => e.Level == RunLogLevel.Warning);
        Assert.Contains("reached 5000 entries", notice.Message);
    }

    private sealed class Reader : IVspcCollectionReader
    {
        public Task<CollectionResult> GetAllAsync(string apiPath, bool paged, int maxRows, CancellationToken cancellationToken) =>
            apiPath == "/fail"
                ? throw new VspcRestException(403, "Forbidden")
                : Task.FromResult(new CollectionResult(new JsonNode?[] { JsonNode.Parse("{}"), JsonNode.Parse("{}") }, false));
    }

    [Fact]
    public async Task LoggingReader_RecordsCallsOnlyAtDebug()
    {
        var info = new RunLog(RunLogLevel.Information);
        await new LoggingCollectionReader(new Reader(), info).GetAllAsync("/about", false, 10, CancellationToken.None);
        Assert.Empty(info.Snapshot());

        var debug = new RunLog(RunLogLevel.Debug);
        var reader = new LoggingCollectionReader(new Reader(), debug);
        await reader.GetAllAsync("/about", false, 10, CancellationToken.None);
        await Assert.ThrowsAsync<VspcRestException>(() => reader.GetAllAsync("/fail", false, 10, CancellationToken.None));

        var entries = debug.Snapshot();
        Assert.Contains(entries, e => e.Message.StartsWith("GET /api/v3/about: 2 rows in"));
        Assert.Contains(entries, e => e.Message.StartsWith("GET /api/v3/fail failed after") && e.Message.Contains("Forbidden"));
        Assert.All(entries, e => Assert.Equal(RunLogLevel.Debug, e.Level));
    }
}
