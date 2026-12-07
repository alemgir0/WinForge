using System.IO;
using System.Security.AccessControl;
using Microsoft.Win32.SafeHandles;
using WinForge.Core.Apps;
using WinForge.Core.Security;
using WinForge.Platform.Windows.SystemHealth;

namespace WinForge.Platform.Windows.Apps;

/// <summary>
/// Read-only handle-pinned security prerequisites for trust policy inspection.
/// Uses pinned directory and verified file handles with native GetSecurityInfo
/// and enforces protected DACLs + explicit OWNER RIGHTS restrictions on Administrators-owned policy paths.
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
        var pinnedHandles = new List<SafeFileHandle>();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!LocalPathSecurityGuard.TryValidateLocalPath(policyFilePath, "Trusted signer policy path", out string fullPath, out _))
                return new(false, [new("UnsupportedTrustPolicyLocation", "Authorization policy requires a standard local fixed drive path.")]);

            string root = Path.GetPathRoot(fullPath)!;
            // Network/device paths and filesystems without the reviewed local NTFS boundary are unsupported.
            if (new DriveInfo(root) is not { DriveType: DriveType.Fixed, DriveFormat: "NTFS" })
                return new(false, [new("UnsupportedTrustPolicyLocation", "Authorization policy requires a local fixed NTFS volume.")]);

            if (LocalPathSecurityGuard.HasReparsePointAncestor(fullPath, includeSelf: true, requireExistingAncestors: false))
                return new(false, [new("TrustPolicyReparsePointRejected", "Policy file and every ancestor must be free of reparse points.")]);

            // Walk from root down to policy file, keeping every verified handle pinned across descriptor checks.
            var paths = new Stack<string>();
            for (string? path = fullPath; path is not null; path = Path.GetDirectoryName(path))
                paths.Push(path);

            string? policyDirectory = Path.GetDirectoryName(fullPath);
            string canonicalRootPrefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string currentParentPrefix = canonicalRootPrefix;

            while (paths.TryPop(out string? path))
            {
                cancellationToken.ThrowIfCancellationRequested();
                bool isFile = string.Equals(path, fullPath, StringComparison.OrdinalIgnoreCase);
                bool isPolicyOrParent = isFile ||
                    string.Equals(path, policyDirectory, StringComparison.OrdinalIgnoreCase);

                SafeFileHandle handle;
                if (isFile)
                {
                    string candidateFilePath = Path.Combine(currentParentPrefix.TrimEnd(Path.DirectorySeparatorChar), Path.GetFileName(fullPath));
                    if (!WindowsSystemHealthNative.TryOpenVerifiedFileForRead(
                            candidateFilePath,
                            canonicalRootPrefix,
                            currentParentPrefix,
                            out SafeFileHandle? fileHandle,
                            out _,
                            out _,
                            out bool fileUnsafe,
                            out int fileErr))
                    {
                        if (fileUnsafe)
                            diagnostics.Add(new("TrustPolicyReparsePointRejected", "Policy file and every ancestor must be free of reparse points and hardlink aliases."));
                        else if (fileErr is 2 or 3)
                            diagnostics.Add(new("TrustPolicyPathMissing", "Policy file and all protected ancestors must be provisioned by an administrator."));
                        else
                            diagnostics.Add(new("TrustPolicySecurityUnavailable", $"Policy file security could not be inspected safely (Win32 {fileErr}).", ErrorCode: fileErr));
                        break;
                    }

                    handle = fileHandle!;
                }
                else
                {
                    if (!WindowsSystemHealthNative.TryOpenPinnedDirectory(
                            path,
                            out SafeFileHandle? dirHandle,
                            out string canonicalDir,
                            out bool dirUnsafe,
                            out int dirErr))
                    {
                        if (dirUnsafe)
                            diagnostics.Add(new("TrustPolicyReparsePointRejected", "Policy file and every ancestor must be free of reparse points."));
                        else if (dirErr is 2 or 3)
                            diagnostics.Add(new("TrustPolicyPathMissing", "Policy file and all protected ancestors must be provisioned by an administrator."));
                        else
                            diagnostics.Add(new("TrustPolicySecurityUnavailable", $"Policy directory security could not be inspected safely (Win32 {dirErr}).", ErrorCode: dirErr));
                        break;
                    }

                    handle = dirHandle!;
                    currentParentPrefix = canonicalDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                }

                pinnedHandles.Add(handle);

                if (!WindowsSystemHealthNative.TryReadSecurityDescriptor(handle, out RawSecurityDescriptor? descriptor, out int secErr) ||
                    descriptor is null)
                {
                    diagnostics.Add(new("TrustPolicySecurityUnavailable", $"Failed to read security descriptor from verified handle (Win32 {secErr}).", ErrorCode: secErr));
                    break;
                }

                var failure = ValidateDescriptor(
                    descriptor,
                    isPolicyOrParent,
                    requireProtectedDaclAndOwnerRights: isPolicyOrParent);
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
        finally
        {
            foreach (SafeFileHandle pinned in pinnedHandles)
                pinned.Dispose();
        }

        return new(diagnostics.Count == 0, diagnostics);
    }

    internal static OfflineInventoryDiagnostic? ValidateDescriptor(
        RawSecurityDescriptor descriptor,
        bool isPolicyOrParent,
        bool requireProtectedDaclAndOwnerRights = false)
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

        bool hasOwnerRightsReadPermissions = false;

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

            if (common.SecurityIdentifier.Value == "S-1-3-4" &&
                (common.AccessMask & (int)FileSystemRights.ReadPermissions) != 0)
            {
                hasOwnerRightsReadPermissions = true;
            }
        }

        if (requireProtectedDaclAndOwnerRights)
        {
            if ((descriptor.ControlFlags & ControlFlags.DiscretionaryAclProtected) == 0)
                return new("ProtectedTrustPolicyDaclRequired", "Policy directory and file must have protected DACLs.");

            if (descriptor.Owner.Value == "S-1-5-32-544" && !hasOwnerRightsReadPermissions)
            {
                return new("TrustPolicyOwnerRightsRestrictionRequired",
                    "Administrators-owned trust policy paths require an explicit non-mutating OWNER RIGHTS restriction.");
            }
        }

        return null;
    }
}
