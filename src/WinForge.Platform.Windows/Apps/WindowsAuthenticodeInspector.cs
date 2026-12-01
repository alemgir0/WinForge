using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using WinForge.Core.Apps;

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

    public Task<InstallerAuthenticodeInspectResult> InspectFileAsync(
        string fullFilePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(fullFilePath) || !File.Exists(fullFilePath))
        {
            return Task.FromResult(new InstallerAuthenticodeInspectResult(
                Status: InstallerAuthenticodeStatus.NotEvaluated,
                RevocationStatus: OfflineRevocationStatus.NotApplicable,
                DiagnosticMessage: "Target file was not found for Authenticode inspection."));
        }

        string extension = Path.GetExtension(fullFilePath);
        if (!string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(extension, ".msi", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(new InstallerAuthenticodeInspectResult(
                Status: InstallerAuthenticodeStatus.NotApplicable,
                RevocationStatus: OfflineRevocationStatus.NotApplicable,
                DiagnosticMessage: $"Authenticode inspection is not applicable to '{extension}' files."));
        }

        return Task.FromResult(InspectOnWindows(fullFilePath));
    }

    private static InstallerAuthenticodeInspectResult InspectOnWindows(string fullFilePath)
    {
        int nativeStatus = VerifyEmbeddedSignatureOffline(fullFilePath);
        TryExtractSignerCertificateMetadata(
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

    private static int VerifyEmbeddedSignatureOffline(string fullFilePath)
    {
        IntPtr pFilePath = IntPtr.Zero;
        IntPtr pFileInfo = IntPtr.Zero;

        try
        {
            pFilePath = Marshal.StringToCoTaskMemUni(fullFilePath);
            var fileInfo = new WinTrustFileInfo
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                pcwszFilePath = pFilePath,
                hFile = IntPtr.Zero,
                pgKnownSubject = IntPtr.Zero
            };

            pFileInfo = Marshal.AllocCoTaskMem(Marshal.SizeOf<WinTrustFileInfo>());
            Marshal.StructureToPtr(fileInfo, pFileInfo, fDeleteOld: false);

            var trustData = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                pPolicyCallbackData = IntPtr.Zero,
                pSIPClientData = IntPtr.Zero,
                dwUIChoice = 2, // WTD_UI_NONE
                fdwRevocationChecks = 0, // WTD_REVOKE_NONE
                dwUnionChoice = 1, // WTD_CHOICE_FILE
                pFile = pFileInfo,
                dwStateAction = 0, // WTD_STATEACTION_IGNORE
                hWVTStateData = IntPtr.Zero,
                pwszURLReference = IntPtr.Zero,
                // WTD_REVOCATION_CHECK_NONE (0x10) | WTD_CACHE_ONLY_URL_RETRIEVAL (0x1000)
                dwProvFlags = 0x00001010,
                dwUIContext = 0
            };

            Guid action = WinTrustActionGenericVerifyV2;
            return WinVerifyTrust(IntPtr.Zero, ref action, ref trustData);
        }
        finally
        {
            if (pFileInfo != IntPtr.Zero)
                Marshal.FreeCoTaskMem(pFileInfo);
            if (pFilePath != IntPtr.Zero)
                Marshal.FreeCoTaskMem(pFilePath);
        }
    }

    private static void TryExtractSignerCertificateMetadata(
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

        try
        {
#pragma warning disable SYSLIB0057
            using X509Certificate basicCert = X509Certificate.CreateFromSignedFile(fullFilePath);
            using var cert2 = new X509Certificate2(basicCert);
#pragma warning restore SYSLIB0057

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
}
