using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Xps;
using WinForge.Core.Printing;

namespace WinForge.Platform.Windows.Printing;

/// <summary>
/// Native Windows provider for A4 diagnostic print validation and XPS job submission using System.Printing.
/// </summary>
public sealed class WindowsPrinterDiagnosticPrintProvider : IPrinterDiagnosticPrintProvider
{
    private const double A4WidthDips = 793.7;   // 210 mm in 1/96 inch
    private const double A4HeightDips = 1122.5; // 297 mm in 1/96 inch

    public Task<DiagnosticPrintValidationResult> ValidateAsync(DiagnosticPrintRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.PrinterName);

        return Task.Run(() => ValidateCore(request, cancellationToken), cancellationToken);
    }

    public async Task<DiagnosticPrintResult> PrintAsync(DiagnosticPrintRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.PrinterName);

        // 1. Re-validate first to obtain driver-validated PrintTicket
        var (validationResult, validatedTicket) = await Task.Run(() => ValidateWithTicket(request, cancellationToken), cancellationToken).ConfigureAwait(false);

        if (!validationResult.IsValid || validatedTicket == null)
        {
            return new DiagnosticPrintResult
            {
                PrinterName = request.PrinterName,
                JobName = "WinForge Diagnostic Probe",
                IsSuccess = false,
                ErrorMessage = "Print ticket validation failed. Job was not submitted.",
                ValidationResult = validationResult
            };
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 2. Build and send single-page XPS document on STA dispatcher thread
        string jobName = $"WinForge A4 Diagnostic ({DateTime.Now:HH:mm:ss})";
        try
        {
            await RunOnStaThreadAsync(() =>
            {
                using var server = new LocalPrintServer();
                using var queue = server.GetPrintQueue(request.PrinterName);

                var fixedDoc = CreateDiagnosticDocument(request, validationResult, jobName);
                var writer = PrintQueue.CreateXpsDocumentWriter(queue);

                writer.Write(fixedDoc.DocumentPaginator, validatedTicket);
            }).ConfigureAwait(false);

            return new DiagnosticPrintResult
            {
                PrinterName = request.PrinterName,
                JobName = jobName,
                IsSuccess = true,
                Timestamp = DateTimeOffset.Now,
                ValidationResult = validationResult
            };
        }
        catch (Exception ex)
        {
            return new DiagnosticPrintResult
            {
                PrinterName = request.PrinterName,
                JobName = jobName,
                IsSuccess = false,
                ErrorMessage = $"Print submission failed: {ex.Message}",
                ValidationResult = validationResult
            };
        }
    }

    private static DiagnosticPrintValidationResult ValidateCore(DiagnosticPrintRequest request, CancellationToken cancellationToken)
    {
        var (result, _) = ValidateWithTicket(request, cancellationToken);
        return result;
    }

    private static (DiagnosticPrintValidationResult Result, PrintTicket? Ticket) ValidateWithTicket(
        DiagnosticPrintRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var warnings = new List<string>();
        try
        {
            using var server = new LocalPrintServer();
            using var queue = server.GetPrintQueue(request.PrinterName);

            var baseTicket = queue.UserPrintTicket ?? queue.DefaultPrintTicket ?? new PrintTicket();

            // Construct requested delta PrintTicket
            var deltaTicket = new PrintTicket
            {
                PageMediaSize = new PageMediaSize(PageMediaSizeName.ISOA4),
                PageOrientation = PageOrientation.Portrait,
                Duplexing = Duplexing.OneSided,
                InputBin = InputBin.AutoSelect,
                PageMediaType = PageMediaType.AutoSelect,
                CopyCount = request.Copies > 0 ? request.Copies : 1
            };

            var valResult = queue.MergeAndValidatePrintTicket(baseTicket, deltaTicket, PrintTicketScope.JobScope);

            var conflictStatus = valResult.ConflictStatus switch
            {
                ConflictStatus.NoConflict => DiagnosticConflictStatus.NoConflict,
                ConflictStatus.ConflictResolved => DiagnosticConflictStatus.ConflictResolved,
                _ => DiagnosticConflictStatus.ValidationFailed
            };

            var validatedTicket = valResult.ValidatedPrintTicket;
            var comparisons = BuildSettingComparisons(request, validatedTicket, warnings);

            var validatedRequest = new DiagnosticPrintRequest
            {
                PrinterName = request.PrinterName,
                Paper = validatedTicket?.PageMediaSize?.PageMediaSizeName?.ToString() ?? "Unknown",
                Orientation = validatedTicket?.PageOrientation switch
                {
                    PageOrientation.Portrait => PrinterOrientation.Portrait,
                    PageOrientation.Landscape => PrinterOrientation.Landscape,
                    _ => PrinterOrientation.Unknown
                },
                Duplex = validatedTicket?.Duplexing switch
                {
                    Duplexing.OneSided => PrinterDuplex.Simplex,
                    Duplexing.TwoSidedLongEdge => PrinterDuplex.Vertical,
                    Duplexing.TwoSidedShortEdge => PrinterDuplex.Horizontal,
                    _ => PrinterDuplex.Unknown
                },
                InputSource = validatedTicket?.InputBin?.ToString(),
                MediaType = validatedTicket?.PageMediaType?.ToString(),
                Copies = validatedTicket?.CopyCount ?? 1
            };

            var validation = new DiagnosticPrintValidationResult
            {
                PrinterName = request.PrinterName,
                IsValid = validatedTicket != null,
                ConflictStatus = conflictStatus,
                Requested = request,
                Validated = validatedRequest,
                SettingComparisons = comparisons,
                ValidationWarnings = warnings
            };

            return (validation, validatedTicket);
        }
        catch (Exception ex)
        {
            warnings.Add($"MergeAndValidatePrintTicket exception: {ex.Message}");

            var failedResult = new DiagnosticPrintValidationResult
            {
                PrinterName = request.PrinterName,
                IsValid = false,
                ConflictStatus = DiagnosticConflictStatus.ValidationFailed,
                Requested = request,
                Validated = null,
                SettingComparisons = Array.Empty<DiagnosticSettingComparison>(),
                ValidationWarnings = warnings
            };

            return (failedResult, null);
        }
    }

    private static IReadOnlyList<DiagnosticSettingComparison> BuildSettingComparisons(
        DiagnosticPrintRequest requested,
        PrintTicket? validated,
        List<string> warnings)
    {
        var list = new List<DiagnosticSettingComparison>();

        if (validated == null)
        {
            return list;
        }

        // 1. Paper Size
        string reqPaper = "ISO A4 (210 × 297 mm)";
        string valPaper = validated.PageMediaSize != null
            ? (validated.PageMediaSize.PageMediaSizeName.HasValue ? validated.PageMediaSize.PageMediaSizeName.Value.ToString() : "Custom Size")
            : "Not Specified";

        bool paperAccepted = validated.PageMediaSize?.PageMediaSizeName == PageMediaSizeName.ISOA4;
        list.Add(new DiagnosticSettingComparison
        {
            SettingName = "Paper Size",
            RequestedValue = reqPaper,
            ValidatedValue = valPaper,
            Status = paperAccepted ? DiagnosticSettingAcceptanceStatus.Accepted : DiagnosticSettingAcceptanceStatus.Modified,
            Notes = paperAccepted ? null : "Driver substituted a different paper size"
        });

        // 2. Orientation
        string reqOrient = "Portrait";
        string valOrient = validated.PageOrientation?.ToString() ?? "Not Specified";
        bool orientAccepted = validated.PageOrientation == PageOrientation.Portrait;
        list.Add(new DiagnosticSettingComparison
        {
            SettingName = "Orientation",
            RequestedValue = reqOrient,
            ValidatedValue = valOrient,
            Status = orientAccepted ? DiagnosticSettingAcceptanceStatus.Accepted : DiagnosticSettingAcceptanceStatus.Modified
        });

        // 3. Duplex Mode
        string reqDuplex = "One-sided (Simplex)";
        string valDuplex = validated.Duplexing?.ToString() ?? "Not Specified";
        bool duplexAccepted = validated.Duplexing == Duplexing.OneSided;
        list.Add(new DiagnosticSettingComparison
        {
            SettingName = "Duplex Mode",
            RequestedValue = reqDuplex,
            ValidatedValue = valDuplex,
            Status = duplexAccepted ? DiagnosticSettingAcceptanceStatus.Accepted : DiagnosticSettingAcceptanceStatus.Modified
        });

        // 4. Input Source / Tray
        string reqBin = "Auto Select";
        string valBin = validated.InputBin?.ToString() ?? "Not Specified / Driver Default";
        var binStatus = DiagnosticSettingAcceptanceStatus.Accepted;
        string? binNotes = null;

        if (validated.InputBin == InputBin.AutoSelect)
        {
            binStatus = DiagnosticSettingAcceptanceStatus.Accepted;
        }
        else if (validated.InputBin.HasValue)
        {
            binStatus = DiagnosticSettingAcceptanceStatus.Modified;
            binNotes = $"Driver specified {validated.InputBin}";
        }
        else
        {
            binStatus = DiagnosticSettingAcceptanceStatus.Unsupported;
            binNotes = "Driver left input bin unspecified (will use queue default)";
        }

        list.Add(new DiagnosticSettingComparison
        {
            SettingName = "Input Source",
            RequestedValue = reqBin,
            ValidatedValue = valBin,
            Status = binStatus,
            Notes = binNotes
        });

        // 5. Media Type
        string reqMedia = "Auto Select";
        string valMedia = validated.PageMediaType?.ToString() ?? "Not Specified / Plain";
        var mediaStatus = DiagnosticSettingAcceptanceStatus.Accepted;
        string? mediaNotes = null;

        if (validated.PageMediaType is PageMediaType.AutoSelect or PageMediaType.Plain)
        {
            mediaStatus = DiagnosticSettingAcceptanceStatus.Accepted;
            if (validated.PageMediaType == PageMediaType.Plain)
            {
                mediaNotes = "Driver mapped AutoSelect to Plain Paper";
            }
        }
        else if (validated.PageMediaType.HasValue)
        {
            mediaStatus = DiagnosticSettingAcceptanceStatus.Modified;
            mediaNotes = $"Driver specified {validated.PageMediaType}";
        }
        else
        {
            mediaStatus = DiagnosticSettingAcceptanceStatus.Unsupported;
            mediaNotes = "Driver left media type unspecified";
        }

        list.Add(new DiagnosticSettingComparison
        {
            SettingName = "Media Type",
            RequestedValue = reqMedia,
            ValidatedValue = valMedia,
            Status = mediaStatus,
            Notes = mediaNotes
        });

        // 6. Copies
        string reqCopies = "1 copy";
        string valCopies = validated.CopyCount.HasValue ? $"{validated.CopyCount.Value} copy" : "1 copy";
        bool copiesAccepted = !validated.CopyCount.HasValue || validated.CopyCount.Value == 1;
        list.Add(new DiagnosticSettingComparison
        {
            SettingName = "Copies",
            RequestedValue = reqCopies,
            ValidatedValue = valCopies,
            Status = copiesAccepted ? DiagnosticSettingAcceptanceStatus.Accepted : DiagnosticSettingAcceptanceStatus.Modified
        });

        return list;
    }

    private static FixedDocument CreateDiagnosticDocument(
        DiagnosticPrintRequest request,
        DiagnosticPrintValidationResult validation,
        string jobName)
    {
        var fixedDoc = new FixedDocument();
        fixedDoc.DocumentPaginator.PageSize = new Size(A4WidthDips, A4HeightDips);

        var pageContent = new PageContent();
        var fixedPage = new FixedPage
        {
            Width = A4WidthDips,
            Height = A4HeightDips,
            Background = Brushes.White
        };

        // Outer border testing mechanical margins (0.375" / 36 DIPs from edge)
        var outerBorder = new Border
        {
            Margin = new Thickness(36),
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(24)
        };

        var rootStack = new StackPanel();

        // Header Title
        rootStack.Children.Add(new TextBlock
        {
            Text = "WinForge A4 Diagnostic Print Probe",
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.Black,
            Margin = new Thickness(0, 0, 0, 4)
        });

        rootStack.Children.Add(new TextBlock
        {
            Text = "Controlled Job-Level Validation Test Page (No printer defaults altered)",
            FontSize = 11,
            Foreground = Brushes.DimGray,
            Margin = new Thickness(0, 0, 0, 16)
        });

        // Printer & Job Info
        var infoStack = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        infoStack.Children.Add(CreateFieldRow("Target Printer:", request.PrinterName));
        infoStack.Children.Add(CreateFieldRow("Job Name:", jobName));
        infoStack.Children.Add(CreateFieldRow("Timestamp:", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
        infoStack.Children.Add(CreateFieldRow("Conflict Status:", validation.ConflictStatus.ToString()));
        rootStack.Children.Add(infoStack);

        // Divider
        rootStack.Children.Add(new Separator { Margin = new Thickness(0, 0, 0, 16), Background = Brushes.LightGray });

        // Settings Comparison Table Header
        rootStack.Children.Add(new TextBlock
        {
            Text = "PrintTicket Setting Validation Results:",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.Black,
            Margin = new Thickness(0, 0, 0, 8)
        });

        var grid = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });

        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddCell(grid, "Setting", 0, 0, FontWeights.Bold);
        AddCell(grid, "Requested", 0, 1, FontWeights.Bold);
        AddCell(grid, "Driver Validated", 0, 2, FontWeights.Bold);
        AddCell(grid, "Status", 0, 3, FontWeights.Bold);

        int rowIndex = 1;
        foreach (var item in validation.SettingComparisons)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddCell(grid, item.SettingName, rowIndex, 0, FontWeights.Normal);
            AddCell(grid, item.RequestedValue, rowIndex, 1, FontWeights.Normal);
            AddCell(grid, item.ValidatedValue, rowIndex, 2, FontWeights.Normal);
            AddCell(grid, item.Status.ToString(), rowIndex, 3, FontWeights.SemiBold);
            rowIndex++;
        }
        rootStack.Children.Add(grid);

        // Divider
        rootStack.Children.Add(new Separator { Margin = new Thickness(0, 0, 0, 16), Background = Brushes.LightGray });

        // Guidance / Diagnostic Instructions
        rootStack.Children.Add(new TextBlock
        {
            Text = "Diagnostic Interpretation Guidance:",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.Black,
            Margin = new Thickness(0, 0, 0, 6)
        });

        rootStack.Children.Add(new TextBlock
        {
            Text = "1. If this page printed immediately without any front-panel confirmation prompt on the printer, the Windows Spooler and Driver communication path correctly accepted the controlled A4 job. Prior mismatch prompts were likely caused by application-specific print overrides.",
            FontSize = 10.5,
            Foreground = Brushes.Black,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6)
        });

        rootStack.Children.Add(new TextBlock
        {
            Text = "2. If the physical printer halted and requested tray or media confirmation on its LCD panel, the issue is on the device hardware/firmware side (e.g. tray guide slider position or physical menu paper settings in Tray 1).",
            FontSize = 10.5,
            Foreground = Brushes.Black,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });

        rootStack.Children.Add(new TextBlock
        {
            Text = "Page Dimension Verification: 210 × 297 mm (A4). Outer border marks 0.375 in (9.5 mm) page margin.",
            FontSize = 9.5,
            FontStyle = FontStyles.Italic,
            Foreground = Brushes.DimGray
        });

        outerBorder.Child = rootStack;
        fixedPage.Children.Add(outerBorder);

        ((System.Windows.Markup.IAddChild)pageContent).AddChild(fixedPage);
        fixedDoc.Pages.Add(pageContent);

        return fixedDoc;
    }

    private static UIElement CreateFieldRow(string label, string value)
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
        stack.Children.Add(new TextBlock { Text = label, Width = 120, FontWeight = FontWeights.SemiBold, FontSize = 11, Foreground = Brushes.DimGray });
        stack.Children.Add(new TextBlock { Text = value, FontSize = 11, Foreground = Brushes.Black });
        return stack;
    }

    private static void AddCell(Grid grid, string text, int row, int col, FontWeight weight)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontWeight = weight,
            FontSize = 10.5,
            Foreground = Brushes.Black,
            Margin = new Thickness(4, 3, 4, 3)
        };
        Grid.SetRow(tb, row);
        Grid.SetColumn(tb, col);
        grid.Children.Add(tb);
    }

    private static Task RunOnStaThreadAsync(Action action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            action();
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try
            {
                action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        return tcs.Task;
    }
}
