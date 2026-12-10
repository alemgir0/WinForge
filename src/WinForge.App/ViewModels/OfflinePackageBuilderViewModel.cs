using System.Globalization;
using System.IO;
using Microsoft.Win32;
using WinForge.App.Presentation;
using WinForge.Core.Apps;
using WinForge.Modules.Apps;
using WinForge.Platform.Windows.Apps;

namespace WinForge.App.ViewModels;

public sealed class SelectableOfflinePackageItem : ObservableObject
{
    private readonly Action _onSelectionChanged;
    private bool _isSelected = true;
    private PackageIdentityStatus _observedInstalledIdentityStatus = PackageIdentityStatus.Unavailable;
    private string? _observedInstalledVersion;
    private string? _observedInstalledRegistrationId;
    private string? _pinnedVersion;
    private string? _sourceName;
    private string? _targetArchitectureText;
    private string? _resolvedArchitectureText;
    private string? _installerType;
    private long? _estimatedSizeBytes;
    private string _estimatedSizeText = "Unknown";
    private string _dependenciesText = "—";
    private PackageResolutionStatus? _resolutionStatus;
    private PackageDownloadStatus _downloadStatus = PackageDownloadStatus.NotStarted;
    private ChecksumVerificationStatus? _checksumStatus;
    private OfflineReadinessStatus? _offlineReadinessStatus;
    private string _warningsAndErrors = "";

    public SelectableOfflinePackageItem(string packageId, string displayName, Action onSelectionChanged)
    {
        PackageId = packageId ?? throw new ArgumentNullException(nameof(packageId));
        DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
        _onSelectionChanged = onSelectionChanged ?? throw new ArgumentNullException(nameof(onSelectionChanged));
    }

    public string PackageId { get; }
    public string DisplayName { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetField(ref _isSelected, value))
                _onSelectionChanged();
        }
    }

    public PackageIdentityStatus ObservedInstalledIdentityStatus
    {
        get => _observedInstalledIdentityStatus;
        internal set => SetField(ref _observedInstalledIdentityStatus, value);
    }

    public string? ObservedInstalledVersion
    {
        get => _observedInstalledVersion;
        internal set => SetField(ref _observedInstalledVersion, value);
    }

    public string? ObservedInstalledRegistrationId
    {
        get => _observedInstalledRegistrationId;
        internal set => SetField(ref _observedInstalledRegistrationId, value);
    }

    public string? PinnedVersion
    {
        get => _pinnedVersion;
        private set => SetField(ref _pinnedVersion, value);
    }

    public string? SourceName
    {
        get => _sourceName;
        private set => SetField(ref _sourceName, value);
    }

    public string? TargetArchitectureText
    {
        get => _targetArchitectureText;
        private set => SetField(ref _targetArchitectureText, value);
    }

    public string? ResolvedArchitectureText
    {
        get => _resolvedArchitectureText;
        private set => SetField(ref _resolvedArchitectureText, value);
    }

    public string? InstallerType
    {
        get => _installerType;
        private set => SetField(ref _installerType, value);
    }

    public long? EstimatedSizeBytes
    {
        get => _estimatedSizeBytes;
        private set => SetField(ref _estimatedSizeBytes, value);
    }

    public string EstimatedSizeText
    {
        get => _estimatedSizeText;
        private set => SetField(ref _estimatedSizeText, value);
    }

    public string DependenciesText
    {
        get => _dependenciesText;
        private set => SetField(ref _dependenciesText, value);
    }

    public PackageResolutionStatus? ResolutionStatus
    {
        get => _resolutionStatus;
        private set => SetField(ref _resolutionStatus, value);
    }

    public PackageDownloadStatus DownloadStatus
    {
        get => _downloadStatus;
        internal set => SetField(ref _downloadStatus, value);
    }

    public ChecksumVerificationStatus? ChecksumStatus
    {
        get => _checksumStatus;
        private set => SetField(ref _checksumStatus, value);
    }

    public OfflineReadinessStatus? OfflineReadinessStatus
    {
        get => _offlineReadinessStatus;
        private set => SetField(ref _offlineReadinessStatus, value);
    }

    public string WarningsAndErrors
    {
        get => _warningsAndErrors;
        private set => SetField(ref _warningsAndErrors, value);
    }

    internal void ResetAnalysis()
    {
        PinnedVersion = null;
        SourceName = null;
        TargetArchitectureText = null;
        ResolvedArchitectureText = null;
        InstallerType = null;
        EstimatedSizeBytes = null;
        EstimatedSizeText = "Unknown";
        DependenciesText = "—";
        ResolutionStatus = null;
        DownloadStatus = PackageDownloadStatus.NotStarted;
        ChecksumStatus = null;
        OfflineReadinessStatus = null;
        WarningsAndErrors = "";
    }

    internal void ApplyPlanItem(OfflinePackagePlanItem plan)
    {
        ObservedInstalledIdentityStatus = plan.InstalledIdentityStatus;
        ObservedInstalledVersion = plan.InstalledVersion;
        ObservedInstalledRegistrationId = plan.InstalledRegistrationIdentity?.Id;
        PinnedVersion = plan.PinnedVersion;
        SourceName = plan.Source?.Name;
        TargetArchitectureText = OfflinePackageBuilderService.FormatArchitecture(plan.TargetArchitecture);
        ResolvedArchitectureText = plan.ResolvedArchitecture.HasValue
            ? OfflinePackageBuilderService.FormatArchitecture(plan.ResolvedArchitecture.Value)
            : null;
        InstallerType = plan.InstallerType;
        EstimatedSizeBytes = plan.EstimatedSizeBytes;
        EstimatedSizeText = FormatBytes(plan.EstimatedSizeBytes);
        DependenciesText = FormatDependencies(plan.Dependencies);
        ResolutionStatus = plan.ResolutionStatus;
        OfflineReadinessStatus = plan.ReadinessStatus;
        ChecksumStatus = plan.ExpectedSha256 is not null
            ? ChecksumVerificationStatus.VerificationUnavailable
            : null;
        DownloadStatus = plan.ResolutionStatus is PackageResolutionStatus.ReadyToDownload or PackageResolutionStatus.ReadyWithLimitations
            ? PackageDownloadStatus.Queued
            : PackageDownloadStatus.NotStarted;
        WarningsAndErrors = string.Join(" | ", plan.Limitations.Select(l => l.Message));
    }

    internal void ApplyBuildStatus(OfflinePackageItemBuildStatus status)
    {
        DownloadStatus = status.DownloadStatus;
        ChecksumStatus = status.ChecksumStatus;
        OfflineReadinessStatus = status.ReadinessStatus;
        DependenciesText = FormatDependencies(status.Dependencies);

        long totalBytes = status.Files.Sum(f => f.FileSizeBytes);
        if (totalBytes > 0)
        {
            EstimatedSizeBytes = totalBytes;
            EstimatedSizeText = FormatBytes(totalBytes);
        }

        var messages = new List<string>();
        if (!string.IsNullOrWhiteSpace(status.ErrorMessage))
            messages.Add($"[{status.ErrorCode ?? "Error"}] {status.ErrorMessage}");
        messages.AddRange(status.Limitations.Select(l => l.Message));
        WarningsAndErrors = string.Join(" | ", messages.Distinct(StringComparer.Ordinal));
    }

    private static string FormatBytes(long? bytes)
    {
        if (!bytes.HasValue || bytes.Value <= 0)
            return "Unknown";

        double mb = bytes.Value / (1024d * 1024d);
        return mb >= 1.0
            ? string.Create(CultureInfo.InvariantCulture, $"{mb:F1} MB")
            : string.Create(CultureInfo.InvariantCulture, $"{bytes.Value / 1024d:F1} KB");
    }

    private static string FormatDependencies(IReadOnlyList<PackageDependencyRecord> dependencies)
    {
        if (dependencies.Count == 0)
            return "None declared";

        return string.Join(", ", dependencies.Select(d =>
            $"{d.Kind}:{d.Id}{(d.IsIncludedInPackage ? " (bundled)" : " (not bundled)")}"));
    }
}

public sealed class OfflinePackageBuilderViewModel : ObservableObject
{
    private readonly OfflinePackageBuilderService _service;
    private readonly OfflinePackageVerificationService _verificationService;
    private readonly OfflineDeploymentPlanningService _deploymentPlanningService;
    private readonly Func<PackageCatalogCheckResult?> _getObservedCatalogCorrelation;
    private readonly Func<OfflinePackageOutputFormat, string?> _selectDestinationPath;
    private readonly Func<bool, string?> _selectVerificationPackagePath;
    private CancellationTokenSource? _cancellation;
    private PackageArchitecture _selectedArchitecture = PackageArchitecture.X64;
    private string _targetOsVersion = "10.0.19045.0";
    private OfflinePackageOutputFormat _selectedOutputFormat = OfflinePackageOutputFormat.Directory;
    private string _destinationPath = "";
    private string _packageFolderName = OfflineDeploymentPackageSchema.DefaultPackageFolderName;
    private string? _optionalWinForgeExecutablePath;
    private bool _isAnalyzing;
    private bool _isBuilding;
    private bool _isVerifying;
    private bool _isSigning;
    private bool _isPlanningDryRun;
    private OfflinePackageAnalysisResult? _currentAnalysis;
    private OfflinePackageBuildResult? _lastBuildResult;
    private OfflinePackageVerificationResult? _lastVerificationResult;
    private OfflinePackageSigningResult? _lastSigningResult;
    private OfflineDeploymentDryRunPlan? _dryRunPlan;
    private IReadOnlyList<SigningKeyIdentity> _availableSigningKeys = [];
    private SigningKeyIdentity? _selectedSigningKey;
    private const string DefaultVerificationGuidance =
        "Select a prepared package folder or .zip archive to verify manifest signature, trusted signer policy, and file SHA-256 integrity offline.";
    private const string DefaultDryRunGuidance =
        "Run Dry-Run Preflight to inspect approved recipes and security blockers. Installer execution remains permanently disabled.";

    private string _verificationPackagePath = "";
    private string _verificationStatusMessage = DefaultVerificationGuidance;
    private string? _verificationErrorMessage;
    private string _dryRunStatusMessage = DefaultDryRunGuidance;
    private string? _dryRunErrorMessage;
    private string _statusMessage = "Select catalog packages, target architecture, output format, and destination path, then run Analyze Package Plan.";
    private string? _errorMessage;
    private string? _completedOutputPath;
    private string? _completionNotice;
    private string? _trustStatusNotice;
    private int _completedPackageCount;
    private int _totalPlannedPackageCount;

    public OfflinePackageBuilderViewModel(
        OfflinePackageBuilderService service,
        Func<PackageCatalogCheckResult?>? getObservedCatalogCorrelation = null,
        Func<OfflinePackageOutputFormat, string?>? selectDestinationPath = null,
        OfflinePackageVerificationService? verificationService = null,
        Func<bool, string?>? selectVerificationPackagePath = null,
        OfflineDeploymentPlanningService? deploymentPlanningService = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _verificationService = verificationService ?? new OfflinePackageVerificationService(
            new WindowsTrustedSignerPolicyProvider(),
            new WindowsPackageSigner(),
            new WindowsAuthenticodeInspector(),
            verifiedFileSystem: new WindowsVerifiedPackageFileSystem());
        ITrustedSignerPolicySecurityInspector policySecurityInspector =
            _verificationService.TrustedSignerPolicyProvider as ITrustedSignerPolicySecurityInspector
            ?? new FailClosedUnconfiguredPolicySecurityInspector();
        _deploymentPlanningService = deploymentPlanningService ?? new OfflineDeploymentPlanningService(
            new OfflineDeploymentSecurityPreflight(_verificationService, policySecurityInspector),
            new ApprovedInstallerRecipeRegistry());
        _getObservedCatalogCorrelation = getObservedCatalogCorrelation ?? (() => null);
        _selectDestinationPath = selectDestinationPath ?? PromptDestinationPath;
        _selectVerificationPackagePath = selectVerificationPackagePath ?? PromptVerificationPackagePath;

        Packages = CuratedOfflinePackages.Candidates
            .Select(c => new SelectableOfflinePackageItem(c.PackageId, c.DisplayName, OnInputsChanged))
            .ToArray();

        AnalyzeCommand = new AsyncRelayCommand(() => AnalyzeAsync(), () => CanAnalyze);
        BuildPackageCommand = new AsyncRelayCommand(() => BuildPackageAsync(), () => CanBuildPackage);
        RetryFailedCommand = new AsyncRelayCommand(() => RetryFailedPackagesAsync(), () => CanRetryFailed);
        CancelCommand = new RelayCommand(_ => Cancel(), _ => IsBusy);
        BrowseDestinationCommand = new RelayCommand(_ => BrowseDestination(), _ => !IsBusy);
        SelectAllCommand = new RelayCommand(_ => SetAllSelections(true), _ => !IsBusy);
        ClearSelectionCommand = new RelayCommand(_ => SetAllSelections(false), _ => !IsBusy);

        VerifyPackageCommand = new AsyncRelayCommand(() => VerifyPackageAsync(), () => CanVerifyPackage);
        SignPackageCommand = new AsyncRelayCommand(() => SignPreparedPackageAsync(), () => CanSignPackage);
        RefreshSigningKeysCommand = new AsyncRelayCommand(() => RefreshSigningKeysAsync(), () => !IsBusy);
        BrowseVerifyFolderCommand = new RelayCommand(_ => BrowseVerificationPackage(isZip: false), _ => !IsBusy);
        BrowseVerifyZipCommand = new RelayCommand(_ => BrowseVerificationPackage(isZip: true), _ => !IsBusy);
        PlanOfflineDeploymentCommand = new AsyncRelayCommand(() => PlanOfflineDeploymentDryRunAsync(), () => CanPlanDryRun);
        ExecuteOfflineDeploymentCommand = new RelayCommand(_ => { }, _ => false);
    }

    public IReadOnlyList<SelectableOfflinePackageItem> Packages { get; }
    public IReadOnlyList<PackageArchitecture> ArchitectureOptions { get; } =
        [PackageArchitecture.X64, PackageArchitecture.X86, PackageArchitecture.Arm64];
    public IReadOnlyList<OfflinePackageOutputFormat> OutputFormatOptions { get; } =
        [OfflinePackageOutputFormat.Directory, OfflinePackageOutputFormat.UsbDirectory, OfflinePackageOutputFormat.ZipArchive];

    public AsyncRelayCommand AnalyzeCommand { get; }
    public AsyncRelayCommand BuildPackageCommand { get; }
    public AsyncRelayCommand RetryFailedCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand BrowseDestinationCommand { get; }
    public RelayCommand SelectAllCommand { get; }
    public RelayCommand ClearSelectionCommand { get; }

    public AsyncRelayCommand VerifyPackageCommand { get; }
    public AsyncRelayCommand SignPackageCommand { get; }
    public AsyncRelayCommand RefreshSigningKeysCommand { get; }
    public RelayCommand BrowseVerifyFolderCommand { get; }
    public RelayCommand BrowseVerifyZipCommand { get; }
    public AsyncRelayCommand PlanOfflineDeploymentCommand { get; }
    public RelayCommand ExecuteOfflineDeploymentCommand { get; }

    public PackageArchitecture SelectedArchitecture
    {
        get => _selectedArchitecture;
        set
        {
            if (SetField(ref _selectedArchitecture, value))
                OnInputsChanged();
        }
    }

    public string TargetOsVersion
    {
        get => _targetOsVersion;
        set
        {
            if (SetField(ref _targetOsVersion, value))
                OnInputsChanged();
        }
    }

    public OfflinePackageOutputFormat SelectedOutputFormat
    {
        get => _selectedOutputFormat;
        set
        {
            if (SetField(ref _selectedOutputFormat, value))
                OnInputsChanged();
        }
    }

    public string DestinationPath
    {
        get => _destinationPath;
        set
        {
            if (SetField(ref _destinationPath, value))
                OnInputsChanged();
        }
    }

    public string PackageFolderName
    {
        get => _packageFolderName;
        set => SetField(ref _packageFolderName, value);
    }

    public string? OptionalWinForgeExecutablePath
    {
        get => _optionalWinForgeExecutablePath;
        set => SetField(ref _optionalWinForgeExecutablePath, value);
    }

    public bool IsAnalyzing { get => _isAnalyzing; private set => SetField(ref _isAnalyzing, value); }
    public bool IsBuilding { get => _isBuilding; private set => SetField(ref _isBuilding, value); }
    public bool IsVerifying { get => _isVerifying; private set => SetField(ref _isVerifying, value); }
    public bool IsSigning { get => _isSigning; private set => SetField(ref _isSigning, value); }
    public bool IsPlanningDryRun { get => _isPlanningDryRun; private set => SetField(ref _isPlanningDryRun, value); }
    public bool IsBusy => IsAnalyzing || IsBuilding || IsVerifying || IsSigning || IsPlanningDryRun;

    public OfflinePackageAnalysisResult? CurrentAnalysis { get => _currentAnalysis; private set => SetField(ref _currentAnalysis, value); }
    public OfflinePackageBuildResult? LastBuildResult { get => _lastBuildResult; private set => SetField(ref _lastBuildResult, value); }
    public OfflinePackageVerificationResult? LastVerificationResult { get => _lastVerificationResult; private set => SetField(ref _lastVerificationResult, value); }
    public OfflinePackageSigningResult? LastSigningResult { get => _lastSigningResult; private set => SetField(ref _lastSigningResult, value); }
    public OfflineDeploymentDryRunPlan? DryRunPlan { get => _dryRunPlan; private set => SetField(ref _dryRunPlan, value); }
    public IReadOnlyList<OfflineDeploymentDryRunItem> DryRunItems => DryRunPlan?.Items ?? [];
    public bool IsDeploymentExecutionEnabled => false;
    public bool CanApplyDeployment => false;
    public string DeploymentGateNotice =>
        "Deployment execution is DISABLED (fail-closed). Dry-run preflight & recipe inspection only; no installer can be launched.";
    public string DryRunStatusMessage { get => _dryRunStatusMessage; private set => SetField(ref _dryRunStatusMessage, value); }
    public string? DryRunErrorMessage { get => _dryRunErrorMessage; private set => SetField(ref _dryRunErrorMessage, value); }
    public bool HasDryRunPlan => DryRunPlan is not null;
    public bool HasDryRunError => !string.IsNullOrWhiteSpace(DryRunErrorMessage);

    public string VerificationPackagePath
    {
        get => _verificationPackagePath;
        set
        {
            if (SetField(ref _verificationPackagePath, value))
            {
                ClearVerificationState();
                ClearDryRunState();
                NotifyState();
            }
        }
    }

    public IReadOnlyList<SigningKeyIdentity> AvailableSigningKeys
    {
        get => _availableSigningKeys;
        private set
        {
            if (SetField(ref _availableSigningKeys, value))
                NotifyState();
        }
    }

    public SigningKeyIdentity? SelectedSigningKey
    {
        get => _selectedSigningKey;
        set
        {
            if (SetField(ref _selectedSigningKey, value))
                NotifyState();
        }
    }

    public bool CanAnalyze => !IsBusy && Packages.Any(p => p.IsSelected) && !string.IsNullOrWhiteSpace(DestinationPath);
    public bool CanBuildPackage => !IsBusy && CurrentAnalysis is { CanProceedToDownload: true };
    public bool HasFailedPackages => !IsBusy && LastBuildResult is { IsSuccess: false } &&
        Packages.Any(p => p.IsSelected && p.DownloadStatus is PackageDownloadStatus.Failed or PackageDownloadStatus.TimedOut);
    public bool CanRetryFailed => HasFailedPackages && CurrentAnalysis is { CanProceedToDownload: true };

    public bool CanVerifyPackage => !IsBusy && !string.IsNullOrWhiteSpace(VerificationPackagePath);
    public bool CanPlanDryRun => !IsBusy && !string.IsNullOrWhiteSpace(VerificationPackagePath);
    public bool CanSignPackage => !IsBusy && !string.IsNullOrWhiteSpace(VerificationPackagePath) && SelectedSigningKey is not null;
    public bool HasVerificationResult => LastVerificationResult is not null;
    public bool HasVerificationError => !string.IsNullOrWhiteSpace(VerificationErrorMessage);

    public string VerificationStatusMessage { get => _verificationStatusMessage; private set => SetField(ref _verificationStatusMessage, value); }
    public string? VerificationErrorMessage { get => _verificationErrorMessage; private set => SetField(ref _verificationErrorMessage, value); }

    public string VerifiedPackageName => LastVerificationResult?.PackageName ?? "—";
    public string VerifiedPackageCreatedAtText => LastVerificationResult?.PackageCreatedAtUtc.HasValue == true
        ? $"{LastVerificationResult.PackageCreatedAtUtc.Value.ToUniversalTime():yyyy-MM-dd HH:mm:ss} UTC"
        : "—";
    public string VerifiedPackageSchema => LastVerificationResult?.PackageSchema ?? "—";
    public string VerifiedSignerIdentityText => LastVerificationResult is null
        ? "—"
        : string.IsNullOrWhiteSpace(LastVerificationResult.SignerKeyId)
            ? "Unsigned (no package.sig)"
            : $"{LastVerificationResult.SignerDisplayName ?? "Unknown"} ({LastVerificationResult.SignerKeyId})";
    public string VerifiedSignatureStatusText => LastVerificationResult?.SignatureStatus.ToString() ?? "—";
    public string VerifiedFileIntegrityStatusText => LastVerificationResult?.IntegrityStatus.ToString() ?? "—";
    public string VerifiedUpstreamProvenanceText => LastVerificationResult?.UpstreamProvenanceSummary.ToString() ?? "—";
    public string VerifiedOverallStatusText => LastVerificationResult?.OverallStatus.ToString() ?? "—";
    public int VerifiedInstallerCount => LastVerificationResult?.InstallerCount ?? 0;
    public int VerifiedDependencyCount => LastVerificationResult?.DependencyCount ?? 0;
    public IReadOnlyList<VerifiedPackageFileEntry> VerifiedFileResults => LastVerificationResult?.FileResults ?? [];
    public string VerifiedLimitationsText => LastVerificationResult is null || LastVerificationResult.PackageLimitations.Count == 0
        ? "None"
        : string.Join(" | ", LastVerificationResult.PackageLimitations.Select(l => $"{l.Kind}: {l.Message}"));
    public string VerificationDiagnosticsText => LastVerificationResult is null || LastVerificationResult.Diagnostics.Count == 0
        ? "No verification diagnostics."
        : string.Join(Environment.NewLine, LastVerificationResult.Diagnostics.Select(d =>
            $"[{d.Code}] {d.Message}{(d.Field is not null ? $" ({d.Field})" : "")}"));
    public string VerificationOnlyNotice => OfflinePackageSignatureSchema.VerificationOnlyNotice;

    public string StatusMessage { get => _statusMessage; private set => SetField(ref _statusMessage, value); }
    public string? ErrorMessage { get => _errorMessage; private set => SetField(ref _errorMessage, value); }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public string? CompletedOutputPath { get => _completedOutputPath; private set => SetField(ref _completedOutputPath, value); }
    public bool HasCompletedOutput => !string.IsNullOrWhiteSpace(CompletedOutputPath);
    public string? CompletionNotice { get => _completionNotice; private set => SetField(ref _completionNotice, value); }
    public string? TrustStatusNotice { get => _trustStatusNotice; private set => SetField(ref _trustStatusNotice, value); }
    public int CompletedPackageCount { get => _completedPackageCount; private set => SetField(ref _completedPackageCount, value); }
    public int TotalPlannedPackageCount { get => _totalPlannedPackageCount; private set => SetField(ref _totalPlannedPackageCount, value); }

    public string PlanSummary
    {
        get
        {
            if (CurrentAnalysis is null)
                return "No active package plan.";

            string sizePart = CurrentAnalysis.TotalKnownEstimatedSizeBytes.HasValue
                ? string.Create(CultureInfo.InvariantCulture, $"{CurrentAnalysis.TotalKnownEstimatedSizeBytes.Value / (1024d * 1024d):F1} MB known")
                : "Size unknown prior to download";
            if (CurrentAnalysis.HasUnknownSizes && CurrentAnalysis.TotalKnownEstimatedSizeBytes.HasValue)
                sizePart += " (+ unknown items)";

            return $"Planned {CurrentAnalysis.Items.Count} package(s) · Target: Windows {CurrentAnalysis.TargetOsVersion} ({OfflinePackageBuilderService.FormatArchitecture(CurrentAnalysis.TargetArchitecture)}) · Output: {CurrentAnalysis.OutputFormat} · Estimated size: {sizePart}";
        }
    }

    public void SyncObservedCatalogCorrelation()
    {
        var correlation = _getObservedCatalogCorrelation();
        foreach (var item in Packages)
        {
            var match = correlation?.Packages.FirstOrDefault(p =>
                string.Equals(p.PackageId, item.PackageId, StringComparison.OrdinalIgnoreCase));

            if (match is null)
            {
                item.ObservedInstalledIdentityStatus = PackageIdentityStatus.Unavailable;
                item.ObservedInstalledVersion = null;
                item.ObservedInstalledRegistrationId = null;
            }
            else
            {
                // Preserve exact observed local identity status (Verified, Ambiguous, NotMatched, Unavailable).
                item.ObservedInstalledIdentityStatus = match.IdentityStatus;
                item.ObservedInstalledVersion = match.InstalledVersion;
                item.ObservedInstalledRegistrationId = match.IdentityStatus == PackageIdentityStatus.Verified
                    ? match.RegistrationIdentity?.Id
                    : null;
            }
        }
    }

    public async Task<OfflinePackageAnalysisResult?> AnalyzeAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
            return null;

        SyncObservedCatalogCorrelation();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cancellation = cts;
        IsAnalyzing = true;
        CurrentAnalysis = null;
        LastBuildResult = null;
        CompletedOutputPath = null;
        CompletionNotice = null;
        TrustStatusNotice = null;
        ErrorMessage = null;
        CompletedPackageCount = 0;
        TotalPlannedPackageCount = 0;

        foreach (var pkg in Packages)
            pkg.ResetAnalysis();

        StatusMessage = "Analyzing selected catalog packages and resolving pinned versions (no installers are downloaded during analysis)…";
        NotifyState();

        try
        {
            string[] selectedIds = Packages
                .Where(p => p.IsSelected)
                .Select(p => p.PackageId)
                .ToArray();

            var request = new OfflinePackageBuildRequest(
                selectedIds,
                SelectedArchitecture,
                TargetOsVersion,
                SelectedOutputFormat,
                DestinationPath,
                PackageFolderName,
                OptionalWinForgeExecutablePath);

            var analysis = await _service.AnalyzeAsync(request, _getObservedCatalogCorrelation(), cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            CurrentAnalysis = analysis;
            TotalPlannedPackageCount = analysis.Items.Count;

            foreach (var planItem in analysis.Items)
            {
                var vmItem = Packages.FirstOrDefault(p =>
                    string.Equals(p.PackageId, planItem.PackageId, StringComparison.OrdinalIgnoreCase));
                vmItem?.ApplyPlanItem(planItem);
            }

            if (analysis.CanProceedToDownload)
            {
                StatusMessage = $"Analysis complete: {analysis.Items.Count} package(s) resolved and pinned. Review the plan and click 'Build / Download Package' to start downloading.";
                if (analysis.Diagnostics.Count > 0)
                    ErrorMessage = FormatDiagnostics("Analysis warnings", analysis.Diagnostics);
            }
            else
            {
                StatusMessage = "Package plan cannot proceed to download until unresolved or unsupported items are addressed.";
                ErrorMessage = FormatDiagnostics("Package analysis failed", analysis.Diagnostics);
            }

            return analysis;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Package analysis canceled.";
            return null;
        }
        finally
        {
            _cancellation = null;
            IsAnalyzing = false;
            NotifyState();
        }
    }

    public async Task<OfflinePackageBuildResult?> BuildPackageAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy || CurrentAnalysis is not { CanProceedToDownload: true } analysis)
            return null;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cancellation = cts;
        IsBuilding = true;
        LastBuildResult = null;
        CompletedOutputPath = null;
        CompletionNotice = null;
        TrustStatusNotice = null;
        ErrorMessage = null;
        CompletedPackageCount = 0;
        TotalPlannedPackageCount = analysis.Items.Count;

        foreach (var planItem in analysis.Items)
        {
            var vmItem = Packages.FirstOrDefault(p =>
                string.Equals(p.PackageId, planItem.PackageId, StringComparison.OrdinalIgnoreCase));
            if (vmItem is not null)
                vmItem.DownloadStatus = PackageDownloadStatus.Queued;
        }

        StatusMessage = $"Downloading and verifying {analysis.Items.Count} package(s) in isolated staging…";
        NotifyState();

        object progressGate = new();
        bool acceptProgress = true;
        var progress = new Progress<OfflinePackageBuildProgress>(update =>
        {
            lock (progressGate)
            {
                if (!acceptProgress)
                    return;

                ReportProgress(update);
            }
        });

        try
        {
            var result = await _service.BuildAsync(
                analysis,
                PackageFolderName,
                OptionalWinForgeExecutablePath,
                progress,
                cts.Token);
            lock (progressGate)
                acceptProgress = false;
            cts.Token.ThrowIfCancellationRequested();

            LastBuildResult = result;
            foreach (var itemStatus in result.PackageStatuses)
            {
                var vmItem = Packages.FirstOrDefault(p =>
                    string.Equals(p.PackageId, itemStatus.PackageId, StringComparison.OrdinalIgnoreCase));
                vmItem?.ApplyBuildStatus(itemStatus);
            }

            CompletedPackageCount = result.PackageStatuses.Count(s => s.DownloadStatus == PackageDownloadStatus.Downloaded);

            if (result.IsSuccess && result.Manifest is not null)
            {
                CompletedOutputPath = result.OutputPath;
                if (string.IsNullOrWhiteSpace(VerificationPackagePath) && !string.IsNullOrWhiteSpace(result.OutputPath))
                    VerificationPackagePath = result.OutputPath;
                CompletionNotice = OfflineDeploymentPackageSchema.CompletionNotice;
                TrustStatusNotice = $"{result.Manifest.TrustStatus}: {result.Manifest.TrustNotice}";
                StatusMessage = $"Offline package built at '{result.OutputPath}' ({CompletedPackageCount} package(s) verified).";
                ErrorMessage = null;
            }
            else
            {
                bool hasOutputCollision = result.Diagnostics.Any(d =>
                    string.Equals(d.Code, "OutputCollision", StringComparison.OrdinalIgnoreCase));
                StatusMessage = hasOutputCollision
                    ? "Offline package build stopped: destination already exists (no files overwritten; temporary staging cleaned up)."
                    : "Offline package build failed. Temporary staging was cleaned up.";
                ErrorMessage = FormatDiagnostics("Package build failed", result.Diagnostics);
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            lock (progressGate)
                acceptProgress = false;

            foreach (var item in Packages.Where(p => p.IsSelected && p.DownloadStatus is PackageDownloadStatus.Queued or PackageDownloadStatus.Downloading or PackageDownloadStatus.Validating))
            {
                item.DownloadStatus = PackageDownloadStatus.Canceled;
            }

            StatusMessage = "Offline package build canceled. Temporary staging was cleaned up.";
            return null;
        }
        finally
        {
            lock (progressGate)
                acceptProgress = false;

            _cancellation = null;
            IsBuilding = false;
            NotifyState();
        }
    }

    public async Task<OfflinePackageBuildResult?> RetryFailedPackagesAsync(CancellationToken cancellationToken = default)
    {
        if (!CanRetryFailed)
            return null;

        return await BuildPackageAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SigningKeyIdentity>> RefreshSigningKeysAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy)
            return AvailableSigningKeys;

        string? previousKeyId = SelectedSigningKey?.KeyId;
        IReadOnlyList<SigningKeyIdentity> keys = await _verificationService.GetAvailableSigningIdentitiesAsync(cancellationToken);
        AvailableSigningKeys = keys;

        // Never auto-select the first signing key; preserve only an explicit prior selection if still present.
        SelectedSigningKey = previousKeyId is null
            ? null
            : keys.FirstOrDefault(k => string.Equals(k.KeyId, previousKeyId, StringComparison.OrdinalIgnoreCase));

        return keys;
    }

    public async Task<OfflinePackageVerificationResult?> VerifyPackageAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(VerificationPackagePath))
            return null;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cancellation = cts;
        IsVerifying = true;
        LastVerificationResult = null;
        VerificationErrorMessage = null;
        ClearDryRunState();
        VerificationStatusMessage = $"Verifying offline package '{VerificationPackagePath}' (read-only, no network or execution)…";
        NotifyState();

        try
        {
            var result = await _verificationService.VerifyPackageAsync(VerificationPackagePath, cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            ApplyVerificationOutcome(result);
            return result;
        }
        catch (OperationCanceledException)
        {
            VerificationStatusMessage = "Offline package verification canceled.";
            return null;
        }
        catch (Exception ex)
        {
            VerificationStatusMessage = "Offline package verification failed.";
            VerificationErrorMessage = $"Offline package verification failed: {ex.Message}";
            return null;
        }
        finally
        {
            _cancellation = null;
            IsVerifying = false;
            NotifyState();
        }
    }

    public async Task<OfflinePackageSigningResult?> SignPreparedPackageAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(VerificationPackagePath) || SelectedSigningKey is null)
            return null;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cancellation = cts;
        IsSigning = true;
        LastSigningResult = null;
        LastVerificationResult = null;
        VerificationErrorMessage = null;
        ClearDryRunState();
        VerificationStatusMessage = $"Verifying package integrity and signing '{VerificationPackagePath}' with '{SelectedSigningKey.DisplayName}' ({SelectedSigningKey.KeyId})…";
        NotifyState();

        try
        {
            var signResult = await _verificationService.SignPreparedPackageAsync(
                VerificationPackagePath,
                SelectedSigningKey.KeyId,
                cts.Token);

            LastSigningResult = signResult;
            if (signResult.PostSignVerification is not null)
                ApplyVerificationOutcome(signResult.PostSignVerification);

            if (signResult.IsSuccess && signResult.PostSignVerification is not null)
            {
                VerificationStatusMessage =
                    $"Detached signature written to '{signResult.SignatureFilePath}'. Post-sign verification: Overall = {signResult.PostSignVerification.OverallStatus}, Signer = {signResult.PostSignVerification.SignatureStatus}.";
                VerificationErrorMessage = null;
            }
            else
            {
                VerificationStatusMessage = "Package signing failed.";
                VerificationErrorMessage = FormatDiagnostics("Package signing failed", signResult.Diagnostics);
            }

            return signResult;
        }
        catch (OperationCanceledException)
        {
            VerificationStatusMessage = "Package signing canceled.";
            return null;
        }
        catch (Exception ex)
        {
            VerificationStatusMessage = "Package signing failed.";
            VerificationErrorMessage = $"Package signing failed: {ex.Message}";
            return null;
        }
        finally
        {
            _cancellation = null;
            IsSigning = false;
            NotifyState();
        }
    }

    public async Task<OfflineDeploymentDryRunPlan?> PlanOfflineDeploymentDryRunAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy || string.IsNullOrWhiteSpace(VerificationPackagePath))
            return null;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cancellation = cts;
        IsPlanningDryRun = true;
        DryRunPlan = null;
        LastVerificationResult = null;
        VerificationErrorMessage = null;
        VerificationStatusMessage = $"Verifying offline package '{VerificationPackagePath}' for dry-run preflight…";
        DryRunErrorMessage = null;
        DryRunStatusMessage = $"Running M040B non-executing dry-run preflight on '{VerificationPackagePath}'…";
        NotifyState();

        try
        {
            var plan = await _deploymentPlanningService.PlanDryRunAsync(VerificationPackagePath, cts.Token);
            cts.Token.ThrowIfCancellationRequested();

            DryRunPlan = plan;
            if (plan.SecurityPreflight.PackageVerification is not null)
            {
                ApplyVerificationOutcome(plan.SecurityPreflight.PackageVerification);
            }
            else
            {
                VerificationStatusMessage = DefaultVerificationGuidance;
            }

            DryRunStatusMessage =
                $"Dry-run complete: {plan.Items.Count} package(s) inspected, {plan.RecipeMatchedCount} recipe match(es), CanApply={plan.CanApply} (execution disabled).";
            if (!plan.SecurityPreflight.AreTrustPrerequisitesSatisfied ||
                plan.Diagnostics.Any(d => d.Code == "UnsupportedPackageFormatForDeployment"))
            {
                DryRunErrorMessage = FormatDiagnostics("Dry-run preflight blocked", plan.Diagnostics);
            }

            return plan;
        }
        catch (OperationCanceledException)
        {
            VerificationStatusMessage = DefaultVerificationGuidance;
            DryRunStatusMessage = "Deployment dry-run preflight canceled.";
            return null;
        }
        catch (Exception ex)
        {
            VerificationStatusMessage = "Dry-run verification preflight failed.";
            VerificationErrorMessage = $"Dry-run verification preflight failed: {ex.Message}";
            DryRunStatusMessage = "Deployment dry-run preflight failed.";
            DryRunErrorMessage = $"Deployment dry-run preflight failed: {ex.Message}";
            return null;
        }
        finally
        {
            _cancellation = null;
            IsPlanningDryRun = false;
            NotifyState();
        }
    }

    private void ClearVerificationState()
    {
        LastVerificationResult = null;
        VerificationErrorMessage = null;
        VerificationStatusMessage = DefaultVerificationGuidance;
        LastSigningResult = null;
    }

    private void ClearDryRunState()
    {
        DryRunPlan = null;
        DryRunErrorMessage = null;
        DryRunStatusMessage = DefaultDryRunGuidance;
    }

    private void ApplyVerificationOutcome(OfflinePackageVerificationResult result)
    {
        LastVerificationResult = result;
        VerificationStatusMessage =
            $"Verification complete: Overall = {result.OverallStatus}, Signer = {result.SignatureStatus}, Integrity = {result.IntegrityStatus}, Provenance = {result.UpstreamProvenanceSummary}.";

        VerificationErrorMessage = result.OverallStatus is PackageVerificationStatus.Corrupted
            or PackageVerificationStatus.InvalidSignature
            or PackageVerificationStatus.Incomplete
            or PackageVerificationStatus.Unsupported
            or PackageVerificationStatus.UntrustedSigner
            ? FormatDiagnostics($"Verification status '{result.OverallStatus}'", result.Diagnostics)
            : null;
    }

    public void Cancel() => _cancellation?.Cancel();

    private void ReportProgress(OfflinePackageBuildProgress update)
    {
        var vmItem = Packages.FirstOrDefault(p =>
            string.Equals(p.PackageId, update.PackageId, StringComparison.OrdinalIgnoreCase));
        if (vmItem is not null)
            vmItem.DownloadStatus = update.Status;

        CompletedPackageCount = update.CompletedCount;
        TotalPlannedPackageCount = update.TotalCount;
        StatusMessage = update.Message;
    }

    private void BrowseDestination()
    {
        string? selected = _selectDestinationPath(SelectedOutputFormat);
        if (!string.IsNullOrWhiteSpace(selected))
            DestinationPath = selected;
    }

    private void BrowseVerificationPackage(bool isZip)
    {
        string? selected = _selectVerificationPackagePath(isZip);
        if (!string.IsNullOrWhiteSpace(selected))
            VerificationPackagePath = selected;
    }

    private void SetAllSelections(bool isSelected)
    {
        foreach (var pkg in Packages)
            pkg.IsSelected = isSelected;
    }

    private void OnInputsChanged()
    {
        if (CurrentAnalysis is not null || LastBuildResult is not null)
        {
            CurrentAnalysis = null;
            LastBuildResult = null;
            CompletedOutputPath = null;
            CompletionNotice = null;
            TrustStatusNotice = null;
            ErrorMessage = null;
            foreach (var pkg in Packages)
                pkg.ResetAnalysis();
            StatusMessage = "Selection or target settings changed. Run Analyze Package Plan to resolve the updated configuration.";
        }

        SyncObservedCatalogCorrelation();
        NotifyState();
    }

    private void NotifyState()
    {
        foreach (string prop in new[]
        {
            nameof(IsBusy), nameof(CanAnalyze), nameof(CanBuildPackage), nameof(HasFailedPackages),
            nameof(CanRetryFailed), nameof(HasError), nameof(HasCompletedOutput), nameof(PlanSummary),
            nameof(CanVerifyPackage), nameof(CanSignPackage), nameof(HasVerificationResult),
            nameof(HasVerificationError), nameof(VerifiedPackageName), nameof(VerifiedPackageCreatedAtText),
            nameof(VerifiedPackageSchema), nameof(VerifiedSignerIdentityText), nameof(VerifiedSignatureStatusText),
            nameof(VerifiedFileIntegrityStatusText), nameof(VerifiedUpstreamProvenanceText),
            nameof(VerifiedOverallStatusText), nameof(VerifiedInstallerCount), nameof(VerifiedDependencyCount),
            nameof(VerifiedFileResults), nameof(VerifiedLimitationsText), nameof(VerificationDiagnosticsText),
            nameof(CanPlanDryRun), nameof(DryRunItems), nameof(HasDryRunPlan), nameof(HasDryRunError)
        })
        {
            OnPropertyChanged(prop);
        }

        AnalyzeCommand.RaiseCanExecuteChanged();
        BuildPackageCommand.RaiseCanExecuteChanged();
        RetryFailedCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
        BrowseDestinationCommand.RaiseCanExecuteChanged();
        SelectAllCommand.RaiseCanExecuteChanged();
        ClearSelectionCommand.RaiseCanExecuteChanged();
        VerifyPackageCommand.RaiseCanExecuteChanged();
        SignPackageCommand.RaiseCanExecuteChanged();
        RefreshSigningKeysCommand.RaiseCanExecuteChanged();
        BrowseVerifyFolderCommand.RaiseCanExecuteChanged();
        BrowseVerifyZipCommand.RaiseCanExecuteChanged();
        PlanOfflineDeploymentCommand.RaiseCanExecuteChanged();
        ExecuteOfflineDeploymentCommand.RaiseCanExecuteChanged();
    }

    private static string FormatDiagnostics(string prefix, IReadOnlyList<OfflineInventoryDiagnostic> diagnostics)
    {
        if (diagnostics.Count == 0)
            return $"{prefix}.";

        return $"{prefix}: " + string.Join(" ", diagnostics.Select(d =>
            $"[{d.Code}] {d.Message}{(d.Field is not null ? $" ({d.Field})" : "")}{(d.ErrorCode.HasValue ? $" (0x{d.ErrorCode.Value:X8})" : "")}"));
    }

    private static string? PromptDestinationPath(OfflinePackageOutputFormat format)
    {
        if (format == OfflinePackageOutputFormat.ZipArchive)
        {
            var saveDialog = new SaveFileDialog
            {
                Title = "Select Destination ZIP Archive for Offline Package",
                FileName = OfflineDeploymentPackageSchema.DefaultPackageFolderName + ".zip",
                DefaultExt = ".zip",
                Filter = "ZIP Archive (*.zip)|*.zip",
                OverwritePrompt = false,
                AddExtension = true
            };
            return saveDialog.ShowDialog() == true ? saveDialog.FileName : null;
        }

        var folderDialog = new OpenFolderDialog
        {
            Title = format == OfflinePackageOutputFormat.UsbDirectory
                ? "Select USB / Removable Drive Destination Folder"
                : "Select Destination Folder for Offline Package",
            Multiselect = false
        };
        return folderDialog.ShowDialog() == true ? folderDialog.FolderName : null;
    }

    private static string? PromptVerificationPackagePath(bool isZip)
    {
        if (isZip)
        {
            var openDialog = new OpenFileDialog
            {
                Title = "Select Offline Package ZIP Archive to Verify",
                DefaultExt = ".zip",
                Filter = "ZIP Archive (*.zip)|*.zip|Package Manifest (package.json)|package.json",
                CheckFileExists = true,
                Multiselect = false
            };
            return openDialog.ShowDialog() == true ? openDialog.FileName : null;
        }

        var folderDialog = new OpenFolderDialog
        {
            Title = "Select Offline Package Folder to Verify or Sign",
            Multiselect = false
        };
        return folderDialog.ShowDialog() == true ? folderDialog.FolderName : null;
    }

    private sealed class FailClosedUnconfiguredPolicySecurityInspector : ITrustedSignerPolicySecurityInspector
    {
        public Task<TrustedSignerPolicySecurityResult> InspectPolicySecurityAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new TrustedSignerPolicySecurityResult(
                PassedReadOnlyChecks: false,
                Diagnostics:
                [
                    new OfflineInventoryDiagnostic(
                        "PolicySecurityInspectorUnavailable",
                        "Custom verification policy provider does not expose read-only ACL security inspection; pass an explicit OfflineDeploymentPlanningService.")
                ]));
    }
}
