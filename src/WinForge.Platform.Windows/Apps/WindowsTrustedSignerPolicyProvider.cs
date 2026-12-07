using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using WinForge.Core.Apps;
using WinForge.Core.Security;
using WinForge.Platform.Windows.SystemHealth;

namespace WinForge.Platform.Windows.Apps;

/// <summary>
/// Loads the independent local trusted-signer policy from disk without ever auto-enrolling keys or modifying Windows certificate stores.
/// Missing policy supplies no trusted keys. Invalid documents report IsValid=false;
/// consumers must discard all entries, including partially parsed valid entries.
/// This content loader is for verification only; it does not establish filesystem authorization security.
/// InspectPolicySecurityAsync supplies separate read-only ACL prerequisites, never execution permission.
/// </summary>
public sealed class WindowsTrustedSignerPolicyProvider : ITrustedSignerPolicyProvider, ITrustedSignerPolicySecurityInspector
{
    private const long MaxPolicyFileBytes = 1024 * 1024;
    private readonly string _policyFilePath;

    public WindowsTrustedSignerPolicyProvider()
        : this(GetDefaultPolicyFilePath())
    {
    }

    public WindowsTrustedSignerPolicyProvider(string policyFilePath)
    {
        if (string.IsNullOrWhiteSpace(policyFilePath))
            throw new ArgumentException("Policy file path is required.", nameof(policyFilePath));

        _policyFilePath = Path.GetFullPath(policyFilePath);
    }

    public string PolicyFilePath => _policyFilePath;

    public Task<TrustedSignerPolicySecurityResult> InspectPolicySecurityAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => WindowsTrustedSignerPolicySecurityInspector.Inspect(_policyFilePath, cancellationToken), cancellationToken);

    public static string GetDefaultPolicyFilePath()
    {
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        return Path.Combine(
            programData,
            "WinForge",
            "trust",
            OfflinePackageSignatureSchema.DefaultTrustedSignerPolicyFileName);
    }

    public Task<TrustedSignerPolicyLoadResult> LoadPolicyAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!LocalPathSecurityGuard.TryValidateLocalPath(_policyFilePath, "Trusted signer policy path", out string validatedPath, out string? pathError))
        {
            return Task.FromResult(new TrustedSignerPolicyLoadResult(
                IsValid: false,
                SourceDescription: _policyFilePath,
                TrustedSigners: [],
                Diagnostics: [new("InvalidTrustedSignerPolicy", pathError ?? "Trusted signer policy path is invalid.", _policyFilePath)]));
        }

        if (LocalPathSecurityGuard.HasReparsePointAncestor(validatedPath, includeSelf: true, requireExistingAncestors: false))
        {
            return Task.FromResult(new TrustedSignerPolicyLoadResult(
                IsValid: false,
                SourceDescription: _policyFilePath,
                TrustedSigners: [],
                Diagnostics: [new("PolicyReparsePointRejected", "Trusted signer policy file or an ancestor directory is a reparse point or symlink and was rejected.", _policyFilePath)]));
        }

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            byte[] rawBytes;
            try
            {
                string? parentDir = Path.GetDirectoryName(validatedPath);
                if (string.IsNullOrWhiteSpace(parentDir))
                {
                    return new TrustedSignerPolicyLoadResult(
                        IsValid: false,
                        SourceDescription: _policyFilePath,
                        TrustedSigners: [],
                        Diagnostics: [new("PolicyReadFailed", "Failed to determine trusted-signer policy parent directory.", _policyFilePath)]);
                }

                if (!WindowsSystemHealthNative.TryOpenPinnedDirectory(
                        parentDir,
                        out SafeFileHandle? pinnedParent,
                        out string canonicalParent,
                        out bool dirUnsafe,
                        out int dirErr))
                {
                    if (dirUnsafe)
                    {
                        return new TrustedSignerPolicyLoadResult(
                            IsValid: false,
                            SourceDescription: _policyFilePath,
                            TrustedSigners: [],
                            Diagnostics: [new("PolicyReparsePointRejected", "Trusted signer policy ancestor directory is a reparse point or symlink and was rejected.", _policyFilePath)]);
                    }

                    if (dirErr is 2 or 3)
                    {
                        return new TrustedSignerPolicyLoadResult(
                            IsValid: true,
                            SourceDescription: _policyFilePath,
                            TrustedSigners: [],
                            Diagnostics: []);
                    }

                    return new TrustedSignerPolicyLoadResult(
                        IsValid: false,
                        SourceDescription: _policyFilePath,
                        TrustedSigners: [],
                        Diagnostics: [new("PolicyReadFailed", $"Failed to pin trusted-signer policy directory (Win32 {dirErr}).", _policyFilePath)]);
                }

                using (pinnedParent)
                {
                    string canonicalPrefix = canonicalParent.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    string canonicalPolicyPath = Path.Combine(canonicalParent, Path.GetFileName(validatedPath));

                    if (!WindowsSystemHealthNative.TryOpenVerifiedFileForRead(
                            canonicalPolicyPath,
                            canonicalPrefix,
                            canonicalPrefix,
                            out SafeFileHandle? policyHandle,
                            out _,
                            out long fileLength,
                            out bool fileUnsafe,
                            out int fileErr))
                    {
                        if (fileErr is 2 or 3)
                        {
                            return new TrustedSignerPolicyLoadResult(
                                IsValid: true,
                                SourceDescription: _policyFilePath,
                                TrustedSigners: [],
                                Diagnostics: []);
                        }

                        if (fileUnsafe)
                        {
                            return new TrustedSignerPolicyLoadResult(
                                IsValid: false,
                                SourceDescription: _policyFilePath,
                                TrustedSigners: [],
                                Diagnostics: [new("PolicyReparsePointRejected", "Trusted signer policy file is a symlink, reparse point, or hardlinked alias and was rejected.", _policyFilePath)]);
                        }

                        return new TrustedSignerPolicyLoadResult(
                            IsValid: false,
                            SourceDescription: _policyFilePath,
                            TrustedSigners: [],
                            Diagnostics: [new("PolicyReadFailed", $"Failed to open trusted-signer policy file safely (Win32 {fileErr}).", _policyFilePath)]);
                    }

                    using (policyHandle)
                    {
                        if (fileLength > MaxPolicyFileBytes)
                        {
                            return new TrustedSignerPolicyLoadResult(
                                IsValid: false,
                                SourceDescription: _policyFilePath,
                                TrustedSigners: [],
                                Diagnostics: [new("PolicyFileTooLarge", $"Trusted signer policy file exceeds {MaxPolicyFileBytes} bytes.", _policyFilePath)]);
                        }

                        using var ms = new MemoryStream((int)Math.Min(Math.Max(fileLength, 0), 65536));
                        byte[] buffer = new byte[8192];
                        long totalRead = 0;

                        while (true)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            int read = RandomAccess.Read(policyHandle!, buffer, totalRead);
                            if (read == 0)
                                break;

                            totalRead += read;
                            if (totalRead > MaxPolicyFileBytes)
                            {
                                return new TrustedSignerPolicyLoadResult(
                                    IsValid: false,
                                    SourceDescription: _policyFilePath,
                                    TrustedSigners: [],
                                    Diagnostics: [new("PolicyFileTooLarge", $"Trusted signer policy file exceeds {MaxPolicyFileBytes} bytes.", _policyFilePath)]);
                            }

                            ms.Write(buffer, 0, read);
                        }

                        rawBytes = ms.ToArray();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new TrustedSignerPolicyLoadResult(
                    IsValid: false,
                    SourceDescription: _policyFilePath,
                    TrustedSigners: [],
                    Diagnostics: [new("PolicyReadFailed", "Failed to read local trusted-signer policy file.", _policyFilePath, ex.HResult)]);
            }

            return ParseAndValidatePolicyJson(rawBytes, _policyFilePath);
        }, cancellationToken);
    }

    public static TrustedSignerPolicyLoadResult ParseAndValidatePolicyJson(
        ReadOnlySpan<byte> utf8Json,
        string? sourceDescription = null)
    {
        if (utf8Json.StartsWith(System.Text.Encoding.UTF8.Preamble))
            utf8Json = utf8Json[3..];

        if (utf8Json.IsEmpty)
        {
            return new TrustedSignerPolicyLoadResult(
                IsValid: false,
                SourceDescription: sourceDescription,
                TrustedSigners: [],
                Diagnostics: [new("InvalidTrustedSignerPolicy", "Trusted signer policy file is empty.", "$")]);
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(utf8Json.ToArray(), new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 8
            });
        }
        catch (JsonException)
        {
            return new TrustedSignerPolicyLoadResult(
                IsValid: false,
                SourceDescription: sourceDescription,
                TrustedSigners: [],
                Diagnostics: [new("InvalidTrustedSignerPolicy", "Trusted signer policy file is not valid JSON.", "$")]);
        }

        using (doc)
        {
            if (JsonSecurityValidator.HasDuplicatePropertyNames(utf8Json, maxDepth: 8))
            {
                return new TrustedSignerPolicyLoadResult(
                    IsValid: false,
                    SourceDescription: sourceDescription,
                    TrustedSigners: [],
                    Diagnostics: [new("InvalidTrustedSignerPolicy", "Trusted signer policy file contains duplicate property names or invalid JSON text.", "$")]);
            }

            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new TrustedSignerPolicyLoadResult(
                    IsValid: false,
                    SourceDescription: sourceDescription,
                    TrustedSigners: [],
                    Diagnostics: [new("InvalidTrustedSignerPolicy", "Root JSON element in trusted signer policy must be an object.", "$")]);
            }

            if (!root.TryGetProperty("schemaType", out var schemaTypeProp) ||
                schemaTypeProp.ValueKind != JsonValueKind.String ||
                !string.Equals(schemaTypeProp.GetString(), OfflinePackageSignatureSchema.TrustedSignerPolicySchemaType, StringComparison.Ordinal))
            {
                return new TrustedSignerPolicyLoadResult(
                    IsValid: false,
                    SourceDescription: sourceDescription,
                    TrustedSigners: [],
                    Diagnostics: [new("UnsupportedPolicySchema", $"Trusted signer policy must declare schemaType '{OfflinePackageSignatureSchema.TrustedSignerPolicySchemaType}'.", "schemaType")]);
            }

            if (!root.TryGetProperty("schemaVersion", out var verProp) ||
                verProp.ValueKind != JsonValueKind.Number ||
                !verProp.TryGetInt32(out int ver) ||
                ver != OfflinePackageSignatureSchema.TrustedSignerPolicyVersion)
            {
                return new TrustedSignerPolicyLoadResult(
                    IsValid: false,
                    SourceDescription: sourceDescription,
                    TrustedSigners: [],
                    Diagnostics: [new("UnsupportedPolicySchemaVersion", $"Unsupported trusted signer policy schemaVersion.", "schemaVersion")]);
            }

            if (!root.TryGetProperty("trustedSigners", out var signersProp) ||
                signersProp.ValueKind != JsonValueKind.Array)
            {
                return new TrustedSignerPolicyLoadResult(
                    IsValid: false,
                    SourceDescription: sourceDescription,
                    TrustedSigners: [],
                    Diagnostics: [new("InvalidTrustedSignerPolicy", "Required array 'trustedSigners' is missing.", "trustedSigners")]);
            }

            var validSigners = new List<TrustedSignerEntry>();
            var diagnostics = new List<OfflineInventoryDiagnostic>();
            var seenKeyIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            int index = 0;
            foreach (var item in signersProp.EnumerateArray())
            {
                string fieldPath = $"trustedSigners[{index}]";
                index++;

                if (item.ValueKind != JsonValueKind.Object)
                {
                    diagnostics.Add(new("InvalidTrustedSignerPolicyEntry", $"Entry at '{fieldPath}' must be an object.", fieldPath));
                    continue;
                }

                string? keyId = item.TryGetProperty("keyId", out var kProp) && kProp.ValueKind == JsonValueKind.String
                    ? kProp.GetString()?.Trim().ToLowerInvariant()
                    : null;
                string? spkiBase64 = item.TryGetProperty("publicKeySpkiBase64", out var sProp) && sProp.ValueKind == JsonValueKind.String
                    ? sProp.GetString()?.Trim()
                    : null;
                string? displayName = item.TryGetProperty("displayName", out var dProp) && dProp.ValueKind == JsonValueKind.String
                    ? dProp.GetString()?.Trim()
                    : null;

                if (string.IsNullOrWhiteSpace(keyId) ||
                    string.IsNullOrWhiteSpace(spkiBase64) ||
                    string.IsNullOrWhiteSpace(displayName))
                {
                    diagnostics.Add(new("InvalidTrustedSignerPolicyEntry", $"Entry at '{fieldPath}' is missing required 'keyId', 'publicKeySpkiBase64', or 'displayName'.", fieldPath));
                    continue;
                }

                if (!TryValidateRsaPublicKeySpki(spkiBase64, out string computedKeyId, out string? keyError))
                {
                    diagnostics.Add(new("InvalidTrustedSignerPolicyEntry", $"Invalid public key at '{fieldPath}': {keyError}", fieldPath));
                    continue;
                }

                if (!string.Equals(keyId, computedKeyId, StringComparison.OrdinalIgnoreCase))
                {
                    diagnostics.Add(new("InvalidTrustedSignerPolicyEntry", $"Entry at '{fieldPath}' has keyId '{keyId}' that does not match SPKI SHA-256 '{computedKeyId}'.", fieldPath));
                    continue;
                }

                if (!seenKeyIds.Add(computedKeyId))
                {
                    diagnostics.Add(new("DuplicateTrustedSignerKeyId", $"Duplicate trusted signer keyId '{computedKeyId}' at '{fieldPath}'.", fieldPath));
                    continue;
                }

                DateTimeOffset? notBefore = null;
                if (item.TryGetProperty("notBeforeUtc", out var nbProp) && nbProp.ValueKind != JsonValueKind.Null)
                {
                    if (nbProp.ValueKind != JsonValueKind.String ||
                        !DateTimeOffset.TryParse(
                            nbProp.GetString(),
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal,
                            out var parsedNb))
                    {
                        diagnostics.Add(new("InvalidTrustedSignerPolicyEntry", $"Invalid notBeforeUtc timestamp at '{fieldPath}'.", fieldPath));
                        continue;
                    }
                    notBefore = parsedNb.ToUniversalTime();
                }

                DateTimeOffset? notAfter = null;
                if (item.TryGetProperty("notAfterUtc", out var naProp) && naProp.ValueKind != JsonValueKind.Null)
                {
                    if (naProp.ValueKind != JsonValueKind.String ||
                        !DateTimeOffset.TryParse(
                            naProp.GetString(),
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal,
                            out var parsedNa))
                    {
                        diagnostics.Add(new("InvalidTrustedSignerPolicyEntry", $"Invalid notAfterUtc timestamp at '{fieldPath}'.", fieldPath));
                        continue;
                    }
                    notAfter = parsedNa.ToUniversalTime();
                }

                string? thumbprint = item.TryGetProperty("certificateThumbprint", out var tProp) && tProp.ValueKind == JsonValueKind.String
                    ? tProp.GetString()?.Trim()
                    : null;
                string? notes = item.TryGetProperty("notes", out var nProp) && nProp.ValueKind == JsonValueKind.String
                    ? nProp.GetString()?.Trim()
                    : null;

                validSigners.Add(new TrustedSignerEntry(
                    computedKeyId,
                    spkiBase64,
                    displayName,
                    notBefore,
                    notAfter,
                    thumbprint,
                    notes));
            }

            return new TrustedSignerPolicyLoadResult(
                IsValid: diagnostics.Count == 0,
                SourceDescription: sourceDescription,
                TrustedSigners: diagnostics.Count == 0 ? validSigners : [],
                Diagnostics: diagnostics);
        }
    }

    internal static bool TryValidateRsaPublicKeySpki(
        string spkiBase64,
        out string computedKeyId,
        out string? error)
    {
        computedKeyId = "";
        error = null;

        byte[] spkiBytes;
        try
        {
            spkiBytes = Convert.FromBase64String(spkiBase64);
        }
        catch (FormatException)
        {
            error = "Public key SPKI is not valid Base64.";
            return false;
        }

        if (spkiBytes.Length == 0 || spkiBytes.Length > 16384)
        {
            error = "Public key SPKI byte length is out of bounds.";
            return false;
        }

        try
        {
            using var rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(spkiBytes, out int bytesRead);
            if (bytesRead != spkiBytes.Length)
            {
                error = "Public key SPKI contains trailing unparsed bytes.";
                return false;
            }

            if (rsa.KeySize < OfflinePackageSignatureSchema.MinimumRsaKeySizeBits)
            {
                error = $"RSA key size ({rsa.KeySize} bits) is below minimum required {OfflinePackageSignatureSchema.MinimumRsaKeySizeBits} bits.";
                return false;
            }

            byte[] canonicalSpki = rsa.ExportSubjectPublicKeyInfo();
            computedKeyId = Convert.ToHexStringLower(SHA256.HashData(canonicalSpki));
            return true;
        }
        catch (CryptographicException)
        {
            error = "Public key SPKI is not a valid RSA SubjectPublicKeyInfo structure.";
            return false;
        }
    }
}
