using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ReportBuilder.Service.Vspc;

namespace ReportBuilder.Service.Reports;

/// <summary>
/// Decides which rows a report may contain when it is limited to selected companies and resellers.
/// A row that cannot be tied to an organization is excluded from a scoped report, never included,
/// because scoped reports may be emailed to the customer they describe.
/// </summary>
public sealed class ScopeFilter
{
    public static readonly ScopeFilter Unrestricted = new(null, Array.Empty<string>());

    /// <summary>Properties that identify the organization a row belongs to.</summary>
    private static readonly string[] OrganizationFields = { "organizationUid", "companyUid", "resellerUid", "mappedOrganizationUid" };

    /// <summary>Path parameters whose value is itself an organization UID.</summary>
    private static readonly HashSet<string> OrganizationParameters = new(StringComparer.Ordinal) { "organizationUid", "companyUid", "resellerUid" };

    // Rows of these endpoints are organizations themselves, so their instanceUid identifies them.
    private static readonly Regex OrganizationListPath = new(@"^/organizations(/companies|/resellers|/provider)?(/\{[A-Za-z0-9_]+\})?$", RegexOptions.Compiled);

    private readonly HashSet<string>? _allowed;

    private ScopeFilter(HashSet<string>? allowed, IReadOnlyList<string> description)
    {
        _allowed = allowed;
        Description = description;
    }

    public bool IsRestricted => _allowed != null;

    /// <summary>Names of the selected organizations, for the report header.</summary>
    public IReadOnlyList<string> Description { get; }

    public static ScopeFilter ForOrganizations(IEnumerable<string> allowed, IReadOnlyList<string>? description = null) =>
        new(new HashSet<string>(allowed, StringComparer.OrdinalIgnoreCase), description ?? Array.Empty<string>());

    /// <summary>
    /// Builds the filter for a report. Selected resellers are expanded to the companies they manage now,
    /// so companies added to a reseller later are covered without editing the report.
    /// </summary>
    public static async Task<ScopeFilter> CreateAsync(ReportScope? scope, IVspcCollectionReader reader, CancellationToken ct)
    {
        if (scope == null || scope.Mode == ReportScopeMode.All)
        {
            return Unrestricted;
        }

        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        allowed.UnionWith(scope.CompanyUids);
        allowed.UnionWith(scope.ResellerUids);

        if (scope.ResellerUids.Count > 0)
        {
            var resellers = new HashSet<string>(scope.ResellerUids, StringComparer.OrdinalIgnoreCase);
            var companies = await reader.GetAllAsync("/organizations/companies", paged: true, maxRows: int.MaxValue, ct);
            foreach (var company in companies.Items)
            {
                if (ReadString(company, "resellerUid") is { } resellerUid && resellers.Contains(resellerUid)
                    && ReadString(company, "instanceUid") is { } companyUid)
                {
                    allowed.Add(companyUid);
                }
            }
        }

        var names = await ReadOrganizationNamesAsync(reader, ct);
        string Name(string uid) => names.TryGetValue(uid, out var name) ? name : uid;
        var description = scope.CompanyUids.Select(Name)
            .Concat(scope.ResellerUids.Select(uid => $"{Name(uid)} (reseller and its companies)"))
            .ToList();

        return new ScopeFilter(allowed, description);
    }

    public static bool IsOrganizationListPath(string metricPath) => OrganizationListPath.IsMatch(metricPath);

    public static bool IsOrganizationParameter(string parameter) => OrganizationParameters.Contains(parameter);

    /// <summary>Organization UIDs a row refers to, from its own properties and those one level down.</summary>
    public static IReadOnlyCollection<string> GetOrganizations(JsonNode? row, bool rowIsOrganization)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (row is not JsonObject obj)
        {
            return result;
        }

        AddFields(obj, result);
        if (rowIsOrganization && ReadString(obj, "instanceUid") is { } uid)
        {
            result.Add(uid);
        }
        foreach (var (_, value) in obj)
        {
            if (value is JsonObject nested)
            {
                AddFields(nested, result);
            }
        }
        return result;
    }

    public bool Allows(IEnumerable<string> organizations) => _allowed == null || organizations.Any(_allowed.Contains);

    private static void AddFields(JsonObject obj, HashSet<string> result)
    {
        foreach (var field in OrganizationFields)
        {
            if (ReadString(obj, field) is { } value)
            {
                result.Add(value);
            }
        }
    }

    // Only real UIDs count; VSPC uses the empty GUID for "no organization".
    private static string? ReadString(JsonNode? node, string property) =>
        node is JsonObject obj && obj.TryGetPropertyValue(property, out var value)
        && value is JsonValue v && v.TryGetValue<string>(out var s)
        && Guid.TryParse(s, out var uid) && uid != Guid.Empty
            ? s
            : null;

    private static async Task<Dictionary<string, string>> ReadOrganizationNamesAsync(IVspcCollectionReader reader, CancellationToken ct)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var organizations = await reader.GetAllAsync("/organizations", paged: true, maxRows: int.MaxValue, ct);
        foreach (var organization in organizations.Items)
        {
            if (ReadString(organization, "instanceUid") is { } uid && organization?["name"] is JsonValue name && name.TryGetValue<string>(out var text))
            {
                names[uid] = text;
            }
        }
        return names;
    }
}
