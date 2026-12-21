using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ReportBuilder.Service.Metrics;
using ReportBuilder.Service.Templates;

namespace ReportBuilder.Service.Api;

/// <summary>
/// Report templates: a name, a description and an ordered metric list that new reports can start from.
/// Each template also has a version the plugin raises by one whenever the template changes.
/// </summary>
public static class TemplateEndpoints
{
    public const int MaxMetrics = 100;
    public const int MaxTemplatesPerImport = 100;
    public const int MaxDescriptionLength = 1024;

    public static void MapTemplateApi(this RouteGroupBuilder api)
    {
        api.MapGet("/templates", async (TemplateStore store, CancellationToken ct) => ApiResults.Data(await store.GetAllAsync(ct)));

        // Templates that ship with the plugin: read-only, so there is no create, edit or delete for them.
        api.MapGet("/templates/builtin", (BuiltInTemplates builtIn) => ApiResults.Data(builtIn.All));

        api.MapPost("/templates", async (TemplateInput input, HttpContext http, TemplateStore store, MetricCatalog catalog, CancellationToken ct) =>
        {
            if (Validate(input, catalog, out var content) is { } error)
            {
                return error;
            }
            var template = await store.AddAsync(content!, renameIfTaken: false, Author(http), ct);
            return template == null ? NameTaken(content!.Name) : ApiResults.Data(template);
        });

        api.MapPut("/templates/{templateId:guid}", async (Guid templateId, TemplateInput input, HttpContext http, TemplateStore store, MetricCatalog catalog, CancellationToken ct) =>
        {
            if (Validate(input, catalog, out var content) is { } error)
            {
                return error;
            }
            var (result, template) = await store.UpdateAsync(templateId, content!, Author(http), ct);
            return result switch
            {
                TemplateUpdateResult.NotFound => NotFound(),
                TemplateUpdateResult.NameTaken => NameTaken(content!.Name),
                _ => ApiResults.Data(template!),
            };
        });

        // Lenient by design: files may come from another VSPC version, so unknown metrics are dropped and reported.
        // The UI asks the user about taken names first and sends overwrite for the templates they chose to replace;
        // any other taken name (for example one added since the user was asked) gets a number.
        api.MapPost("/templates/import", async (TemplateImportInput input, HttpContext http, TemplateStore store, MetricCatalog catalog, CancellationToken ct) =>
        {
            var items = input.Templates ?? new List<TemplateImportItem>();
            if (items.Count == 0)
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, "The file does not contain any templates.");
            }
            if (items.Count > MaxTemplatesPerImport)
            {
                return ApiResults.Error(StatusCodes.Status400BadRequest, $"A file can contain at most {MaxTemplatesPerImport} templates.");
            }

            var author = Author(http);
            var imported = new List<object>();
            var rejected = new List<object>();
            foreach (var item in items)
            {
                var name = item.Name?.Trim();
                if (string.IsNullOrEmpty(name))
                {
                    rejected.Add(new { name = (string?)null, message = "The template has no name." });
                    continue;
                }
                name = Truncate(name, TemplateStore.MaxNameLength)!;

                var requested = (item.Metrics ?? new List<string>()).Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToList();
                var known = requested.Where(id => catalog.TryGet(id, out _)).Take(MaxMetrics).ToList();
                var skipped = requested.Where(id => !catalog.TryGet(id, out _)).ToList();
                if (known.Count == 0)
                {
                    rejected.Add(new { name, message = "None of the template's metrics are available in this version of VSPC." });
                    continue;
                }

                var content = new TemplateContent(name, Truncate(Clean(item.Description), MaxDescriptionLength), known);
                // A template imported as new keeps the file's version; an overwritten one takes the file's version or its own plus one, whichever is higher.
                var fileVersion = item.Version is { } v ? TemplateVersion.Parse(v) : 1;
                if (item.Overwrite == true)
                {
                    var (template, overwritten) = await store.AddOrOverwriteAsync(content, author, ct, fileVersion);
                    imported.Add(new { template, requestedName = name, overwritten, skippedMetrics = skipped });
                }
                else
                {
                    var template = await store.AddAsync(content, renameIfTaken: true, author, ct, fileVersion);
                    imported.Add(new { template, requestedName = name, overwritten = false, skippedMetrics = skipped });
                }
            }

            return ApiResults.Data(new { imported, rejected });
        });

        api.MapDelete("/templates/{templateId:guid}", async (Guid templateId, TemplateStore store, CancellationToken ct) =>
            await store.DeleteAsync(templateId, ct) ? ApiResults.Data(new { id = templateId }) : NotFound());
    }

    /// <summary>Strict checks for templates a user saves or edits; returns an error result, or null and the content to store.</summary>
    private static IResult? Validate(TemplateInput input, MetricCatalog catalog, out TemplateContent? content)
    {
        content = null;
        var name = input.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > TemplateStore.MaxNameLength)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, $"Template name is required and must be {TemplateStore.MaxNameLength} characters or fewer.");
        }
        if (input.Description?.Length > MaxDescriptionLength)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, $"Description must be {MaxDescriptionLength} characters or fewer.");
        }
        var metrics = input.Metrics ?? new List<string>();
        if (metrics.Count == 0 || metrics.Count > MaxMetrics)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, $"A template needs between 1 and {MaxMetrics} metrics.");
        }
        if (metrics.Distinct(StringComparer.Ordinal).Count() != metrics.Count)
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "Each metric can be included only once.");
        }
        if (metrics.Any(id => string.IsNullOrEmpty(id) || !catalog.TryGet(id, out _)))
        {
            return ApiResults.Error(StatusCodes.Status400BadRequest, "One or more metrics are not available.");
        }

        content = new TemplateContent(name, Clean(input.Description), metrics);
        return null;
    }

    private static IResult NotFound() => ApiResults.Error(StatusCodes.Status404NotFound, "The requested template was not found.");

    private static IResult NameTaken(string name) =>
        ApiResults.Error(StatusCodes.Status409Conflict, $"A template named '{name}' already exists. Choose another name.");

    private static TemplateAuthor Author(HttpContext http) => new(
        http.Items[PortalAdministratorFilter.UserUidItemKey] as string,
        http.Items[PortalAdministratorFilter.UserNameItemKey] as string);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Truncate(string? value, int length) => value?.Length > length ? value[..length] : value;
}

public class TemplateInput
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public List<string>? Metrics { get; set; }
}

public sealed class TemplateImportItem : TemplateInput
{
    /// <summary>The version in the file: a number, or text such as "2.0". Kept for templates imported as new.</summary>
    public JsonElement? Version { get; set; }

    /// <summary>Replace the existing template with the same name instead of importing under a new name.</summary>
    public bool? Overwrite { get; set; }
}

public sealed class TemplateImportInput
{
    public List<TemplateImportItem>? Templates { get; set; }
}
