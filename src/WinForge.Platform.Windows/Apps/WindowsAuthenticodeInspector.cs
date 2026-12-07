using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32.SafeHandles;
using WinForge.Core.Apps;
using WinForge.Core.Security;
using WinForge.Platform.Windows.SystemHealth;

namespace WinForge.Platform.Windows.Apps;

/// <summary>
/// Inspects Windows Authenticode signatures on .exe and .msi installer files strictly offline
/// without executing the binary or performing network revocation checks.
/// </summary>
public sealed class WindowsAuthenticodeInspector : IInstallerAuthenticodeInspector
{
    private static readonly Guid WinTrustActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    private const int ErrorSuccess = 0;
    private const int TrustENoSignature = unchecked((int)0x800B0100);
    private const int TrustEExplicitDistrust = unchecked((int)0x800B0111);
    private const int TrustESubjectFormUnknown = unchecked((int)0x800B0003);
    private const int TrustEProviderUnknown = unchecked((int)0x800B0001);
    private const int TrustESubjectNotTrusted = unchecked((int)0x800B0004);
    private const int TrustEBadDigest = unchecked((int)0x80096010);
    private const int CryptESecuritySettings = unchecked((int)0x80092026);
    private const int CertEExpired = unchecked((int)0x800B0101);
    private const int CertEUntrustedRoot = unchecked((int)0x800B0109);
    private const int CertEUntrustedTestRoot = unchecked((int)0x800B0112);
    private const int CertEChaining = unchecked((int)0x800B010A);

    public async Task<InstallerAuthenticodeInspectResult> InspectFileAsync(
        string fullFilePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!LocalPathSecurityGuard.TryValidateLocalPath(fullFilePath, "Installer path", out string validatedPath, out _))
        {
            return new InstallerAuthenticodeInspectResult(
                Status: InstallerAuthenticodeStatus.NotEvaluated,
                RevocationStatus: OfflineRevocationStatus.NotApplicable,
                DiagnosticMessage: "Target file path is invalid for Authenticode inspection.");
        }

        string extension = Path.GetExtension(validatedPath);
        if (!string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(extension, ".msi", StringComparison.OrdinalIgnoreCase))
        {
            return new InstallerAuthenticodeInspectResult(
                Status: InstallerAuthenticodeStatus.NotApplicable,
                RevocationStatus: OfflineRevocationStatus.NotApplicable,
                DiagnosticMessage: $"Authenticode inspection is not applicable to '{extension}' files.");
        }

        string? parentDir = Path.GetDirectoryName(validatedPath);
        if (string.IsNullOrWhiteSpace(parentDir))
        {
            return new InstallerAuthenticodeInspectResult(
                Status: InstallerAuthenticodeStatus.NotEvaluated,
                RevocationStatus: OfflineRevocationStatus.NotApplicable,
                DiagnosticMessage: "Target file was not found for Authenticode inspection.");
        }

        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!WindowsSystemHealthNative.TryOpenPinnedDirectory(
                    parentDir,
                    out SafeFileHandle? pinnedParent,
                    out string canonicalParent,
                    out bool dirUnsafe,
                    out int dirErr))
            {
                string msg = dirUnsafe
                    ? "Target file parent directory contains a symlink or reparse point and was refused."
                    : dirErr is 2 or 3
                        ? "Target file was not found for Authenticode inspection."
                        : $"Failed to open target parent directory for Authenticode inspection (Win32 {dirErr}).";
                return new InstallerAuthenticodeInspectResult(
                    Status: InstallerAuthenticodeStatus.NotEvaluated,
                    RevocationStatus: OfflineRevocationStatus.NotApplicable,
                    DiagnosticMessage: msg);
            }

            using (pinnedParent)
            {
                string canonicalPrefix = canonicalParent.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string targetInPinnedDir = Path.Combine(canonicalParent, Path.GetFileName(validatedPath));
                if (!WindowsSystemHealthNative.TryOpenVerifiedFileForRead(
                        targetInPinnedDir,
                        canonicalPrefix,
                        canonicalPrefix,
                        out SafeFileHandle? verifiedHandle,
                        out _,
                        out _,
                        out bool fileUnsafe,
                        out int fileErr))
                {
                    string msg = fileUnsafe
                        ? "Target file is a symlink, reparse point, or hardlinked alias and was refused for Authenticode inspection."
                        : fileErr is 2 or 3
                            ? "Target file was not found for Authenticode inspection."
                            : $"Failed to open target file safely for Authenticode inspection (Win32 {fileErr}).";
                    return new InstallerAuthenticodeInspectResult(
                        Status: InstallerAuthenticodeStatus.NotEvaluated,
                        RevocationStatus: OfflineRevocationStatus.NotApplicable,
                        DiagnosticMessage: msg);
                }

                using (verifiedHandle)
                    return InspectOnWindows(verifiedHandle!, targetInPinnedDir);
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<InstallerAuthenticodeInspectResult> InspectFileHandleAsync(
        SafeFileHandle fileHandle,
        string fullFilePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (fileHandle is null || fileHandle.IsInvalid || fileHandle.IsClosed)
        {
            return Task.FromResult(new InstallerAuthenticodeInspectResult(
                Status: InstallerAuthenticodeStatus.NotEvaluated,
                RevocationStatus: OfflineRevocationStatus.NotApplicable,
                DiagnosticMessage: "Verified file handle is invalid or closed for Authenticode inspection."));
        }

        if (!LocalPathSecurityGuard.TryValidateLocalPath(fullFilePath, "Installer path", out string validatedPath, out _))
        {
            return Task.FromResult(new InstallerAuthenticodeInspectResult(
                Status: InstallerAuthenticodeStatus.NotEvaluated,
                RevocationStatus: OfflineRevocationStatus.NotApplicable,
                DiagnosticMessage: "Target file path is invalid for Authenticode inspection."));
        }

        string extension = Path.GetExtension(validatedPath);
        if (!string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(extension, ".msi", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(new InstallerAuthenticodeInspectResult(
                Status: InstallerAuthenticodeStatus.NotApplicable,
                RevocationStatus: OfflineRevocationStatus.NotApplicable,
                DiagnosticMessage: $"Authenticode inspection is not applicable to '{extension}' files."));
        }

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!WindowsSystemHealthNative.TryGetCanonicalPath(fileHandle, out string canonicalHandlePath, out int pathErr))
            {
                return new InstallerAuthenticodeInspectResult(
                    Status: InstallerAuthenticodeStatus.NotEvaluated,
                    RevocationStatus: OfflineRevocationStatus.NotApplicable,
                    DiagnosticMessage: $"Failed to verify Authenticode file handle identity (Win32 {pathErr}).");
            }

            string expectedLongPath = Path.TrimEndingDirectorySeparator(WindowsSystemHealthNative.TryResolveLongPath(validatedPath));
            string normalizedHandlePath = Path.TrimEndingDirectorySeparator(canonicalHandlePath);
            if (!string.Equals(normalizedHandlePath, expectedLongPath, StringComparison.OrdinalIgnoreCase))
            {
                return new InstallerAuthenticodeInspectResult(
                    Status: InstallerAuthenticodeStatus.NotEvaluated,
                    RevocationStatus: OfflineRevocationStatus.NotApplicable,
                    DiagnosticMessage: "Verified file handle path does not match target file path.");
            }

            return InspectOnWindows(fileHandle, normalizedHandlePath);
        }, cancellationToken);
    }

    private static InstallerAuthenticodeInspectResult InspectOnWindows(SafeFileHandle fileHandle, string fullFilePath)
    {
        int nativeStatus = VerifyEmbeddedSignatureOffline(
            fileHandle,
            fullFilePath,
            out string? publisherName,
            out string? thumbprint,
            out DateTimeOffset? notBeforeUtc,
            out DateTimeOffset? notAfterUtc);

        InstallerAuthenticodeStatus status = MapNativeStatus(nativeStatus, notAfterUtc);
        string diagnostic = DescribeStatus(status, nativeStatus);

        return new InstallerAuthenticodeInspectResult(
            Status: status,
            PublisherDisplayName: publisherName,
            CertificateThumbprint: thumbprint,
            NotBeforeUtc: notBeforeUtc,
            NotAfterUtc: notAfterUtc,
            RevocationStatus: status == InstallerAuthenticodeStatus.NotApplicable
                ? OfflineRevocationStatus.NotApplicable
                : OfflineRevocationStatus.RevocationUnknownOffline,
            NativeStatusCode: nativeStatus,
            DiagnosticMessage: diagnostic);
    }

    internal static InstallerAuthenticodeStatus MapNativeStatus(int nativeStatus, DateTimeOffset? notAfterUtc = null)
    {
        return nativeStatus switch
        {
            ErrorSuccess => InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown,
            TrustENoSignature or TrustESubjectFormUnknown or TrustEProviderUnknown => InstallerAuthenticodeStatus.UnsignedExecutable,
            CertEExpired => InstallerAuthenticodeStatus.CertificateExpired,
            CertEUntrustedRoot or CertEUntrustedTestRoot or CertEChaining or CryptESecuritySettings => InstallerAuthenticodeStatus.UntrustedOrUnknownPublisher,
            TrustEBadDigest or TrustEExplicitDistrust or TrustESubjectNotTrusted => InstallerAuthenticodeStatus.InvalidSignature,
            _ => notAfterUtc.HasValue && notAfterUtc.Value < DateTimeOffset.UtcNow
                ? InstallerAuthenticodeStatus.CertificateExpired
                : InstallerAuthenticodeStatus.InvalidSignature
        };
    }

    private static string DescribeStatus(InstallerAuthenticodeStatus status, int nativeStatus)
    {
        return status switch
        {
            InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown =>
                "Authenticode signature is cryptographically valid; certificate revocation was not checked offline.",
            InstallerAuthenticodeStatus.UnsignedExecutable =>
                "Executable or installer does not contain an embedded Authenticode signature.",
            InstallerAuthenticodeStatus.CertificateExpired =>
                $"Installer Authenticode signer certificate has expired (0x{nativeStatus:X8}).",
            InstallerAuthenticodeStatus.UntrustedOrUnknownPublisher =>
                $"Installer Authenticode signer chain is untrusted or unknown on this machine (0x{nativeStatus:X8}).",
            InstallerAuthenticodeStatus.InvalidSignature =>
                $"Installer Authenticode signature is invalid or digest mismatch occurred (0x{nativeStatus:X8}).",
            _ => $"Authenticode inspection completed with status '{status}' (0x{nativeStatus:X8})."
        };
    }

    private static int VerifyEmbeddedSignatureOffline(
        SafeFileHandle fileHandle,
        string fullFilePath,
        out string? publisherName,
        out string? thumbprint,
        out DateTimeOffset? notBeforeUtc,
        out DateTimeOffset? notAfterUtc)
    {
        publisherName = null;
        thumbprint = null;
        notBeforeUtc = null;
        notAfterUtc = null;

        IntPtr pFilePath = IntPtr.Zero;
        IntPtr pFileInfo = IntPtr.Zero;
        bool addedRef = false;
        Guid action = WinTrustActionGenericVerifyV2;
        var trustData = default(WinTrustData);

        try
        {
            fileHandle.DangerousAddRef(ref addedRef);
            pFilePath = Marshal.StringToCoTaskMemUni(fullFilePath);
            var fileInfo = new WinTrustFileInfo
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                pcwszFilePath = pFilePath,
                hFile = fileHandle.DangerousGetHandle(),
                pgKnownSubject = IntPtr.Zero
            };

            pFileInfo = Marshal.AllocCoTaskMem(Marshal.SizeOf<WinTrustFileInfo>());
            Marshal.StructureToPtr(fileInfo, pFileInfo, fDeleteOld: false);

            trustData = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                pPolicyCallbackData = IntPtr.Zero,
                pSIPClientData = IntPtr.Zero,
                dwUIChoice = 2, // WTD_UI_NONE
                fdwRevocationChecks = 0, // WTD_REVOKE_NONE
                dwUnionChoice = 1, // WTD_CHOICE_FILE
                pFile = pFileInfo,
                dwStateAction = 1, // WTD_STATEACTION_VERIFY
                hWVTStateData = IntPtr.Zero,
                pwszURLReference = IntPtr.Zero,
                // WTD_REVOCATION_CHECK_NONE (0x10) | WTD_CACHE_ONLY_URL_RETRIEVAL (0x1000)
                dwProvFlags = 0x00001010,
                dwUIContext = 0
            };

            int nativeStatus = WinVerifyTrust(IntPtr.Zero, ref action, ref trustData);
            if (trustData.hWVTStateData != IntPtr.Zero)
            {
                TryExtractSignerCertificateFromStateData(
                    trustData.hWVTStateData,
                    out publisherName,
                    out thumbprint,
                    out notBeforeUtc,
                    out notAfterUtc);
            }

            return nativeStatus;
        }
        finally
        {
            if (trustData.hWVTStateData != IntPtr.Zero)
            {
                trustData.dwStateAction = 2; // WTD_STATEACTION_CLOSE
                _ = WinVerifyTrust(IntPtr.Zero, ref action, ref trustData);
            }

            if (pFileInfo != IntPtr.Zero)
                Marshal.FreeCoTaskMem(pFileInfo);
            if (pFilePath != IntPtr.Zero)
                Marshal.FreeCoTaskMem(pFilePath);
            if (addedRef)
                fileHandle.DangerousRelease();
        }
    }

    private static void TryExtractSignerCertificateFromStateData(
        IntPtr hWvtStateData,
        out string? publisherName,
        out string? thumbprint,
        out DateTimeOffset? notBeforeUtc,
        out DateTimeOffset? notAfterUtc)
    {
        publisherName = null;
        thumbprint = null;
        notBeforeUtc = null;
        notAfterUtc = null;

        try
        {
            IntPtr pProvData = WTHelperProvDataFromStateData(hWvtStateData);
            if (pProvData == IntPtr.Zero)
                return;

            IntPtr pSigner = WTHelperGetProvSignerFromChain(pProvData, 0, fCounterSigner: false, 0);
            if (pSigner == IntPtr.Zero)
                return;

            IntPtr pProvCert = WTHelperGetProvCertFromChain(pSigner, 0);
            if (pProvCert == IntPtr.Zero)
                return;

            var certHeader = Marshal.PtrToStructure<CryptProviderCertHeader>(pProvCert);
            if (certHeader.pCert == IntPtr.Zero)
                return;

            using var cert2 = new X509Certificate2(certHeader.pCert);
            publisherName = cert2.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
            if (string.IsNullOrWhiteSpace(publisherName))
                publisherName = cert2.Subject;

            thumbprint = cert2.Thumbprint;
            notBeforeUtc = new DateTimeOffset(cert2.NotBefore.ToUniversalTime(), TimeSpan.Zero);
            notAfterUtc = new DateTimeOffset(cert2.NotAfter.ToUniversalTime(), TimeSpan.Zero);
        }
        catch (CryptographicException)
        {
            // Unsigned or unreadable certificate metadata; WinVerifyTrust result governs status.
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CryptProviderCertHeader
    {
        public uint cbStruct;
        public IntPtr pCert;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false)]
    private static extern int WinVerifyTrust(
        IntPtr hwnd,
        [In] ref Guid pgActionID,
        [In] ref WinTrustData pWVTData);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperProvDataFromStateData(IntPtr hStateData);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvSignerFromChain(
        IntPtr pProvData,
        uint idxSigner,
        [MarshalAs(UnmanagedType.Bool)] bool fCounterSigner,
        uint idxCounterSigner);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern IntPtr WTHelperGetProvCertFromChain(
        IntPtr pSgnr,
        uint idxCert);
}
