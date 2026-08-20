using System.Windows;
using System.Windows.Input;
using WinForge.App.Presentation;
using WinForge.Core.Printing;
using WinForge.Modules.Printers;

namespace WinForge.App.ViewModels;

/// <summary>
/// ViewModel managing read-only printer details, DEVMODE configuration, driver capabilities,
/// PrintTicket diagnostics, multi-layer comparisons, controlled A4 diagnostic probes,
/// and live application print job inspection.
/// </summary>
public sealed class PrinterDetailsViewModel : ObservableObject
{
    private readonly PrinterDetailsService _detailsService;
    private readonly DiagnosticPrintService _diagnosticPrintService;
    private readonly PrinterJobInspectorService _jobInspectorService;
    private readonly PrinterA4RemediationService _a4RemediationService;
    private readonly Action _onBack;

    private bool _isLoading;
    private bool _isValidating;
    private bool _isPrinting;
    private bool _isCapturingJob;
    private bool _isAnalyzingA4;
    private bool _isApplyingA4Fix;
    private bool _isRollingBackA4Fix;
    private string? _errorMessage;
    private string? _jobCaptureStatusMessage;
    private PrinterDetailsSnapshot? _snapshot;
    private DiagnosticPrintValidationResult? _validationResult;
    private DiagnosticPrintResult? _printResult;
    private PrinterJobSnapshot? _capturedJob;
    private IReadOnlyList<JobComparisonResult> _jobComparisons = Array.Empty<JobComparisonResult>();
    private A4RemediationPlan? _a4Plan;
    private A4RemediationApplyResult? _a4ApplyResult;
    private A4RemediationRollbackResult? _a4RollbackResult;
    private A4RemediationBackup? _a4Backup;
    private CancellationTokenSource? _captureCts;

    public PrinterDetailsViewModel(
        PrinterDetailsService detailsService,
        DiagnosticPrintService diagnosticPrintService,
        PrinterJobInspectorService jobInspectorService,
        PrinterA4RemediationService a4RemediationService,
        string printerName,
        Action onBack)
    {
        _detailsService = detailsService ?? throw new ArgumentNullException(nameof(detailsService));
        _diagnosticPrintService = diagnosticPrintService ?? throw new ArgumentNullException(nameof(diagnosticPrintService));
        _jobInspectorService = jobInspectorService ?? throw new ArgumentNullException(nameof(jobInspectorService));
        _a4RemediationService = a4RemediationService ?? throw new ArgumentNullException(nameof(a4RemediationService));
        PrinterName = printerName ?? throw new ArgumentNullException(nameof(printerName));
        _onBack = onBack ?? throw new ArgumentNullException(nameof(onBack));

        BackCommand = new RelayCommand(_onBack);
        RefreshCommand = new AsyncRelayCommand(() => LoadDetailsAsync());
        ValidateA4Command = new AsyncRelayCommand(() => ValidateA4JobAsync());
        PrintDiagnosticPageCommand = new AsyncRelayCommand(() => PrintDiagnosticPageAsync());
        StartCaptureJobCommand = new AsyncRelayCommand(() => StartCaptureJobAsync());
        StopCaptureJobCommand = new RelayCommand(() => StopCaptureJob());
        AnalyzeA4DefaultsCommand = new AsyncRelayCommand(() => AnalyzeA4DefaultsAsync());
        ApplyA4DefaultsFixCommand = new AsyncRelayCommand(() => ApplyA4DefaultsFixAsync());
        RollbackA4DefaultsFixCommand = new AsyncRelayCommand(() => RollbackA4DefaultsFixAsync());
    }

    public string PrinterName { get; }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetField(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(CanPrint));
                OnPropertyChanged(nameof(CanStartCapture));
            }
        }
    }

    public bool IsValidating
    {
        get => _isValidating;
        private set
        {
            if (SetField(ref _isValidating, value))
            {
                OnPropertyChanged(nameof(CanPrint));
                OnPropertyChanged(nameof(CanStartCapture));
            }
        }
    }

    public bool IsPrinting
    {
        get => _isPrinting;
        private set
        {
            if (SetField(ref _isPrinting, value))
            {
                OnPropertyChanged(nameof(CanPrint));
                OnPropertyChanged(nameof(CanStartCapture));
            }
        }
    }

    public bool IsCapturingJob
    {
        get => _isCapturingJob;
        private set
        {
            if (SetField(ref _isCapturingJob, value))
            {
                OnPropertyChanged(nameof(CanStartCapture));
                OnPropertyChanged(nameof(CanStopCapture));
            }
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetField(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public string? JobCaptureStatusMessage
    {
        get => _jobCaptureStatusMessage;
        private set
        {
            if (SetField(ref _jobCaptureStatusMessage, value))
            {
                OnPropertyChanged(nameof(HasJobCaptureStatus));
            }
        }
    }

    public bool HasJobCaptureStatus => !string.IsNullOrWhiteSpace(JobCaptureStatusMessage);

    public PrinterJobSnapshot? CapturedJob
    {
        get => _capturedJob;
        private set
        {
            if (SetField(ref _capturedJob, value))
            {
                OnPropertyChanged(nameof(HasCapturedJob));
            }
        }
    }

    public bool HasCapturedJob => CapturedJob != null;

    public IReadOnlyList<JobComparisonResult> JobComparisons
    {
        get => _jobComparisons;
        private set => SetField(ref _jobComparisons, value);
    }

    public bool CanStartCapture => !IsCapturingJob && !IsLoading && !IsValidating && !IsPrinting;
    public bool CanStopCapture => IsCapturingJob;

    public PrinterDetailsSnapshot? Snapshot
    {
        get => _snapshot;
        private set
        {
            if (SetField(ref _snapshot, value))
            {
                NotifyAllProperties();
            }
        }
    }

    public DiagnosticPrintValidationResult? ValidationResult
    {
        get => _validationResult;
        private set
        {
            if (SetField(ref _validationResult, value))
            {
                OnPropertyChanged(nameof(HasValidated));
                OnPropertyChanged(nameof(IsValidationValid));
                OnPropertyChanged(nameof(ValidationComparisons));
                OnPropertyChanged(nameof(HasValidationConflicts));
                OnPropertyChanged(nameof(CanPrint));
            }
        }
    }

    public bool HasValidated => ValidationResult != null;
    public bool IsValidationValid => ValidationResult?.IsValid == true;
    public bool HasValidationConflicts => ValidationResult?.HasModifiedOrUnsupportedSettings == true;
    public IReadOnlyList<DiagnosticSettingComparison> ValidationComparisons => ValidationResult?.SettingComparisons ?? Array.Empty<DiagnosticSettingComparison>();

    public DiagnosticPrintResult? PrintResult
    {
        get => _printResult;
        private set
        {
            if (SetField(ref _printResult, value))
            {
                OnPropertyChanged(nameof(HasPrintResult));
                OnPropertyChanged(nameof(IsPrintSuccess));
                OnPropertyChanged(nameof(PrintResultMessage));
            }
        }
    }

    public bool HasPrintResult => PrintResult != null;
    public bool IsPrintSuccess => PrintResult?.IsSuccess == true;
    public string? PrintResultMessage => PrintResult != null
        ? (PrintResult.IsSuccess ? $"Successfully submitted diagnostic print job '{PrintResult.JobName}'." : PrintResult.ErrorMessage)
        : null;

    public bool CanPrint => HasValidated && IsValidationValid && !IsPrinting && !IsValidating && !IsLoading;

    public bool IsAnalyzingA4
    {
        get => _isAnalyzingA4;
        private set
        {
            if (SetField(ref _isAnalyzingA4, value))
            {
                OnPropertyChanged(nameof(CanApplyA4Fix));
                OnPropertyChanged(nameof(CanRollbackA4Fix));
            }
        }
    }

    public bool IsApplyingA4Fix
    {
        get => _isApplyingA4Fix;
        private set
        {
            if (SetField(ref _isApplyingA4Fix, value))
            {
                OnPropertyChanged(nameof(CanApplyA4Fix));
                OnPropertyChanged(nameof(CanRollbackA4Fix));
            }
        }
    }

    public bool IsRollingBackA4Fix
    {
        get => _isRollingBackA4Fix;
        private set
        {
            if (SetField(ref _isRollingBackA4Fix, value))
            {
                OnPropertyChanged(nameof(CanApplyA4Fix));
                OnPropertyChanged(nameof(CanRollbackA4Fix));
            }
        }
    }

    public A4RemediationPlan? A4Plan
    {
        get => _a4Plan;
        private set
        {
            if (SetField(ref _a4Plan, value))
            {
                OnPropertyChanged(nameof(HasA4Plan));
                OnPropertyChanged(nameof(CanApplyA4Fix));
            }
        }
    }

    public bool HasA4Plan => _a4Plan != null;

    public A4RemediationApplyResult? A4ApplyResult
    {
        get => _a4ApplyResult;
        private set
        {
            if (SetField(ref _a4ApplyResult, value))
            {
                OnPropertyChanged(nameof(HasA4ApplyResult));
            }
        }
    }

    public bool HasA4ApplyResult => _a4ApplyResult != null;

    public A4RemediationRollbackResult? A4RollbackResult
    {
        get => _a4RollbackResult;
        private set
        {
            if (SetField(ref _a4RollbackResult, value))
            {
                OnPropertyChanged(nameof(HasA4RollbackResult));
            }
        }
    }

    public bool HasA4RollbackResult => _a4RollbackResult != null;

    public bool CanApplyA4Fix => A4Plan != null && A4Plan.CanApply && string.Equals(A4Plan.PrinterName, PrinterName, StringComparison.OrdinalIgnoreCase) && !IsApplyingA4Fix && !IsAnalyzingA4 && !IsRollingBackA4Fix;
    public bool CanRollbackA4Fix => _a4Backup != null && string.Equals(_a4Backup.PrinterName, PrinterName, StringComparison.OrdinalIgnoreCase) && !IsApplyingA4Fix && !IsAnalyzingA4 && !IsRollingBackA4Fix;

    public ICommand BackCommand { get; }
    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand ValidateA4Command { get; }
    public AsyncRelayCommand PrintDiagnosticPageCommand { get; }
    public AsyncRelayCommand StartCaptureJobCommand { get; }
    public ICommand StopCaptureJobCommand { get; }
    public AsyncRelayCommand AnalyzeA4DefaultsCommand { get; }
    public AsyncRelayCommand ApplyA4DefaultsFixCommand { get; }
    public AsyncRelayCommand RollbackA4DefaultsFixCommand { get; }

    // Queue properties
    public bool IsDefault => Snapshot?.QueueInfo.IsDefault ?? false;
    public string StatusText => Snapshot != null ? PrinterStatusFormatter.ToDisplayStatus(Snapshot.QueueInfo.Status) : "Unknown";
    public PrinterStatusSeverity StatusSeverity => Snapshot != null ? PrinterStatusFormatter.GetStatusInfo(Snapshot.QueueInfo.Status).Severity : PrinterStatusSeverity.Normal;
    public string? DriverName => Snapshot?.QueueInfo.DriverName;
    public bool HasDriverName => !string.IsNullOrWhiteSpace(DriverName);
    public string? PortName => Snapshot?.QueueInfo.PortName;
    public string PortDisplayName => PortFormatter.Format(PortName);
    public bool HasPortName => !string.IsNullOrWhiteSpace(PortName);
    public string JobCountText => (Snapshot?.QueueInfo.JobCount ?? 0) == 1 ? "1 job" : $"{Snapshot?.QueueInfo.JobCount ?? 0} jobs";
    public string? Location => Snapshot?.QueueInfo.Location;
    public bool HasLocation => !string.IsNullOrWhiteSpace(Location);
    public string? ShareName => Snapshot?.QueueInfo.ShareName;
    public bool HasShareName => !string.IsNullOrWhiteSpace(ShareName);
    public string? PrintProcessor => Snapshot?.QueueInfo.PrintProcessor;
    public bool HasPrintProcessor => !string.IsNullOrWhiteSpace(PrintProcessor);
    public string? DataType => Snapshot?.QueueInfo.DataType;
    public bool HasDataType => !string.IsNullOrWhiteSpace(DataType);

    // Active DEVMODE Configuration properties
    public bool HasDevMode => Snapshot?.Configuration.HasDevMode ?? false;

    public string OrientationDisplay => Snapshot?.Configuration.Orientation switch
    {
        PrinterOrientation.Portrait => "Portrait",
        PrinterOrientation.Landscape => "Landscape",
        _ => "Unknown / Unspecified"
    };

    public string PaperDisplay
    {
        get
        {
            if (Snapshot?.Configuration.Paper == null)
            {
                return "Unknown / Default";
            }

            var paper = Snapshot.Configuration.Paper;
            var matchedPaper = Snapshot.Capabilities.SupportedPaperSizes.FirstOrDefault(p => p.RawKind == paper.RawKind);
            string baseName = (matchedPaper != null && !string.IsNullOrWhiteSpace(matchedPaper.Name))
                ? matchedPaper.Name
                : paper.Name;

            string? dimDisplay = paper.DimensionsDisplay ?? matchedPaper?.DimensionsDisplay;
            if (!string.IsNullOrEmpty(dimDisplay))
            {
                return $"{baseName} ({dimDisplay})";
            }

            return baseName;
        }
    }

    public string RawPaperCodeDisplay => Snapshot?.Configuration.Paper != null
        ? $"ID {Snapshot.Configuration.Paper.RawKind}"
        : "N/A";

    public string InputSourceDisplay => Snapshot?.Configuration.InputSource?.DisplayName ?? "Unknown / Default";
    public string StandardBinSemanticDisplay => Snapshot?.Configuration.InputSource?.StandardName ?? "N/A";
    public string DriverBinNameDisplay => Snapshot?.Configuration.InputSource?.DriverName ?? "None / Standard";
    public string RawBinCodeDisplay => Snapshot?.Configuration.InputSource != null
        ? $"ID {Snapshot.Configuration.InputSource.RawId}"
        : "N/A";

    public string MediaTypeDisplay => Snapshot?.Configuration.MediaType?.DisplayName ?? "Unknown / Unspecified";
    public string StandardMediaSemanticDisplay => Snapshot?.Configuration.MediaType?.StandardName ?? "N/A";
    public string DriverMediaNameDisplay => Snapshot?.Configuration.MediaType?.DriverName ?? "None / Standard";
    public string RawMediaCodeDisplay => Snapshot?.Configuration.MediaType != null
        ? $"ID {Snapshot.Configuration.MediaType.RawId}"
        : "N/A";

    public string FormNameDisplay => !string.IsNullOrWhiteSpace(Snapshot?.Configuration.FormName)
        ? Snapshot!.Configuration.FormName!
        : "Unspecified";

    public string DuplexDisplay => Snapshot?.Configuration.Duplex switch
    {
        PrinterDuplex.Simplex => "Single-sided (Simplex)",
        PrinterDuplex.Vertical => "Double-sided (Long edge / Vertical)",
        PrinterDuplex.Horizontal => "Double-sided (Short edge / Horizontal)",
        _ => "Unknown / Unspecified"
    };

    public string ColorDisplay => Snapshot?.Configuration.Color switch
    {
        PrinterColorMode.Color => "Color",
        PrinterColorMode.Monochrome => "Monochrome / Grayscale",
        _ => "Unknown / Unspecified"
    };

    public string CopiesDisplay => Snapshot?.Configuration.Copies.HasValue == true
        ? $"{Snapshot.Configuration.Copies.Value} {(Snapshot.Configuration.Copies.Value == 1 ? "copy" : "copies")}"
        : "Default (1 copy)";

    public string ScaleDisplay => Snapshot?.Configuration.Scale.HasValue == true
        ? $"{Snapshot.Configuration.Scale.Value}%"
        : "100% (Normal)";

    public string QualityDisplay => Snapshot?.Configuration.PrintQuality ?? "Driver Default";

    // Capabilities properties
    public IReadOnlyList<PrinterPaperSize> SupportedPapers => Snapshot?.Capabilities.SupportedPaperSizes ?? Array.Empty<PrinterPaperSize>();
    public bool HasSupportedPapers => SupportedPapers.Count > 0;

    public IReadOnlyList<PrinterInputSource> SupportedTrays => Snapshot?.Capabilities.SupportedInputSources ?? Array.Empty<PrinterInputSource>();
    public bool HasSupportedTrays => SupportedTrays.Count > 0;

    public IReadOnlyList<PrinterMediaType> SupportedMediaTypes => Snapshot?.Capabilities.SupportedMediaTypes ?? Array.Empty<PrinterMediaType>();
    public bool HasSupportedMediaTypes => SupportedMediaTypes.Count > 0;

    public IReadOnlyList<string> ReadyMediaForms => Snapshot?.Capabilities.ReadyMediaForms ?? Array.Empty<string>();
    public bool HasReadyMediaForms => ReadyMediaForms.Count > 0;

    public string DuplexCapabilityDisplay => Snapshot?.Capabilities.SupportsDuplex switch
    {
        true => "Supported (Hardware Duplexer)",
        false => "Not supported (Manual duplex only)",
        null => "Unknown / Not reported by driver"
    };

    public string ColorCapabilityDisplay => Snapshot?.Capabilities.SupportsColor switch
    {
        true => "Color capable",
        false => "Monochrome only",
        null => "Unknown / Not reported by driver"
    };

    public string CollateCapabilityDisplay => Snapshot?.Capabilities.SupportsCollate switch
    {
        true => "Supported",
        false => "Not supported",
        null => "Unknown"
    };

    public string MaxCopiesDisplay => Snapshot?.Capabilities.MaxCopies.HasValue == true
        ? $"{Snapshot.Capabilities.MaxCopies.Value} copies"
        : "Unknown / Not reported";

    // Multi-layer Comparison properties
    public IReadOnlyList<LayerComparisonItem> ComparisonItems => Snapshot?.ComparisonItems ?? Array.Empty<LayerComparisonItem>();
    public bool HasComparisonItems => ComparisonItems.Count > 0;

    // PrintTicket Diagnostics properties
    public PrintTicketDiagnosticsSnapshot? PrintTicketDiagnostics => Snapshot?.PrintTicketDiagnostics;
    public bool HasPrintTicketDiagnostics => PrintTicketDiagnostics?.IsAvailable == true;

    // Technical / Diagnostics properties
    public int PublicDevModeSize => Snapshot?.Configuration.PublicDevModeSize ?? 0;
    public int DriverPrivateDataSize => Snapshot?.Configuration.DriverPrivateDataSize ?? 0;
    public string DevModeFieldsHex => Snapshot != null ? $"0x{(uint)Snapshot.Configuration.Fields:X8}" : "0x00000000";

    public IReadOnlyList<string> ActiveDevModeFields
    {
        get
        {
            if (Snapshot == null) return Array.Empty<string>();
            var fields = Snapshot.Configuration.Fields;
            var list = new List<string>();
            foreach (DevModeFields val in Enum.GetValues<DevModeFields>())
            {
                if (val != DevModeFields.None && (fields & val) == val)
                {
                    list.Add(val.ToString());
                }
            }
            return list;
        }
    }

    public IReadOnlyList<string> DiagnosticWarnings
    {
        get
        {
            if (Snapshot == null) return Array.Empty<string>();
            var all = new List<string>();
            all.AddRange(Snapshot.Configuration.DiagnosticWarnings);
            all.AddRange(Snapshot.Capabilities.DiagnosticWarnings);
            if (Snapshot.PrintTicketDiagnostics != null)
            {
                all.AddRange(Snapshot.PrintTicketDiagnostics.DiagnosticWarnings);
            }
            return all;
        }
    }

    public bool HasDiagnosticWarnings => DiagnosticWarnings.Count > 0;

    public async Task LoadDetailsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            UpdateUi(() =>
            {
                IsLoading = true;
                ErrorMessage = null;
            });

            var snapshot = await _detailsService.GetPrinterDetailsAsync(PrinterName, cancellationToken).ConfigureAwait(false);

            UpdateUi(() =>
            {
                Snapshot = snapshot;
            });
        }
        catch (OperationCanceledException)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            UpdateUi(() =>
            {
                ErrorMessage = $"Failed to load printer diagnostics: {ex.Message}";
            });
        }
        finally
        {
            UpdateUi(() =>
            {
                IsLoading = false;
            });
        }
    }

    public async Task ValidateA4JobAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            UpdateUi(() =>
            {
                IsValidating = true;
                PrintResult = null;
            });

            var valResult = await _diagnosticPrintService.ValidateA4Async(PrinterName, cancellationToken).ConfigureAwait(false);

            UpdateUi(() =>
            {
                ValidationResult = valResult;
            });
        }
        catch (OperationCanceledException)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            UpdateUi(() =>
            {
                ValidationResult = new DiagnosticPrintValidationResult
                {
                    PrinterName = PrinterName,
                    IsValid = false,
                    ConflictStatus = DiagnosticConflictStatus.ValidationFailed,
                    Requested = DiagnosticPrintRequest.CreateStandardA4(PrinterName),
                    Validated = null,
                    ValidationWarnings = [$"Validation exception: {ex.Message}"]
                };
            });
        }
        finally
        {
            UpdateUi(() =>
            {
                IsValidating = false;
            });
        }
    }

    public async Task PrintDiagnosticPageAsync(CancellationToken cancellationToken = default)
    {
        if (!CanPrint || ValidationResult == null)
        {
            return;
        }

        // Show confirmation dialog before sending any print job
        bool confirmed = ShowPrintConfirmationDialog();
        if (!confirmed)
        {
            return;
        }

        try
        {
            UpdateUi(() =>
            {
                IsPrinting = true;
                PrintResult = null;
            });

            var request = ValidationResult.Requested;
            var result = await _diagnosticPrintService.PrintDiagnosticPageAsync(request, cancellationToken).ConfigureAwait(false);

            UpdateUi(() =>
            {
                PrintResult = result;
            });
        }
        catch (OperationCanceledException)
        {
            // Cancelled
        }
        catch (Exception ex)
        {
            UpdateUi(() =>
            {
                PrintResult = new DiagnosticPrintResult
                {
                    PrinterName = PrinterName,
                    JobName = "WinForge Diagnostic Probe",
                    IsSuccess = false,
                    ErrorMessage = $"Print job submission error: {ex.Message}",
                    ValidationResult = ValidationResult
                };
            });
        }
        finally
        {
            UpdateUi(() =>
            {
                IsPrinting = false;
            });
        }
    }

    public async Task StartCaptureJobAsync()
    {
        if (!CanStartCapture)
        {
            return;
        }

        _captureCts?.Cancel();
        _captureCts?.Dispose();
        _captureCts = new CancellationTokenSource();

        try
        {
            UpdateUi(() =>
            {
                IsCapturingJob = true;
                CapturedJob = null;
                JobComparisons = Array.Empty<JobComparisonResult>();
                JobCaptureStatusMessage = $"Waiting for the next print job sent to {PrinterName}...";
            });

            var result = await _jobInspectorService.CaptureNextJobAndCompareAsync(PrinterName, _captureCts.Token).ConfigureAwait(false);

            UpdateUi(() =>
            {
                if (result.IsCaptured && result.Job != null)
                {
                    CapturedJob = result.Job;
                    JobComparisons = result.Comparisons;
                    string docTitle = !string.IsNullOrWhiteSpace(result.Job.DocumentName) ? $"\"{result.Job.DocumentName}\"" : "Print Document";
                    JobCaptureStatusMessage = $"Captured job #{result.Job.JobId} ({docTitle}) successfully.";
                }
                else if (result.IsCancelled)
                {
                    JobCaptureStatusMessage = "Job capture stopped by user.";
                }
                else if (!string.IsNullOrEmpty(result.ErrorMessage))
                {
                    JobCaptureStatusMessage = result.ErrorMessage;
                }
            });
        }
        catch (OperationCanceledException)
        {
            UpdateUi(() =>
            {
                JobCaptureStatusMessage = "Job capture stopped by user.";
            });
        }
        catch (Exception ex)
        {
            UpdateUi(() =>
            {
                JobCaptureStatusMessage = $"Job capture error: {ex.Message}";
            });
        }
        finally
        {
            UpdateUi(() =>
            {
                IsCapturingJob = false;
            });
        }
    }

    public async Task AnalyzeA4DefaultsAsync()
    {
        if (IsAnalyzingA4 || IsApplyingA4Fix || IsRollingBackA4Fix) return;

        try
        {
            IsAnalyzingA4 = true;
            A4ApplyResult = null;
            A4RollbackResult = null;

            var plan = await _a4RemediationService.AnalyzeA4DefaultsAsync(PrinterName).ConfigureAwait(false);
            UpdateUi(() =>
            {
                A4Plan = plan;
            });
        }
        catch (Exception ex)
        {
            UpdateUi(() =>
            {
                A4Plan = new A4RemediationPlan
                {
                    PrinterName = PrinterName,
                    IsA4Supported = false,
                    IsAlreadyA4 = false,
                    CanApply = false,
                    Summary = $"A4 defaults analysis failed: {ex.Message}",
                    Warnings = [ex.Message]
                };
            });
        }
        finally
        {
            UpdateUi(() =>
            {
                IsAnalyzingA4 = false;
            });
        }
    }

    public async Task ApplyA4DefaultsFixAsync()
    {
        if (!CanApplyA4Fix || A4Plan == null || !string.Equals(A4Plan.PrinterName, PrinterName, StringComparison.OrdinalIgnoreCase)) return;

        try
        {
            IsApplyingA4Fix = true;
            A4ApplyResult = null;
            A4RollbackResult = null;
            _a4Backup = null;
            OnPropertyChanged(nameof(CanRollbackA4Fix));

            var result = await _a4RemediationService.ApplyA4DefaultsFixAsync(PrinterName, A4Plan).ConfigureAwait(false);
            UpdateUi(() =>
            {
                A4ApplyResult = result;
                if (result.Success && result.Backup != null)
                {
                    _a4Backup = result.Backup;
                    OnPropertyChanged(nameof(CanRollbackA4Fix));
                }
            });

            // Reload printer details to refresh displayed active settings
            await LoadDetailsAsync().ConfigureAwait(false);

            // Re-analyze plan to update plan view
            var newPlan = await _a4RemediationService.AnalyzeA4DefaultsAsync(PrinterName).ConfigureAwait(false);
            UpdateUi(() =>
            {
                A4Plan = newPlan;
            });
        }
        catch (Exception ex)
        {
            UpdateUi(() =>
            {
                A4ApplyResult = new A4RemediationApplyResult
                {
                    Success = false,
                    PrinterName = PrinterName,
                    Message = $"Apply error: {ex.Message}"
                };
            });
        }
        finally
        {
            UpdateUi(() =>
            {
                IsApplyingA4Fix = false;
            });
        }
    }

    public async Task RollbackA4DefaultsFixAsync()
    {
        if (!CanRollbackA4Fix || _a4Backup == null || !string.Equals(_a4Backup.PrinterName, PrinterName, StringComparison.OrdinalIgnoreCase)) return;

        try
        {
            IsRollingBackA4Fix = true;
            A4RollbackResult = null;

            var result = await _a4RemediationService.RollbackA4DefaultsFixAsync(PrinterName, _a4Backup).ConfigureAwait(false);
            UpdateUi(() =>
            {
                A4RollbackResult = result;
                if (result.Success)
                {
                    _a4Backup = null;
                    OnPropertyChanged(nameof(CanRollbackA4Fix));
                }
            });

            // Reload printer details to refresh displayed active settings
            await LoadDetailsAsync().ConfigureAwait(false);

            // Re-analyze plan
            var newPlan = await _a4RemediationService.AnalyzeA4DefaultsAsync(PrinterName).ConfigureAwait(false);
            UpdateUi(() =>
            {
                A4Plan = newPlan;
            });
        }
        catch (Exception ex)
        {
            UpdateUi(() =>
            {
                A4RollbackResult = new A4RemediationRollbackResult
                {
                    Success = false,
                    PrinterName = PrinterName,
                    Message = $"Rollback error: {ex.Message}"
                };
            });
        }
        finally
        {
            UpdateUi(() =>
            {
                IsRollingBackA4Fix = false;
            });
        }
    }

    public void StopCaptureJob()
    {
        _captureCts?.Cancel();
    }

    private bool ShowPrintConfirmationDialog()
    {
        string message = $"This will send one A4 diagnostic page to:\n{PrinterName}\n\nPrinter defaults and device settings will not be changed.\n\nDo you want to proceed?";
        string title = "Confirm Diagnostic Print";

        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            return Application.Current.Dispatcher.Invoke(() =>
                MessageBox.Show(message, title, MessageBoxButton.OKCancel, MessageBoxImage.Information) == MessageBoxResult.OK);
        }

        return MessageBox.Show(message, title, MessageBoxButton.OKCancel, MessageBoxImage.Information) == MessageBoxResult.OK;
    }

    private void NotifyAllProperties()
    {
        OnPropertyChanged(nameof(CanApplyA4Fix));
        OnPropertyChanged(nameof(CanRollbackA4Fix));
        OnPropertyChanged(nameof(HasA4Plan));
        OnPropertyChanged(nameof(HasA4ApplyResult));
        OnPropertyChanged(nameof(HasA4RollbackResult));
        OnPropertyChanged(nameof(IsDefault));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusSeverity));
        OnPropertyChanged(nameof(DriverName));
        OnPropertyChanged(nameof(HasDriverName));
        OnPropertyChanged(nameof(PortName));
        OnPropertyChanged(nameof(PortDisplayName));
        OnPropertyChanged(nameof(HasPortName));
        OnPropertyChanged(nameof(JobCountText));
        OnPropertyChanged(nameof(Location));
        OnPropertyChanged(nameof(HasLocation));
        OnPropertyChanged(nameof(ShareName));
        OnPropertyChanged(nameof(HasShareName));
        OnPropertyChanged(nameof(PrintProcessor));
        OnPropertyChanged(nameof(HasPrintProcessor));
        OnPropertyChanged(nameof(DataType));
        OnPropertyChanged(nameof(HasDataType));
        OnPropertyChanged(nameof(HasDevMode));
        OnPropertyChanged(nameof(OrientationDisplay));
        OnPropertyChanged(nameof(PaperDisplay));
        OnPropertyChanged(nameof(RawPaperCodeDisplay));
        OnPropertyChanged(nameof(InputSourceDisplay));
        OnPropertyChanged(nameof(StandardBinSemanticDisplay));
        OnPropertyChanged(nameof(DriverBinNameDisplay));
        OnPropertyChanged(nameof(RawBinCodeDisplay));
        OnPropertyChanged(nameof(MediaTypeDisplay));
        OnPropertyChanged(nameof(StandardMediaSemanticDisplay));
        OnPropertyChanged(nameof(DriverMediaNameDisplay));
        OnPropertyChanged(nameof(RawMediaCodeDisplay));
        OnPropertyChanged(nameof(FormNameDisplay));
        OnPropertyChanged(nameof(DuplexDisplay));
        OnPropertyChanged(nameof(ColorDisplay));
        OnPropertyChanged(nameof(CopiesDisplay));
        OnPropertyChanged(nameof(ScaleDisplay));
        OnPropertyChanged(nameof(QualityDisplay));
        OnPropertyChanged(nameof(SupportedPapers));
        OnPropertyChanged(nameof(HasSupportedPapers));
        OnPropertyChanged(nameof(SupportedTrays));
        OnPropertyChanged(nameof(HasSupportedTrays));
        OnPropertyChanged(nameof(SupportedMediaTypes));
        OnPropertyChanged(nameof(HasSupportedMediaTypes));
        OnPropertyChanged(nameof(ReadyMediaForms));
        OnPropertyChanged(nameof(HasReadyMediaForms));
        OnPropertyChanged(nameof(DuplexCapabilityDisplay));
        OnPropertyChanged(nameof(ColorCapabilityDisplay));
        OnPropertyChanged(nameof(CollateCapabilityDisplay));
        OnPropertyChanged(nameof(MaxCopiesDisplay));
        OnPropertyChanged(nameof(ComparisonItems));
        OnPropertyChanged(nameof(HasComparisonItems));
        OnPropertyChanged(nameof(PrintTicketDiagnostics));
        OnPropertyChanged(nameof(HasPrintTicketDiagnostics));
        OnPropertyChanged(nameof(PublicDevModeSize));
        OnPropertyChanged(nameof(DriverPrivateDataSize));
        OnPropertyChanged(nameof(DevModeFieldsHex));
        OnPropertyChanged(nameof(ActiveDevModeFields));
        OnPropertyChanged(nameof(DiagnosticWarnings));
        OnPropertyChanged(nameof(HasDiagnosticWarnings));
        OnPropertyChanged(nameof(CanPrint));
        OnPropertyChanged(nameof(CanStartCapture));
        OnPropertyChanged(nameof(CanStopCapture));
    }

    private static void UpdateUi(Action action)
    {
        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.Invoke(action);
        }
        else
        {
            action();
        }
    }
}
