using System.IO;
using System.Security.AccessControl;
using WinForge.Core.Apps;

namespace WinForge.Platform.Windows.Apps;

/// <summary>
/// Conservative, read-only prerequisites for a future execution gate. Path-based observations
/// can race: this class deliberately supplies no execution authorization or persistent capability.
/// </summary>
internal static class WindowsTrustedSignerPolicySecurityInspector
{
    private static readonly HashSet<string> AdministrativePrincipals = new(StringComparer.Ordinal)
    {
        "S-1-5-18", // Local System
        "S-1-5-32-544", // Builtin Administrators (not the current user's SID)
        "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464" // TrustedInstaller
    };

    internal static TrustedSignerPolicySecurityResult Inspect(string policyFilePath, CancellationToken cancellationToken)
    {
        var diagnostics = new List<OfflineInventoryDiagnostic>();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            string fullPath = Path.GetFullPath(policyFilePath);
            string root = Path.GetPathRoot(fullPath)!;
            // Network/device paths and filesystems without the reviewed local NTFS boundary are unsupported.
            if (fullPath.StartsWith(@"\\", StringComparison.Ordinal) ||
                fullPath.AsSpan(root.Length).Contains(':') ||
                new DriveInfo(root) is not { DriveType: DriveType.Fixed, DriveFormat: "NTFS" })
            {
                return new(false, [new("UnsupportedTrustPolicyLocation", "Authorization policy requires a local fixed NTFS volume.")]);
            }

            // Check from the volume root down, before traversing the next component.
            var paths = new Stack<string>();
            for (string? path = fullPath; path is not null; path = Path.GetDirectoryName(path))
                paths.Push(path);

            string? policyDirectory = Path.GetDirectoryName(fullPath);
            while (paths.TryPop(out string? path))
            {
                cancellationToken.ThrowIfCancellationRequested();
                bool isFile = string.Equals(path, fullPath, StringComparison.OrdinalIgnoreCase);
                FileSystemInfo info = isFile ? new FileInfo(path) : new DirectoryInfo(path);
                if (!info.Exists)
                {
                    diagnostics.Add(new("TrustPolicyPathMissing", "Policy file and all protected ancestors must be provisioned by an administrator."));
                    break;
                }
                FileAttributes attributes = info.Attributes;
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    diagnostics.Add(new("TrustPolicyReparsePointRejected", "Policy file and every ancestor must be free of reparse points."));
                    break;
                }

                FileSystemSecurity security = isFile
                    ? ((FileInfo)info).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access)
                    : ((DirectoryInfo)info).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
                var descriptor = new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0);
                var failure = ValidateDescriptor(descriptor, isFile ||
                    string.Equals(path, policyDirectory, StringComparison.OrdinalIgnoreCase));
                if (failure is not null)
                {
                    diagnostics.Add(failure);
                    break;
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            diagnostics.Add(new("TrustPolicySecurityUnavailable", "Policy security could not be established; authorization is blocked.", ErrorCode: ex.HResult));
        }

        return new(diagnostics.Count == 0, diagnostics);
    }

    internal static OfflineInventoryDiagnostic? ValidateDescriptor(RawSecurityDescriptor descriptor, bool isPolicyOrParent)
    {
        if (descriptor.Owner is null || !AdministrativePrincipals.Contains(descriptor.Owner.Value))
            return new("UnexpectedTrustPolicyOwner", "Policy and ancestor owners must be SYSTEM, Administrators, or TrustedInstaller.");

        if ((descriptor.ControlFlags & ControlFlags.DiscretionaryAclPresent) == 0 || descriptor.DiscretionaryAcl is null)
            return new("NullTrustPolicyDacl", "A missing or null DACL cannot protect authorization policy.");

        // On outer ancestors, creation of unrelated children alone cannot replace an existing
        // protected child. Deletion, redirection, ownership and ACL changes still matter there.
        FileSystemRights dangerous = FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
            FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership |
            FileSystemRights.WriteAttributes | FileSystemRights.WriteExtendedAttributes;
        if (isPolicyOrParent)
            dangerous |= FileSystemRights.WriteData | FileSystemRights.AppendData;

        foreach (GenericAce ace in descriptor.DiscretionaryAcl)
        {
            if ((ace.AceFlags & AceFlags.InheritOnly) != 0)
                continue;
            if (ace is not CommonAce common || common.IsCallback)
                return new("UnsupportedTrustPolicyAce", "Unreviewed access-control entry prevents authorization policy approval.");

            // Do not approximate effective access/group membership or let a deny conceal an
            // unsafe grant. Unknown SIDs (including administrators' individual user SIDs) fail closed.
            if (common.AceQualifier == AceQualifier.AccessDenied)
                continue;
            if (common.AceQualifier != AceQualifier.AccessAllowed)
                return new("UnsupportedTrustPolicyAce", "Unexpected DACL entry prevents authorization policy approval.");

            const uint genericWriteOrAll = 0x50000000;
            uint mask = unchecked((uint)common.AccessMask);
            if (!AdministrativePrincipals.Contains(common.SecurityIdentifier.Value) &&
                ((mask & (uint)dangerous) != 0 || (mask & genericWriteOrAll) != 0))
            {
                return new("UnprivilegedTrustPolicyMutation", "A non-administrative principal has policy or ancestor mutation/replacement rights.");
            }
        }

        return null;
    }
}
