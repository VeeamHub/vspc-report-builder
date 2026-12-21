using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ReportBuilder.Service;

/// <summary>
/// Limits the plugin's folders (data, report output, encryption keys and logs) to SYSTEM and local administrators.
/// The folders sit under ProgramData, whose default permissions let every user read them; that would expose report
/// contents and let anyone decrypt the stored SMTP passwords, as the keys are protected with machine-wide DPAPI.
/// </summary>
public static class DataFolderSecurity
{
    /// <summary>Creates each folder if needed and restricts it. Returns notes for the startup log.</summary>
    public static IReadOnlyList<string> Restrict(IEnumerable<string> folders)
    {
        var notes = new List<string>();
        if (!OperatingSystem.IsWindows())
        {
            return notes;
        }

        if (!CanRestrict(out var account))
        {
            // Removing everyone else would lock the service out of its own data.
            notes.Add($"Folder permissions left unchanged: the service runs as {account}, which is neither SYSTEM nor an administrator.");
            return notes;
        }

        // A folder inside another one inherits its permissions, so only the outermost folders need setting.
        var roots = folders.Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        roots = roots.Where(f => !roots.Any(other => !other.Equals(f, StringComparison.OrdinalIgnoreCase) && IsInside(f, other))).ToList();

        foreach (var folder in roots)
        {
            try
            {
                notes.Add(RestrictFolder(folder));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException or SystemException)
            {
                notes.Add($"Unable to restrict {folder} to SYSTEM and administrators: {ex.Message}");
            }
        }
        return notes;
    }

    private static bool IsInside(string folder, string parent) =>
        folder.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    [SupportedOSPlatform("windows")]
    private static bool CanRestrict(out string account)
    {
        using var self = WindowsIdentity.GetCurrent();
        account = self.Name;
        return self.IsSystem || new WindowsPrincipal(self).IsInRole(WindowsBuiltInRole.Administrator);
    }

    [SupportedOSPlatform("windows")]
    private static string RestrictFolder(string folder)
    {
        var directory = Directory.CreateDirectory(folder);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        const FileSystemRights Full = FileSystemRights.FullControl;
        const InheritanceFlags Inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

        var current = directory.GetAccessControl(AccessControlSections.Access);
        if (IsRestricted(current, system, administrators))
        {
            return $"{folder} is limited to SYSTEM and administrators.";
        }

        var security = new DirectorySecurity();
        // Stop inheriting ProgramData's permissions (which include Users) and keep none of them.
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(system, Full, Inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(administrators, Full, Inherit, PropagationFlags.None, AccessControlType.Allow));
        // Windows passes the new inherited permissions down to the files and folders already inside.
        directory.SetAccessControl(security);
        return $"Limited {folder} to SYSTEM and administrators.";
    }

    /// <summary>True if the folder already has exactly the permissions this class sets.</summary>
    [SupportedOSPlatform("windows")]
    private static bool IsRestricted(DirectorySecurity security, SecurityIdentifier system, SecurityIdentifier administrators)
    {
        const InheritanceFlags Inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        if (!security.AreAccessRulesProtected)
        {
            return false;
        }
        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .ToList();
        return rules.Count == 2
            && rules.All(r => r.AccessControlType == AccessControlType.Allow
                              && r.FileSystemRights.HasFlag(FileSystemRights.FullControl)
                              && r.InheritanceFlags == Inherit
                              && (r.IdentityReference.Equals(system) || r.IdentityReference.Equals(administrators)))
            && rules.Select(r => r.IdentityReference).Distinct().Count() == 2;
    }
}
