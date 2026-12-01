using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using WinForge.Core.Apps;

namespace WinForge.Platform.Windows.Apps;

/// <summary>
/// Represents an in-memory RSA signing key entry used for explicit user-selected signing or isolated testing.
/// Never serializes or exports private key material.
/// </summary>
public sealed record InMemoryRsaSigningKey(
    SigningKeyIdentity Identity,
    RSA PrivateKey)
{
    public static InMemoryRsaSigningKey CreateFromRsa(
        RSA rsa,
        string displayName,
        string? certificateThumbprint = null,
        DateTimeOffset? notBeforeUtc = null,
        DateTimeOffset? notAfterUtc = null)
    {
        ArgumentNullException.ThrowIfNull(rsa);
        if (string.IsNullOrWhiteSpace(displayName))
            throw new ArgumentException("Display name is required.", nameof(displayName));

        if (rsa.KeySize < OfflinePackageSignatureSchema.MinimumRsaKeySizeBits)
        {
            throw new ArgumentException(
                $"RSA key size ({rsa.KeySize} bits) is below minimum required {OfflinePackageSignatureSchema.MinimumRsaKeySizeBits} bits.",
                nameof(rsa));
        }

        byte[] spkiBytes = rsa.ExportSubjectPublicKeyInfo();
        string keyId = Convert.ToHexStringLower(SHA256.HashData(spkiBytes));
        string spkiBase64 = Convert.ToBase64String(spkiBytes);

        var identity = new SigningKeyIdentity(
            KeyId: keyId,
            DisplayName: displayName.Trim(),
            PublicKeySpkiBase64: spkiBase64,
            CertificateThumbprint: certificateThumbprint,
            NotBeforeUtc: notBeforeUtc,
            NotAfterUtc: notAfterUtc);

        return new InMemoryRsaSigningKey(identity, rsa);
    }
}

/// <summary>
/// Signs the exact UTF-8 bytes of package.json using RSA-PSS-SHA256.
/// Reads CurrentUser\My certificate store strictly in ReadOnly mode and never exports private keys or modifies certificate stores.
/// </summary>
public sealed class WindowsPackageSigner : IOfflinePackageSigner
{
    private readonly IReadOnlyList<InMemoryRsaSigningKey>? _inMemoryKeys;
    private readonly Func<DateTimeOffset> _utcNowProvider;

    public WindowsPackageSigner(Func<DateTimeOffset>? utcNowProvider = null)
    {
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    }

    public WindowsPackageSigner(
        IReadOnlyList<InMemoryRsaSigningKey> inMemoryKeys,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        ArgumentNullException.ThrowIfNull(inMemoryKeys);
        _inMemoryKeys = inMemoryKeys;
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    }

    public Task<IReadOnlyList<SigningKeyIdentity>> GetAvailableSigningIdentitiesAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_inMemoryKeys is not null)
        {
            IReadOnlyList<SigningKeyIdentity> identities = _inMemoryKeys
                .Select(k => k.Identity)
                .OrderBy(k => k.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(k => k.KeyId, StringComparer.Ordinal)
                .ToList();
            return Task.FromResult(identities);
        }

        var discovered = new List<SigningKeyIdentity>();
        var seenKeyIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);

            foreach (var cert in store.Certificates)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    if (!cert.HasPrivateKey)
                        continue;

                    using RSA? rsaPublic = cert.GetRSAPublicKey();
                    if (rsaPublic is null || rsaPublic.KeySize < OfflinePackageSignatureSchema.MinimumRsaKeySizeBits)
                        continue;

                    byte[] spkiBytes = rsaPublic.ExportSubjectPublicKeyInfo();
                    string keyId = Convert.ToHexStringLower(SHA256.HashData(spkiBytes));
                    if (!seenKeyIds.Add(keyId))
                        continue;

                    string displayName = !string.IsNullOrWhiteSpace(cert.FriendlyName)
                        ? cert.FriendlyName.Trim()
                        : cert.GetNameInfo(X509NameType.SimpleName, forIssuer: false);

                    if (string.IsNullOrWhiteSpace(displayName))
                        displayName = cert.Subject;

                    discovered.Add(new SigningKeyIdentity(
                        KeyId: keyId,
                        DisplayName: displayName,
                        PublicKeySpkiBase64: Convert.ToBase64String(spkiBytes),
                        CertificateThumbprint: cert.Thumbprint,
                        NotBeforeUtc: new DateTimeOffset(cert.NotBefore.ToUniversalTime(), TimeSpan.Zero),
                        NotAfterUtc: new DateTimeOffset(cert.NotAfter.ToUniversalTime(), TimeSpan.Zero)));
                }
                catch (CryptographicException)
                {
                    // Skip unreadable or non-RSA certificates without failing enumeration.
                }
            }
        }
        catch (CryptographicException)
        {
            // Store does not exist or is inaccessible in ReadOnly mode; return empty list safely.
        }

        IReadOnlyList<SigningKeyIdentity> sorted = discovered
            .OrderBy(k => k.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(k => k.KeyId, StringComparer.Ordinal)
            .ToList();

        return Task.FromResult(sorted);
    }

    public Task<OfflinePackageSignatureEnvelope> SignManifestBytesAsync(
        ReadOnlyMemory<byte> exactManifestUtf8Bytes,
        string selectedKeyId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (exactManifestUtf8Bytes.IsEmpty)
            throw new ArgumentException("Manifest UTF-8 byte buffer must not be empty.", nameof(exactManifestUtf8Bytes));

        if (string.IsNullOrWhiteSpace(selectedKeyId))
            throw new ArgumentException("A signing keyId must be explicitly selected.", nameof(selectedKeyId));

        string normalizedKeyId = selectedKeyId.Trim().ToLowerInvariant();

        if (_inMemoryKeys is not null)
        {
            var match = _inMemoryKeys.FirstOrDefault(
                k => string.Equals(k.Identity.KeyId, normalizedKeyId, StringComparison.OrdinalIgnoreCase));

            if (match is null)
                throw new InvalidOperationException($"Selected signing key '{normalizedKeyId}' was not found.");

            return Task.FromResult(CreateSignatureEnvelope(
                exactManifestUtf8Bytes.Span,
                match.Identity,
                match.PrivateKey));
        }

        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);

        foreach (var cert in store.Certificates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!cert.HasPrivateKey)
                continue;

            using RSA? rsaPublic = cert.GetRSAPublicKey();
            if (rsaPublic is null || rsaPublic.KeySize < OfflinePackageSignatureSchema.MinimumRsaKeySizeBits)
                continue;

            byte[] spkiBytes = rsaPublic.ExportSubjectPublicKeyInfo();
            string keyId = Convert.ToHexStringLower(SHA256.HashData(spkiBytes));
            if (!string.Equals(keyId, normalizedKeyId, StringComparison.OrdinalIgnoreCase))
                continue;

            using RSA? rsaPrivate = cert.GetRSAPrivateKey();
            if (rsaPrivate is null)
                throw new InvalidOperationException($"Private key for certificate '{cert.Thumbprint}' is not accessible.");

            string displayName = !string.IsNullOrWhiteSpace(cert.FriendlyName)
                ? cert.FriendlyName.Trim()
                : cert.GetNameInfo(X509NameType.SimpleName, forIssuer: false);

            if (string.IsNullOrWhiteSpace(displayName))
                displayName = cert.Subject;

            var identity = new SigningKeyIdentity(
                KeyId: keyId,
                DisplayName: displayName,
                PublicKeySpkiBase64: Convert.ToBase64String(spkiBytes),
                CertificateThumbprint: cert.Thumbprint,
                NotBeforeUtc: new DateTimeOffset(cert.NotBefore.ToUniversalTime(), TimeSpan.Zero),
                NotAfterUtc: new DateTimeOffset(cert.NotAfter.ToUniversalTime(), TimeSpan.Zero));

            return Task.FromResult(CreateSignatureEnvelope(
                exactManifestUtf8Bytes.Span,
                identity,
                rsaPrivate));
        }

        throw new InvalidOperationException($"Selected signing key '{normalizedKeyId}' was not found in CurrentUser\\My certificate store.");
    }

    private OfflinePackageSignatureEnvelope CreateSignatureEnvelope(
        ReadOnlySpan<byte> exactManifestUtf8Bytes,
        SigningKeyIdentity identity,
        RSA rsaPrivateKey)
    {
        if (rsaPrivateKey.KeySize < OfflinePackageSignatureSchema.MinimumRsaKeySizeBits)
        {
            throw new CryptographicException(
                $"Signing key size ({rsaPrivateKey.KeySize} bits) is below minimum required {OfflinePackageSignatureSchema.MinimumRsaKeySizeBits} bits.");
        }

        string manifestSha256 = Convert.ToHexStringLower(SHA256.HashData(exactManifestUtf8Bytes));
        byte[] signatureBytes = rsaPrivateKey.SignData(
            exactManifestUtf8Bytes,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pss);

        return new OfflinePackageSignatureEnvelope(
            SchemaType: OfflinePackageSignatureSchema.SchemaType,
            SchemaVersion: OfflinePackageSignatureSchema.CurrentVersion,
            Algorithm: OfflinePackageSignatureSchema.AlgorithmRsaPssSha256,
            KeyId: identity.KeyId,
            ManifestSha256: manifestSha256,
            SignedAtUtc: _utcNowProvider().ToUniversalTime(),
            SignatureBase64: Convert.ToBase64String(signatureBytes),
            SignerMetadata: new OfflinePackageSignerMetadata(
                DisplayName: identity.DisplayName,
                CertificateThumbprint: identity.CertificateThumbprint,
                NotBeforeUtc: identity.NotBeforeUtc,
                NotAfterUtc: identity.NotAfterUtc,
                PublicKeySpkiBase64: identity.PublicKeySpkiBase64));
    }
}
