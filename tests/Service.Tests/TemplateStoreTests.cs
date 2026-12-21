using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using ReportBuilder.Service;
using ReportBuilder.Service.Templates;
using Xunit;

namespace ReportBuilder.Service.Tests;

public class TemplateStoreTests
{
    private static (TemplateStore Store, string Directory) Create()
    {
        var directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(directory);
        return (new TemplateStore(Options.Create(new ReportBuilderOptions { DataDirectory = directory })), directory);
    }

    [Fact]
    public async Task Add_KeepsMetricOrder_AndRefusesTakenNameOnCreate()
    {
        var (store, _) = Create();
        var created = await store.AddAsync(new TemplateContent("Weekly", "Monday review", new[] { "GetSites", "GetCompanies", "GetAboutInformation" }), false, null, CancellationToken.None);

        Assert.NotNull(created);
        Assert.Equal(new[] { "GetSites", "GetCompanies", "GetAboutInformation" }, created!.Metrics);
        Assert.Null(await store.AddAsync(new TemplateContent("WEEKLY", null, new[] { "GetCompanies" }), false, null, CancellationToken.None));
        Assert.Single(await store.GetAllAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Import_RenamesTakenNames_IgnoringCase()
    {
        var (store, _) = Create();
        await store.AddAsync(new TemplateContent("Weekly", null, new[] { "GetCompanies" }), false, null, CancellationToken.None);

        var second = await store.AddAsync(new TemplateContent("weekly", null, new[] { "GetCompanies" }), true, null, CancellationToken.None);
        var third = await store.AddAsync(new TemplateContent("Weekly", null, new[] { "GetCompanies" }), true, null, CancellationToken.None);

        Assert.Equal("weekly (2)", second!.Name);
        Assert.Equal("Weekly (3)", third!.Name);
    }

    [Fact]
    public async Task Rename_StaysWithinTheNameLimit()
    {
        var (store, _) = Create();
        var longName = new string('x', 128);
        await store.AddAsync(new TemplateContent(longName, null, new[] { "GetCompanies" }), false, null, CancellationToken.None);

        var renamed = await store.AddAsync(new TemplateContent(longName, null, new[] { "GetCompanies" }), true, null, CancellationToken.None);

        Assert.Equal(128, renamed!.Name.Length);
        Assert.EndsWith(" (2)", renamed.Name);
    }

    [Fact]
    public async Task Delete_RemovesTemplate_AndFileHoldsOnlyTemplateFields()
    {
        var (store, directory) = Create();
        var a = await store.AddAsync(new TemplateContent("A", "first", new[] { "GetCompanies" }), false, null, CancellationToken.None);
        await store.AddAsync(new TemplateContent("B", null, new[] { "GetSites" }), false, null, CancellationToken.None);

        Assert.True(await store.DeleteAsync(a!.Id, CancellationToken.None));
        Assert.False(await store.DeleteAsync(a.Id, CancellationToken.None));
        Assert.Equal(new[] { "B" }, (await store.GetAllAsync(CancellationToken.None)).Select(t => t.Name));

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, TemplateStore.FileName)));
        var fields = doc.RootElement[0].EnumerateObject().Select(p => p.Name).OrderBy(n => n);
        Assert.Equal(new[] { "description", "id", "metrics", "modifiedBy", "modifiedByName", "modifiedUtc", "name", "version" }, fields);
    }

    [Fact]
    public async Task Add_RecordsWhoSavedTheTemplateAndWhen()
    {
        var (store, _) = Create();
        var before = DateTime.UtcNow;

        var saved = await store.AddAsync(new TemplateContent("Weekly", null, new[] { "GetCompanies" }), false, new TemplateAuthor("uid-1", "admin"), CancellationToken.None);
        var stored = Assert.Single(await store.GetAllAsync(CancellationToken.None));

        Assert.Equal("uid-1", saved!.ModifiedBy);
        Assert.Equal("admin", stored.ModifiedByName);
        Assert.InRange(stored.ModifiedUtc!.Value, before, DateTime.UtcNow);
    }

    [Fact]
    public async Task TemplatesSavedBeforeAuditFields_StillLoad()
    {
        var (store, directory) = Create();
        File.WriteAllText(Path.Combine(directory, TemplateStore.FileName),
            "[{\"id\":\"" + Guid.NewGuid() + "\",\"name\":\"Old\",\"description\":null,\"metrics\":[\"GetSites\"]}]");

        var old = Assert.Single(await store.GetAllAsync(CancellationToken.None));

        Assert.Equal("Old", old.Name);
        Assert.Null(old.ModifiedUtc);
        Assert.Null(old.ModifiedByName);
    }

    [Fact]
    public async Task Update_ChangesEverything_KeepsId_AndRefusesAnotherTemplatesName()
    {
        var (store, _) = Create();
        var a = await store.AddAsync(new TemplateContent("A", null, new[] { "GetCompanies" }), false, null, CancellationToken.None);
        await store.AddAsync(new TemplateContent("B", null, new[] { "GetSites" }), false, null, CancellationToken.None);

        var (result, updated) = await store.UpdateAsync(a!.Id, new TemplateContent("a", "renamed", new[] { "GetSites", "GetCompanies" }), new TemplateAuthor("u", "editor"), CancellationToken.None);
        Assert.Equal(TemplateUpdateResult.Updated, result);
        Assert.Equal(a.Id, updated!.Id);
        Assert.Equal(("a", "renamed", 2, "editor"), (updated.Name, updated.Description, updated.Version, updated.ModifiedByName));
        Assert.Equal(new[] { "GetSites", "GetCompanies" }, updated.Metrics);

        Assert.Equal(TemplateUpdateResult.NameTaken, (await store.UpdateAsync(a.Id, new TemplateContent("b", null, new[] { "GetSites" }), null, CancellationToken.None)).Result);
        Assert.Equal(TemplateUpdateResult.NotFound, (await store.UpdateAsync(Guid.NewGuid(), new TemplateContent("C", null, new[] { "GetSites" }), null, CancellationToken.None)).Result);
    }

    [Fact]
    public async Task AddOrOverwrite_ReplacesSameNamedTemplate_OrAddsOne()
    {
        var (store, _) = Create();
        var original = await store.AddAsync(new TemplateContent("Weekly", "old", new[] { "GetCompanies" }), false, null, CancellationToken.None);

        var (replaced, overwritten) = await store.AddOrOverwriteAsync(new TemplateContent("WEEKLY", "new", new[] { "GetSites" }), null, CancellationToken.None);
        var (added, addedOverwrote) = await store.AddOrOverwriteAsync(new TemplateContent("Monthly", null, new[] { "GetSites" }), null, CancellationToken.None);

        Assert.True(overwritten);
        Assert.Equal(original!.Id, replaced.Id);
        Assert.Equal(("Weekly", "new", 2), (replaced.Name, replaced.Description, replaced.Version));
        Assert.Equal(1, added.Version);
        Assert.False(addedOverwrote);
        Assert.Equal(new[] { "Monthly", "Weekly" }, (await store.GetAllAsync(CancellationToken.None)).Select(t => t.Name));
        Assert.NotEqual(original.Id, added.Id);
    }

    [Fact]
    public async Task Version_StartsAtOne_AndGoesUpWithEachChange()
    {
        var (store, _) = Create();
        var created = await store.AddAsync(new TemplateContent("Weekly", null, new[] { "GetCompanies" }), false, null, CancellationToken.None);
        Assert.Equal(1, created!.Version);

        await store.UpdateAsync(created.Id, new TemplateContent("Weekly", null, new[] { "GetSites" }), null, CancellationToken.None);
        var (_, second) = await store.UpdateAsync(created.Id, new TemplateContent("Weekly", "x", new[] { "GetSites" }), null, CancellationToken.None);
        var (olderFile, _) = await store.AddOrOverwriteAsync(new TemplateContent("weekly", null, new[] { "GetSites" }), null, CancellationToken.None, fileVersion: 2);
        var (newerFile, _) = await store.AddOrOverwriteAsync(new TemplateContent("weekly", null, new[] { "GetSites" }), null, CancellationToken.None, fileVersion: 9);
        var imported = await store.AddAsync(new TemplateContent("Weekly", null, new[] { "GetSites" }), true, null, CancellationToken.None, version: 7);

        Assert.Equal(3, second!.Version);
        Assert.Equal(4, olderFile.Version);
        Assert.Equal(9, newerFile.Version);
        Assert.Equal(7, imported!.Version);
    }

    [Theory]
    [InlineData("\"2.0\"", 2)]
    [InlineData("\"1.6\"", 1)]
    [InlineData("\"v3\"", 3)]
    [InlineData("\"beta\"", 1)]
    [InlineData("4", 4)]
    [InlineData("2.9", 2)]
    [InlineData("0", 1)]
    [InlineData("null", 1)]
    public async Task VersionsSavedAsTextOrMissing_ReadAsWholeNumbers(string json, int expected)
    {
        var (store, directory) = Create();
        File.WriteAllText(Path.Combine(directory, TemplateStore.FileName),
            "[{\"id\":\"" + Guid.NewGuid() + "\",\"name\":\"Old\",\"version\":" + json + ",\"metrics\":[\"GetSites\"]}]");

        Assert.Equal(expected, Assert.Single(await store.GetAllAsync(CancellationToken.None)).Version);
    }
}
