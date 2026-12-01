using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Unicode;
using WinForge.Core.Apps;

namespace WinForge.Modules.Apps;

/// <summary>
/// Orchestrates privacy-minimized offline inventory export, untrusted JSON import validation, and read-only querying.
/// Never invokes WinGet, network operations, or command execution.
/// </summary>
public sealed partial class OfflineInventoryService(
    IOfflineInventoryStore store,
    OfflineInventoryValidationLimits? validationLimits = null)
{
    private const int ErrorFileExistsHResult = unchecked((int)0x80070050);
    private static readonly HashSet<string> SupportedArchitectures = new(StringComparer.OrdinalIgnoreCase)
    {
        "x64", "x86", "arm64"
    };
    private static readonly HashSet<string> SupportedRegistryViews = new(StringComparer.Ordinal)
    {
        "Registry64", "Registry32", "Shared"
    };
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    private readonly IOfflineInventoryStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly OfflineInventoryValidationLimits _limits = validationLimits ?? OfflineInventoryValidationLimits.Default;

    public OfflineInventoryDocument CreateDocument(
        ApplicationInventoryResult inventory,
        PackageCatalogCheckResult? catalogResult = null,
        DateTimeOffset? exportedAtUtc = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        cancellationToken.ThrowIfCancellationRequested();

        var timestamp = (exportedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var target = _store.GetLocalTarget();
        var producer = new OfflineInventoryProducer(
            OfflineInventorySchema.ProducerName,
            OfflineInventorySchema.CurrentVersion);

        var distinctApps = inventory.Applications
            .DistinctBy(app => app.Identity)
            .ToArray();

        var exportedApps = new List<OfflineInventoryApplication>(distinctApps.Length);
        foreach (var app in distinctApps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            exportedApps.Add(MapApplication(app, catalogResult));
        }

        var orderedApps = OrderDeterministically(exportedApps, cancellationToken);
        return new OfflineInventoryDocument(
            OfflineInventorySchema.CurrentVersion,
            timestamp,
            producer,
            target,
            orderedApps);
    }

    public async Task<OfflineInventoryExportResult> ExportAsync(
        ApplicationInventoryResult inventory,
        string destinationPath,
        PackageCatalogCheckResult? catalogResult = null,
        bool allowOverwrite = false,
        DateTimeOffset? exportedAtUtc = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            return new(false, null, null,
                [new("InvalidDestinationPath", "A destination file or directory path is required.", "destinationPath")]);
        }

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var document = CreateDocument(inventory, catalogResult, exportedAtUtc, cancellationToken);
            return await ExportDocumentAsync(document, destinationPath, allowOverwrite, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new(false, destinationPath, null, [MapWriteException(ex)]);
        }
    }

    public async Task<OfflineInventoryExportResult> ExportDocumentAsync(
        OfflineInventoryDocument document,
        string destinationPath,
        bool allowOverwrite = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            return new(false, null, null,
                [new("InvalidDestinationPath", "A destination file or directory path is required.", "destinationPath")]);
        }

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var normalized = NormalizeForExport(document, cancellationToken);
            byte[] utf8Json = SerializeToUtf8Bytes(normalized, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            string finalPath = await _store.WriteExportFileAsync(destinationPath, utf8Json, allowOverwrite, cancellationToken).ConfigureAwait(false);
            return new(true, finalPath, normalized, []);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new(false, destinationPath, null, [MapWriteException(ex)]);
        }
    }

    public static byte[] SerializeToUtf8Bytes(
        OfflineInventoryDocument document,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var normalized = NormalizeForExport(document, cancellationToken);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", normalized.SchemaVersion);
            writer.WriteString("exportedAtUtc", normalized.ExportedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

            writer.WritePropertyName("producer");
            writer.WriteStartObject();
            writer.WriteString("name", normalized.Producer.Name);
            writer.WriteNumber("schemaVersion", normalized.Producer.SchemaVersion);
            writer.WriteEndObject();

            writer.WritePropertyName("target");
            writer.WriteStartObject();
            writer.WriteString("osFamily", normalized.Target.OsFamily);
            writer.WriteString("osVersion", normalized.Target.OsVersion);
            writer.WriteString("architecture", normalized.Target.Architecture);
            writer.WriteEndObject();

            writer.WritePropertyName("applications");
            writer.WriteStartArray();
            foreach (var app in normalized.Applications)
            {
                cancellationToken.ThrowIfCancellationRequested();
                writer.WriteStartObject();

                writer.WritePropertyName("registrationIdentity");
                writer.WriteStartObject();
                writer.WriteString("source", app.RegistrationIdentity.Source);
                writer.WriteString("id", app.RegistrationIdentity.Id);
                writer.WriteEndObject();

                writer.WriteString("displayName", app.DisplayName);
                WriteNullableString(writer, "displayVersion", app.DisplayVersion);
                WriteNullableString(writer, "publisher", app.Publisher);
                writer.WriteString("scope", app.Scope.ToString());
                writer.WriteString("registrationSource", app.RegistrationSource);
                WriteNullableString(writer, "registryView", app.RegistryView);
                WriteNullableString(writer, "verifiedPackageId", app.VerifiedPackageId);

                writer.WritePropertyName("packageSource");
                if (app.PackageSource is not null)
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", app.PackageSource.Id);
                    writer.WriteString("name", app.PackageSource.Name);
                    writer.WriteString("type", app.PackageSource.Type);
                    writer.WriteEndObject();
                }
                else
                {
                    writer.WriteNullValue();
                }

                writer.WriteString("identityStatus", app.IdentityStatus.ToString());
                writer.WriteString("updateStatus", app.UpdateStatus.ToString());
                WriteNullableString(writer, "availableVersion", app.AvailableVersion);

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.Flush();
        }

        string jsonText = Encoding.UTF8.GetString(stream.ToArray()).Replace("\r\n", "\n", StringComparison.Ordinal);
        return Encoding.UTF8.GetBytes(jsonText);
    }

    public static string Serialize(
        OfflineInventoryDocument document,
        CancellationToken cancellationToken = default) =>
        Encoding.UTF8.GetString(SerializeToUtf8Bytes(document, cancellationToken));

    public async Task<OfflineInventoryImportResult> ImportAsync(
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return new(false, null, null,
                [new("InvalidSourcePath", "An inventory file path is required.", "sourcePath")]);
        }

        cancellationToken.ThrowIfCancellationRequested();

        byte[] rawBytes;
        try
        {
            rawBytes = await _store.ReadImportFileAsync(sourcePath, _limits.MaxFileSizeBytes, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException ex)
        {
            return new(false, sourcePath, null,
                [new("OversizedInput", $"Inventory file exceeds the maximum allowed size of {_limits.MaxFileSizeBytes} bytes.", "file", ex.HResult)]);
        }
        catch (FileNotFoundException ex)
        {
            return new(false, sourcePath, null,
                [new("FileNotFound", "The selected inventory file was not found.", "sourcePath", ex.HResult)]);
        }
        catch (DirectoryNotFoundException ex)
        {
            return new(false, sourcePath, null,
                [new("DirectoryNotFound", "The selected directory was not found.", "sourcePath", ex.HResult)]);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            return new(false, sourcePath, null,
                [new("FileReadFailed", "The inventory file could not be read.", "sourcePath", ex.HResult)]);
        }
        catch (Exception ex)
        {
            return new(false, sourcePath, null,
                [new("ImportFailed", "Failed to read inventory file.", "sourcePath", ex.HResult)]);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return ValidateAndParse(rawBytes, sourcePath, _limits, cancellationToken);
    }

    public static OfflineInventoryImportResult ValidateAndParse(
        string json,
        string? sourcePath = null,
        OfflineInventoryValidationLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        if (json is null)
        {
            return new(false, sourcePath, null,
                [new("EmptyInput", "Inventory JSON content is null.", "$")]);
        }

        byte[] utf8Bytes = Encoding.UTF8.GetBytes(json);
        return ValidateAndParse(utf8Bytes, sourcePath, limits, cancellationToken);
    }

    public static OfflineInventoryImportResult ValidateAndParse(
        ReadOnlySpan<byte> utf8Json,
        string? sourcePath = null,
        OfflineInventoryValidationLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var effectiveLimits = limits ?? OfflineInventoryValidationLimits.Default;

        if (utf8Json.IsEmpty)
        {
            return Fail(sourcePath, "MalformedJson", "Inventory file is empty.", "$");
        }

        if (utf8Json.Length > effectiveLimits.MaxFileSizeBytes)
        {
            return Fail(sourcePath, "OversizedInput",
                $"Inventory payload size ({utf8Json.Length} bytes) exceeds maximum allowed limit ({effectiveLimits.MaxFileSizeBytes} bytes).", "$");
        }

        JsonDocument jsonDocument;
        try
        {
            jsonDocument = JsonDocument.Parse(utf8Json.ToArray(), new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = effectiveLimits.MaxJsonDepth
            });
        }
        catch (JsonException)
        {
            return Fail(sourcePath, "MalformedJson", "Inventory file is not valid JSON or exceeds maximum nesting depth.", "$");
        }

        using (jsonDocument)
        {
            var root = jsonDocument.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Fail(sourcePath, "MalformedJson", "Root JSON value must be an object.", "$");
            }

            if (!ValidateObjectPropertyNames(root, "$", out var rootPropertyError))
            {
                return Fail(sourcePath, rootPropertyError!);
            }

            // 1. schemaVersion
            if (!root.TryGetProperty("schemaVersion", out var schemaVersionProp))
            {
                return Fail(sourcePath, "MissingRequiredField", "Required field 'schemaVersion' is missing.", "schemaVersion");
            }

            if (schemaVersionProp.ValueKind != JsonValueKind.Number || !schemaVersionProp.TryGetInt32(out int schemaVersion))
            {
                return Fail(sourcePath, "InvalidFieldType", "Field 'schemaVersion' must be an integer.", "schemaVersion");
            }

            if (schemaVersion != OfflineInventorySchema.CurrentVersion)
            {
                return Fail(sourcePath, "UnsupportedSchemaVersion",
                    $"Schema version '{schemaVersion}' is not supported. Supported version is {OfflineInventorySchema.CurrentVersion}.",
                    "schemaVersion");
            }

            // 2. exportedAtUtc
            if (!root.TryGetProperty("exportedAtUtc", out var exportedAtProp))
            {
                return Fail(sourcePath, "MissingRequiredField", "Required field 'exportedAtUtc' is missing.", "exportedAtUtc");
            }

            if (exportedAtProp.ValueKind != JsonValueKind.String)
            {
                return Fail(sourcePath, "InvalidFieldType", "Field 'exportedAtUtc' must be a string.", "exportedAtUtc");
            }

            string? rawExportedAt = exportedAtProp.GetString();
            if (!TryParseUtcTimestamp(rawExportedAt, out var exportedAtUtc))
            {
                return Fail(sourcePath, "InvalidDateTime", "Field 'exportedAtUtc' must be a valid ISO-8601 timestamp with timezone.", "exportedAtUtc");
            }

            // 3. producer
            if (!root.TryGetProperty("producer", out var producerProp))
            {
                return Fail(sourcePath, "MissingRequiredField", "Required field 'producer' is missing.", "producer");
            }

            if (producerProp.ValueKind != JsonValueKind.Object)
            {
                return Fail(sourcePath, "InvalidFieldType", "Field 'producer' must be an object.", "producer");
            }

            if (!ValidateObjectPropertyNames(producerProp, "producer", out var producerPropError))
            {
                return Fail(sourcePath, producerPropError!);
            }

            if (!TryReadRequiredString(producerProp, "name", "producer.name", effectiveLimits.MaxTargetFieldLength, out string? producerName, out var producerNameError))
            {
                return Fail(sourcePath, producerNameError!);
            }

            if (!producerProp.TryGetProperty("schemaVersion", out var producerSchemaProp))
            {
                return Fail(sourcePath, "MissingRequiredField", "Required field 'producer.schemaVersion' is missing.", "producer.schemaVersion");
            }

            if (producerSchemaProp.ValueKind != JsonValueKind.Number || !producerSchemaProp.TryGetInt32(out int producerSchemaVersion))
            {
                return Fail(sourcePath, "InvalidFieldType", "Field 'producer.schemaVersion' must be an integer.", "producer.schemaVersion");
            }

            if (producerSchemaVersion != schemaVersion)
            {
                return Fail(sourcePath, "UnsupportedSchemaVersion",
                    $"Producer schemaVersion '{producerSchemaVersion}' does not match document schemaVersion '{schemaVersion}'.",
                    "producer.schemaVersion");
            }

            // 4. target
            if (!root.TryGetProperty("target", out var targetProp))
            {
                return Fail(sourcePath, "MissingRequiredField", "Required field 'target' is missing.", "target");
            }

            if (targetProp.ValueKind != JsonValueKind.Object)
            {
                return Fail(sourcePath, "InvalidFieldType", "Field 'target' must be an object.", "target");
            }

            if (!ValidateObjectPropertyNames(targetProp, "target", out var targetPropError))
            {
                return Fail(sourcePath, targetPropError!);
            }

            if (!TryReadRequiredString(targetProp, "osFamily", "target.osFamily", effectiveLimits.MaxTargetFieldLength, out string? osFamily, out var osFamilyError))
            {
                return Fail(sourcePath, osFamilyError!);
            }

            if (!string.Equals(osFamily, OfflineInventorySchema.WindowsOsFamily, StringComparison.Ordinal))
            {
                return Fail(sourcePath, "UnsupportedOperatingSystem",
                    $"Target osFamily '{osFamily}' is not supported. Only 'Windows' is supported.",
                    "target.osFamily");
            }

            if (!TryReadRequiredString(targetProp, "osVersion", "target.osVersion", effectiveLimits.MaxTargetFieldLength, out string? osVersion, out var osVersionError))
            {
                return Fail(sourcePath, osVersionError!);
            }

            if (!TryReadRequiredString(targetProp, "architecture", "target.architecture", effectiveLimits.MaxTargetFieldLength, out string? architecture, out var archError))
            {
                return Fail(sourcePath, archError!);
            }

            if (!SupportedArchitectures.Contains(architecture!))
            {
                return Fail(sourcePath, "UnsupportedArchitecture",
                    $"Target architecture '{architecture}' is not supported.",
                    "target.architecture");
            }

            // 5. applications
            if (!root.TryGetProperty("applications", out var appsProp))
            {
                return Fail(sourcePath, "MissingRequiredField", "Required field 'applications' is missing.", "applications");
            }

            if (appsProp.ValueKind != JsonValueKind.Array)
            {
                return Fail(sourcePath, "InvalidFieldType", "Field 'applications' must be an array.", "applications");
            }

            int appCount = appsProp.GetArrayLength();
            if (appCount > effectiveLimits.MaxApplicationCount)
            {
                return Fail(sourcePath, "ExcessiveApplicationCount",
                    $"Inventory contains {appCount} application entries, exceeding the maximum allowed count of {effectiveLimits.MaxApplicationCount}.",
                    "applications");
            }

            var applications = new List<OfflineInventoryApplication>(appCount);
            var seenIdentities = new HashSet<ApplicationRegistrationIdentity>();
            int index = 0;

            foreach (var appElement in appsProp.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                string itemPath = $"applications[{index}]";

                if (appElement.ValueKind != JsonValueKind.Object)
                {
                    return Fail(sourcePath, "MalformedApplicationRecord",
                        $"Application entry at index {index} must be a JSON object.", itemPath);
                }

                if (!ValidateObjectPropertyNames(appElement, itemPath, out var appPropError))
                {
                    return Fail(sourcePath, appPropError!);
                }

                if (!TryParseApplication(appElement, index, effectiveLimits, out var parsedApp, out var appDiagnostic))
                {
                    return Fail(sourcePath, appDiagnostic!);
                }

                if (!seenIdentities.Add(parsedApp!.RegistrationIdentity))
                {
                    return Fail(sourcePath, "DuplicateRegistrationIdentity",
                        $"Duplicate application registration identity '{parsedApp.RegistrationIdentity.Source}:{parsedApp.RegistrationIdentity.Id}' at index {index}.",
                        $"{itemPath}.registrationIdentity");
                }

                applications.Add(parsedApp);
                index++;
            }

            var document = new OfflineInventoryDocument(
                schemaVersion,
                exportedAtUtc,
                new OfflineInventoryProducer(producerName!, producerSchemaVersion),
                new OfflineInventoryTarget(osFamily!, osVersion!, architecture!.ToLowerInvariant()),
                applications.ToArray());

            return new OfflineInventoryImportResult(true, sourcePath, document, []);
        }
    }

    public static IReadOnlyList<OfflineInventoryApplication> Query(
        IEnumerable<OfflineInventoryApplication> applications,
        string? search = null,
        InstallationScope? scope = null,
        ApplicationSort sort = ApplicationSort.Name,
        bool descending = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(applications);

        string term = search?.Trim() ?? "";
        var matches = new List<OfflineInventoryApplication>();
        foreach (var app in applications)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (scope.HasValue && app.Scope != scope.Value)
                continue;

            if (term.Length > 0 &&
                !Contains(app.DisplayName, term) &&
                !Contains(app.Publisher, term) &&
                !Contains(app.DisplayVersion, term) &&
                !Contains(app.VerifiedPackageId, term))
            {
                continue;
            }

            matches.Add(app);
        }

        Func<OfflineInventoryApplication, string?> key = sort switch
        {
            ApplicationSort.Publisher => app => app.Publisher,
            ApplicationSort.Version => app => app.DisplayVersion,
            _ => app => app.DisplayName
        };

        var ordered = descending
            ? matches.OrderByDescending(key, StringComparer.OrdinalIgnoreCase)
            : matches.OrderBy(key, StringComparer.OrdinalIgnoreCase);

        var result = ordered
            .ThenBy(app => app.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(app => app.RegistrationIdentity.Source, StringComparer.Ordinal)
            .ThenBy(app => app.RegistrationIdentity.Id, StringComparer.Ordinal)
            .ToArray();

        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    internal static string SanitizeIdentityId(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return id;

        string sanitized = id;
        try
        {
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(userProfile))
            {
                sanitized = ReplaceIgnoreCase(sanitized, userProfile, "%USERPROFILE%");
            }
        }
        catch
        {
            // Ignore environment lookup issues; regex sanitization below still applies.
        }

        sanitized = UserProfilePathRegex().Replace(sanitized, "%USERPROFILE%");
        return sanitized;
    }

    private static string ReplaceIgnoreCase(string input, string search, string replacement)
    {
        int index = input.IndexOf(search, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
            return input;

        var builder = new StringBuilder(input.Length);
        int current = 0;
        while (index >= 0)
        {
            builder.Append(input, current, index - current);
            builder.Append(replacement);
            current = index + search.Length;
            index = input.IndexOf(search, current, StringComparison.OrdinalIgnoreCase);
        }

        builder.Append(input, current, input.Length - current);
        return builder.ToString();
    }

    [GeneratedRegex(@"[A-Za-z]:(?:\\|/)(?:Users|Documents and Settings)(?:\\|/)[^\\/""\r\n\t\[\]]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UserProfilePathRegex();

    private static OfflineInventoryApplication MapApplication(
        InstalledApplication app,
        PackageCatalogCheckResult? catalogResult)
    {
        string sanitizedId = SanitizeIdentityId(app.Identity.Id);
        var identity = new ApplicationRegistrationIdentity(app.Identity.Source, sanitizedId);
        string? displayVersion = !string.IsNullOrWhiteSpace(app.DisplayVersion) ? app.DisplayVersion : null;
        string? publisher = !string.IsNullOrWhiteSpace(app.Publisher) ? app.Publisher : null;
        string? registryView = !string.IsNullOrWhiteSpace(app.Metadata.RegistryLocation?.View)
            ? app.Metadata.RegistryLocation!.View
            : null;

        var (identityStatus, verifiedPackageId, packageSource, updateStatus, availableVersion) =
            ResolveCatalogCorrelation(app.Identity, identity, catalogResult);

        return new OfflineInventoryApplication(
            identity,
            app.DisplayName,
            displayVersion,
            publisher,
            app.Scope,
            identity.Source,
            registryView,
            verifiedPackageId,
            packageSource,
            identityStatus,
            updateStatus,
            availableVersion);
    }

    private static (
        PackageIdentityStatus IdentityStatus,
        string? VerifiedPackageId,
        PackageSourceIdentity? PackageSource,
        PackageUpdateStatus UpdateStatus,
        string? AvailableVersion) ResolveCatalogCorrelation(
            ApplicationRegistrationIdentity originalIdentity,
            ApplicationRegistrationIdentity sanitizedIdentity,
            PackageCatalogCheckResult? catalogResult)
    {
        if (catalogResult is null)
        {
            return (PackageIdentityStatus.Unavailable, null, null, PackageUpdateStatus.Unavailable, null);
        }

        var matching = catalogResult.Packages
            .Where(p => p.RegistrationIdentity == originalIdentity || p.RegistrationIdentity == sanitizedIdentity)
            .ToArray();

        if (matching.Length == 1 &&
            matching[0].IdentityStatus == PackageIdentityStatus.Verified &&
            !string.IsNullOrWhiteSpace(matching[0].PackageId) &&
            matching[0].Source is not null)
        {
            var verified = matching[0];
            string? availableVersion = !string.IsNullOrWhiteSpace(verified.AvailableVersion) ? verified.AvailableVersion : null;
            return (
                PackageIdentityStatus.Verified,
                verified.PackageId,
                verified.Source,
                verified.UpdateStatus,
                availableVersion);
        }

        if (matching.Length > 1 || matching.Any(m => m.IdentityStatus == PackageIdentityStatus.Ambiguous))
        {
            return (PackageIdentityStatus.Ambiguous, null, null, PackageUpdateStatus.Unavailable, null);
        }

        if (matching.Any(m => m.IdentityStatus == PackageIdentityStatus.NotMatched))
        {
            return (PackageIdentityStatus.NotMatched, null, null, PackageUpdateStatus.Unavailable, null);
        }

        if (matching.Any(m => m.IdentityStatus == PackageIdentityStatus.Unavailable))
        {
            return (PackageIdentityStatus.Unavailable, null, null, PackageUpdateStatus.Unavailable, null);
        }

        return catalogResult.Availability == CatalogAvailability.Available
            ? (PackageIdentityStatus.NotMatched, null, null, PackageUpdateStatus.Unavailable, null)
            : (PackageIdentityStatus.Unavailable, null, null, PackageUpdateStatus.Unavailable, null);
    }

    private static OfflineInventoryDocument NormalizeForExport(
        OfflineInventoryDocument document,
        CancellationToken cancellationToken)
    {
        var normalizedApps = new List<OfflineInventoryApplication>(document.Applications.Count);
        var seen = new HashSet<ApplicationRegistrationIdentity>();

        foreach (var app in document.Applications)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string sanitizedId = SanitizeIdentityId(app.RegistrationIdentity.Id);
            var identity = new ApplicationRegistrationIdentity(app.RegistrationIdentity.Source, sanitizedId);
            if (!seen.Add(identity))
                continue;

            bool isVerified = app.IdentityStatus == PackageIdentityStatus.Verified &&
                              !string.IsNullOrWhiteSpace(app.VerifiedPackageId) &&
                              app.PackageSource is not null;

            var effectiveStatus = app.IdentityStatus == PackageIdentityStatus.Verified && !isVerified
                ? PackageIdentityStatus.Ambiguous
                : app.IdentityStatus;

            normalizedApps.Add(new OfflineInventoryApplication(
                identity,
                app.DisplayName,
                !string.IsNullOrWhiteSpace(app.DisplayVersion) ? app.DisplayVersion : null,
                !string.IsNullOrWhiteSpace(app.Publisher) ? app.Publisher : null,
                app.Scope,
                identity.Source,
                !string.IsNullOrWhiteSpace(app.RegistryView) ? app.RegistryView : null,
                isVerified ? app.VerifiedPackageId : null,
                isVerified ? app.PackageSource : null,
                effectiveStatus,
                isVerified ? app.UpdateStatus : PackageUpdateStatus.Unavailable,
                isVerified && !string.IsNullOrWhiteSpace(app.AvailableVersion) ? app.AvailableVersion : null));
        }

        return new OfflineInventoryDocument(
            document.SchemaVersion,
            document.ExportedAtUtc.ToUniversalTime(),
            document.Producer,
            document.Target,
            OrderDeterministically(normalizedApps, cancellationToken));
    }

    private static IReadOnlyList<OfflineInventoryApplication> OrderDeterministically(
        IEnumerable<OfflineInventoryApplication> applications,
        CancellationToken cancellationToken)
    {
        var ordered = applications
            .OrderBy(app => app.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(app => app.RegistrationIdentity.Source, StringComparer.Ordinal)
            .ThenBy(app => app.RegistrationIdentity.Id, StringComparer.Ordinal)
            .ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        return ordered;
    }

    private static bool TryParseApplication(
        JsonElement element,
        int index,
        OfflineInventoryValidationLimits limits,
        out OfflineInventoryApplication? application,
        out OfflineInventoryDiagnostic? error)
    {
        application = null;
        error = null;
        string itemPath = $"applications[{index}]";

        if (!element.TryGetProperty("registrationIdentity", out var identityProp))
        {
            error = new("MissingRequiredField", $"Required field '{itemPath}.registrationIdentity' is missing.", $"{itemPath}.registrationIdentity");
            return false;
        }

        if (identityProp.ValueKind != JsonValueKind.Object)
        {
            error = new("InvalidFieldType", $"Field '{itemPath}.registrationIdentity' must be an object.", $"{itemPath}.registrationIdentity");
            return false;
        }

        if (!ValidateObjectPropertyNames(identityProp, $"{itemPath}.registrationIdentity", out error))
        {
            return false;
        }

        if (!TryReadRequiredString(identityProp, "source", $"{itemPath}.registrationIdentity.source", limits.MaxIdentitySourceLength, out string? idSource, out error) ||
            !TryReadRequiredString(identityProp, "id", $"{itemPath}.registrationIdentity.id", limits.MaxIdentityIdLength, out string? idValue, out error))
        {
            return false;
        }

        if (!TryReadRequiredString(element, "displayName", $"{itemPath}.displayName", limits.MaxDisplayNameLength, out string? displayName, out error))
        {
            return false;
        }

        if (!TryReadOptionalString(element, "displayVersion", $"{itemPath}.displayVersion", limits.MaxVersionLength, preserveRawWhitespace: true, out string? displayVersion, out error) ||
            !TryReadOptionalString(element, "publisher", $"{itemPath}.publisher", limits.MaxPublisherLength, preserveRawWhitespace: false, out string? publisher, out error))
        {
            return false;
        }

        if (!TryReadRequiredString(element, "scope", $"{itemPath}.scope", 32, out string? scopeText, out error))
        {
            return false;
        }

        if (!Enum.TryParse<InstallationScope>(scopeText, ignoreCase: false, out var scope) ||
            !Enum.IsDefined(scope))
        {
            error = new("InvalidFieldValue", $"Field '{itemPath}.scope' has unsupported value '{scopeText}'.", $"{itemPath}.scope");
            return false;
        }

        if (!TryReadOptionalString(element, "registrationSource", $"{itemPath}.registrationSource", limits.MaxIdentitySourceLength, preserveRawWhitespace: false, out string? registrationSource, out error))
        {
            return false;
        }

        if (registrationSource is not null && !string.Equals(registrationSource, idSource, StringComparison.Ordinal))
        {
            error = new("MalformedApplicationRecord",
                $"Field '{itemPath}.registrationSource' does not match 'registrationIdentity.source'.",
                $"{itemPath}.registrationSource");
            return false;
        }

        string effectiveRegistrationSource = registrationSource ?? idSource!;

        if (!TryReadOptionalString(element, "registryView", $"{itemPath}.registryView", limits.MaxRegistryViewLength, preserveRawWhitespace: false, out string? registryView, out error))
        {
            return false;
        }

        if (registryView is not null &&
            string.Equals(idSource, "Windows.UninstallRegistry", StringComparison.Ordinal) &&
            !SupportedRegistryViews.Contains(registryView))
        {
            error = new("InvalidFieldValue",
                $"Field '{itemPath}.registryView' has unsupported value '{registryView}'.",
                $"{itemPath}.registryView");
            return false;
        }

        if (!TryReadOptionalString(element, "identityStatus", $"{itemPath}.identityStatus", 32, preserveRawWhitespace: false, out string? identityStatusText, out error))
        {
            return false;
        }

        PackageIdentityStatus identityStatus = PackageIdentityStatus.Unavailable;
        if (identityStatusText is not null &&
            (!Enum.TryParse(identityStatusText, ignoreCase: false, out identityStatus) || !Enum.IsDefined(identityStatus)))
        {
            error = new("InvalidFieldValue",
                $"Field '{itemPath}.identityStatus' has unsupported value '{identityStatusText}'.",
                $"{itemPath}.identityStatus");
            return false;
        }

        if (!TryReadOptionalString(element, "verifiedPackageId", $"{itemPath}.verifiedPackageId", limits.MaxPackageIdLength, preserveRawWhitespace: false, out string? verifiedPackageId, out error))
        {
            return false;
        }

        PackageSourceIdentity? packageSource = null;
        if (element.TryGetProperty("packageSource", out var packageSourceProp) &&
            packageSourceProp.ValueKind != JsonValueKind.Null)
        {
            if (packageSourceProp.ValueKind != JsonValueKind.Object)
            {
                error = new("InvalidFieldType", $"Field '{itemPath}.packageSource' must be an object or null.", $"{itemPath}.packageSource");
                return false;
            }

            if (!ValidateObjectPropertyNames(packageSourceProp, $"{itemPath}.packageSource", out error))
            {
                return false;
            }

            if (!TryReadRequiredString(packageSourceProp, "id", $"{itemPath}.packageSource.id", limits.MaxSourceFieldLength, out string? sourceId, out error) ||
                !TryReadRequiredString(packageSourceProp, "name", $"{itemPath}.packageSource.name", limits.MaxSourceFieldLength, out string? sourceName, out error) ||
                !TryReadRequiredString(packageSourceProp, "type", $"{itemPath}.packageSource.type", limits.MaxSourceFieldLength, out string? sourceType, out error))
            {
                return false;
            }

            packageSource = new PackageSourceIdentity(sourceId!, sourceName!, sourceType!);
        }

        if (!TryReadOptionalString(element, "updateStatus", $"{itemPath}.updateStatus", 32, preserveRawWhitespace: false, out string? updateStatusText, out error))
        {
            return false;
        }

        PackageUpdateStatus updateStatus = PackageUpdateStatus.Unavailable;
        if (updateStatusText is not null &&
            (!Enum.TryParse(updateStatusText, ignoreCase: false, out updateStatus) || !Enum.IsDefined(updateStatus)))
        {
            error = new("InvalidFieldValue",
                $"Field '{itemPath}.updateStatus' has unsupported value '{updateStatusText}'.",
                $"{itemPath}.updateStatus");
            return false;
        }

        if (!TryReadOptionalString(element, "availableVersion", $"{itemPath}.availableVersion", limits.MaxVersionLength, preserveRawWhitespace: true, out string? availableVersion, out error))
        {
            return false;
        }

        if (identityStatus == PackageIdentityStatus.Verified)
        {
            if (string.IsNullOrWhiteSpace(verifiedPackageId) || packageSource is null)
            {
                error = new("MalformedApplicationRecord",
                    $"Application entry at index {index} has 'Verified' identityStatus but is missing verifiedPackageId or packageSource.",
                    itemPath);
                return false;
            }
        }
        else
        {
            if (verifiedPackageId is not null ||
                packageSource is not null ||
                updateStatus != PackageUpdateStatus.Unavailable ||
                availableVersion is not null)
            {
                error = new("MalformedApplicationRecord",
                    $"Application entry at index {index} has '{identityStatus}' identityStatus and must not declare verified package, source, or update metadata.",
                    itemPath);
                return false;
            }
        }

        application = new OfflineInventoryApplication(
            new ApplicationRegistrationIdentity(idSource!, idValue!),
            displayName!,
            displayVersion,
            publisher,
            scope,
            effectiveRegistrationSource,
            registryView,
            verifiedPackageId,
            packageSource,
            identityStatus,
            updateStatus,
            availableVersion);
        return true;
    }

    private static bool ValidateObjectPropertyNames(
        JsonElement obj,
        string objectPath,
        out OfflineInventoryDiagnostic? error)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(prop.Name) || prop.Name.Length > 128 || prop.Name.Contains('\0'))
            {
                error = new("MalformedJson", $"Object '{objectPath}' contains an invalid property name.", objectPath);
                return false;
            }
        }

        error = null;
        return true;
    }

    private static bool TryReadRequiredString(
        JsonElement parent,
        string propertyName,
        string fieldPath,
        int maxLength,
        out string? value,
        out OfflineInventoryDiagnostic? error)
    {
        value = null;
        error = null;

        if (!parent.TryGetProperty(propertyName, out var prop))
        {
            error = new("MissingRequiredField", $"Required field '{fieldPath}' is missing.", fieldPath);
            return false;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            error = new("InvalidFieldType", $"Field '{fieldPath}' must be a string.", fieldPath);
            return false;
        }

        string? raw = prop.GetString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = new("InvalidFieldValue", $"Field '{fieldPath}' must not be empty or whitespace.", fieldPath);
            return false;
        }

        if (raw.Length > maxLength)
        {
            error = new("StringLengthExceeded", $"Field '{fieldPath}' exceeds maximum length of {maxLength} characters.", fieldPath);
            return false;
        }

        if (raw.Contains('\0'))
        {
            error = new("InvalidFieldValue", $"Field '{fieldPath}' contains an invalid null character.", fieldPath);
            return false;
        }

        value = raw;
        return true;
    }

    private static bool TryReadOptionalString(
        JsonElement parent,
        string propertyName,
        string fieldPath,
        int maxLength,
        bool preserveRawWhitespace,
        out string? value,
        out OfflineInventoryDiagnostic? error)
    {
        value = null;
        error = null;

        if (!parent.TryGetProperty(propertyName, out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            error = new("InvalidFieldType", $"Field '{fieldPath}' must be a string or null.", fieldPath);
            return false;
        }

        string? raw = prop.GetString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        if (raw.Length > maxLength)
        {
            error = new("StringLengthExceeded", $"Field '{fieldPath}' exceeds maximum length of {maxLength} characters.", fieldPath);
            return false;
        }

        if (raw.Contains('\0'))
        {
            error = new("InvalidFieldValue", $"Field '{fieldPath}' contains an invalid null character.", fieldPath);
            return false;
        }

        value = preserveRawWhitespace ? raw : raw.Trim();
        return true;
    }

    private static bool TryParseUtcTimestamp(string? raw, out DateTimeOffset timestamp)
    {
        timestamp = default;
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 64 || raw.Contains('\0'))
            return false;

        int tIndex = raw.IndexOf('T', StringComparison.OrdinalIgnoreCase);
        if (tIndex < 0)
            return false;

        ReadOnlySpan<char> timePart = raw.AsSpan(tIndex + 1);
        bool hasExplicitOffset = timePart.EndsWith("Z", StringComparison.OrdinalIgnoreCase) ||
                                 timePart.Contains('+') ||
                                 timePart.Contains('-');
        if (!hasExplicitOffset)
            return false;

        if (!DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
            return false;

        timestamp = parsed.ToUniversalTime();
        return true;
    }

    private static void WriteNullableString(Utf8JsonWriter writer, string propertyName, string? value)
    {
        if (value is not null)
            writer.WriteString(propertyName, value);
        else
            writer.WriteNull(propertyName);
    }

    private static OfflineInventoryImportResult Fail(string? sourcePath, string code, string message, string? field = null) =>
        new(false, sourcePath, null, [new(code, message, field)]);

    private static OfflineInventoryImportResult Fail(string? sourcePath, OfflineInventoryDiagnostic diagnostic) =>
        new(false, sourcePath, null, [diagnostic]);

    private static OfflineInventoryDiagnostic MapWriteException(Exception ex) =>
        ex switch
        {
            IOException ioEx when ioEx.HResult == ErrorFileExistsHResult =>
                new("FileAlreadyExists", "The destination inventory file already exists and silent overwrite is disabled.", "destinationPath", ioEx.HResult),
            DirectoryNotFoundException dirEx =>
                new("DirectoryNotFound", "The destination directory does not exist.", "destinationPath", dirEx.HResult),
            UnauthorizedAccessException or SecurityException =>
                new("AccessDenied", "Access to the destination path was denied.", "destinationPath", ex.HResult),
            IOException ioEx =>
                new("FileWriteFailed", "Failed to write the inventory file to disk.", "destinationPath", ioEx.HResult),
            _ => new("ExportFailed", "Failed to export application inventory.", "destinationPath", ex.HResult)
        };

    private static bool Contains(string? value, string term) =>
        value?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
}
