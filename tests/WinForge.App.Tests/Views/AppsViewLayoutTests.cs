using System.IO;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;
using WinForge.App.Tests.Fakes;
using WinForge.App.ViewModels;
using WinForge.App.Views;
using WinForge.Core.Apps;
using WinForge.Modules.Apps;
using WinForge.Platform.Windows.Apps;

namespace WinForge.App.Tests.Views;

public sealed class AppsViewLayoutTests
{
    private static readonly DateTimeOffset Timestamp = new(2026, 12, 7, 13, 0, 0, TimeSpan.Zero);
    private static readonly PackageSourceIdentity OfficialSource = new(
        "Microsoft.Winget.Source_8wekyb3d8bbwe",
        "winget",
        "Microsoft.PreIndexed.Package");

    // Representative content-area sizes in WPF Device-Independent Units (DIPs):
    // - 954x721  : 1180x760 window @ 100% DPI (matches captured baseline ui-tree.txt)
    // - 1054x681 : 1280x720 window @ 100% DPI
    // - 1694x1041: 1920x1080 maximized window @ 100% DPI
    // - 798x537  : 1280x720 physical pixels @ 125% DPI (1024x576 DIP window minus 210 sidebar / 39 chrome)
    // - 1310x825 : 1920x1080 physical pixels @ 125% DPI (1536x864 DIP window minus 210 sidebar / 39 chrome)
    public static IEnumerable<object[]> RepresentativeViewportSizes()
    {
        yield return [954d, 721d, "1180x760 @ 100% DPI"];
        yield return [1054d, 681d, "1280x720 @ 100% DPI"];
        yield return [1694d, 1041d, "1920x1080 @ 100% DPI"];
        yield return [798d, 537d, "1280x720 @ 125% DPI"];
        yield return [1310d, 825d, "1920x1080 @ 125% DPI"];
    }

    [Theory]
    [MemberData(nameof(RepresentativeViewportSizes))]
    public void PackageBuilder_RegionsNeverOverlap_DataGridBounded_AndControlsScrollReachable(
        double viewportWidth, double viewportHeight, string _)
    {
        RunOnStaThread(() =>
        {
            var (appsVm, fs) = CreatePopulatedScenarioAsync(simulateCollision: true).GetAwaiter().GetResult();
            using (fs)
            {
                appsVm.ShowPackageBuilderCommand.Execute(null);

                var view = CreateArrangedView(appsVm, viewportWidth, viewportHeight);

                var localPanel = FindRequiredByName<FrameworkElement>(view, "LocalInventoryPanel");
                var importedPanel = FindRequiredByName<FrameworkElement>(view, "ImportedInventoryPanel");
                var scrollViewer = FindRequiredByName<ScrollViewer>(view, "Apps_PackageBuilder_ScrollViewer");
                var configCard = FindRequiredByName<FrameworkElement>(view, "PackageBuilderConfigCard");
                var statusCard = FindRequiredByName<FrameworkElement>(view, "PackageBuilderStatusCard");
                var packagesGrid = FindRequiredByName<DataGrid>(view, "Apps_PackageBuilder_PackagesDataGrid");
                var verificationExpander = FindRequiredByName<Expander>(view, "Apps_PackageVerificationExpander");
                var safetyNotice = FindRequiredByName<TextBlock>(view, "Apps_PackageBuilder_SafetyNoticeText");
                var dryRunButton = FindRequiredByAutomationId<Button>(view, "Apps_Deployment_DryRunButton");
                var executeButton = FindRequiredByAutomationId<Button>(view, "Apps_Deployment_ExecuteButton");

                // 1. Mutually exclusive panels (UI-01)
                Assert.Equal(Visibility.Collapsed, localPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, importedPanel.Visibility);
                Assert.Equal(Visibility.Visible, scrollViewer.Visibility);
                Assert.Equal(0, localPanel.ActualHeight);
                Assert.Equal(0, importedPanel.ActualHeight);

                // 2. Collapsed Verification Expander: strict vertical ordering, bounded DataGrid height (UI-03, UI-04)
                verificationExpander.IsExpanded = false;
                Layout(view, viewportWidth, viewportHeight);
                AssertSequentialNonOverlappingInScrollContent(
                    scrollViewer, configCard, statusCard, packagesGrid, verificationExpander, safetyNotice);
                Assert.InRange(packagesGrid.ActualHeight, 159.5, 280.5);

                // 3. Expanded Verification Expander: DataGrid NEVER collapses to 0px and NEVER overlaps Expander (UI-02, UI-03)
                verificationExpander.IsExpanded = true;
                Layout(view, viewportWidth, viewportHeight);
                AssertSequentialNonOverlappingInScrollContent(
                    scrollViewer, configCard, statusCard, packagesGrid, verificationExpander, safetyNotice);
                Assert.InRange(packagesGrid.ActualHeight, 159.5, 280.5);

                // 4. Scroll reachability: bottom controls (DryRun, Execute, SafetyNotice) are reachable inside ScrollViewer viewport
                if (scrollViewer.ScrollableHeight > 0)
                {
                    scrollViewer.ScrollToVerticalOffset(scrollViewer.ScrollableHeight);
                    Layout(view, viewportWidth, viewportHeight);
                }

                Rect viewportRect = new(0, 0, scrollViewer.ViewportWidth, scrollViewer.ViewportHeight);
                AssertElementWithinViewport(scrollViewer, dryRunButton, viewportRect);
                AssertElementWithinViewport(scrollViewer, executeButton, viewportRect);
                AssertElementWithinViewport(scrollViewer, safetyNotice, viewportRect);

                // 5. Fail-closed deployment execution invariant
                Assert.False(executeButton.IsEnabled);
                Assert.False(appsVm.PackageBuilder.IsDeploymentExecutionEnabled);
                Assert.False(appsVm.PackageBuilder.CanApplyDeployment);
                Assert.False(appsVm.PackageBuilder.ExecuteOfflineDeploymentCommand.CanExecute(null));
            }

            Assert.False(Directory.Exists(fs.TempRoot));
        });
    }

    [Theory]
    [MemberData(nameof(RepresentativeViewportSizes))]
    public void LocalAndImportedPanels_WithExpandedBottomDrawers_NeverClipOrOverlapAcrossViewports(
        double viewportWidth, double viewportHeight, string _)
    {
        RunOnStaThread(() =>
        {
            var (appsVm, fs) = CreatePopulatedScenarioAsync(simulateCollision: false).GetAwaiter().GetResult();
            using (fs)
            {
                var view = CreateArrangedView(appsVm, viewportWidth, viewportHeight);

                var localPanel = FindRequiredByName<FrameworkElement>(view, "LocalInventoryPanel");
                var importedPanel = FindRequiredByName<FrameworkElement>(view, "ImportedInventoryPanel");
                var localGrid = FindRequiredByAutomationId<DataGrid>(view, "Apps_LocalDataGrid");
                var importedGrid = FindRequiredByAutomationId<DataGrid>(view, "Apps_ImportedDataGrid");
                var localDrawer = FindRequiredByName<ScrollViewer>(view, "Apps_LocalBottomScrollViewer");
                var importedDrawer = FindRequiredByName<ScrollViewer>(view, "Apps_ImportedBottomScrollViewer");
                var localDetails = FindRequiredByAutomationId<Expander>(view, "Apps_LocalDetailsExpander");
                var catalogExpander = FindRequiredByAutomationId<Expander>(view, "Apps_WinGetCatalogExpander");
                var importedDetails = FindRequiredByAutomationId<Expander>(view, "Apps_ImportedDetailsExpander");

                // Local inventory mode with BOTH bottom expanders expanded
                appsVm.ShowLocalInventoryCommand.Execute(null);
                localDetails.IsExpanded = true;
                catalogExpander.IsExpanded = true;
                Layout(view, viewportWidth, viewportHeight);

                Assert.True(localGrid.EnableRowVirtualization);
                double expectedMinLocalGridHeight = viewportHeight >= 681 ? 150 : 72;
                Assert.True(
                    localGrid.ActualHeight >= expectedMinLocalGridHeight,
                    $"Expected Local DataGrid height >= {expectedMinLocalGridHeight} at {viewportWidth}x{viewportHeight}, got {localGrid.ActualHeight:F1}");
                AssertDrawerBelowGridWithinPanel(localPanel, localGrid, localDrawer, "LocalInventoryPanel");

                // Imported inventory mode with Registration details expanded
                appsVm.ShowImportedInventoryCommand.Execute(null);
                importedDetails.IsExpanded = true;
                Layout(view, viewportWidth, viewportHeight);

                Assert.True(importedGrid.EnableRowVirtualization);
                double expectedMinImportedGridHeight = viewportHeight >= 681 ? 150 : 72;
                Assert.True(
                    importedGrid.ActualHeight >= expectedMinImportedGridHeight,
                    $"Expected Imported DataGrid height >= {expectedMinImportedGridHeight} at {viewportWidth}x{viewportHeight}, got {importedGrid.ActualHeight:F1}");
                AssertDrawerBelowGridWithinPanel(importedPanel, importedGrid, importedDrawer, "ImportedInventoryPanel");
            }

            Assert.False(Directory.Exists(fs.TempRoot));
        });
    }

    [Fact]
    public void ModeTransitions_LocalImportedAndPackageBuilder_AreMutuallyExclusive_AndPreserveTargetOsSemantics()
    {
        RunOnStaThread(() =>
        {
            var (appsVm, fs) = CreatePopulatedScenarioAsync(simulateCollision: false).GetAwaiter().GetResult();
            using (fs)
            {
                var view = CreateArrangedView(appsVm, 1054, 681);

                var localPanel = FindRequiredByName<FrameworkElement>(view, "LocalInventoryPanel");
                var importedPanel = FindRequiredByName<FrameworkElement>(view, "ImportedInventoryPanel");
                var pbScroll = FindRequiredByName<ScrollViewer>(view, "Apps_PackageBuilder_ScrollViewer");
                var localGrid = FindRequiredByAutomationId<DataGrid>(view, "Apps_LocalDataGrid");
                var importedGrid = FindRequiredByAutomationId<DataGrid>(view, "Apps_ImportedDataGrid");
                var localDetails = FindRequiredByAutomationId<Expander>(view, "Apps_LocalDetailsExpander");
                var catalogExpander = FindRequiredByAutomationId<Expander>(view, "Apps_WinGetCatalogExpander");
                var importedDetails = FindRequiredByAutomationId<Expander>(view, "Apps_ImportedDetailsExpander");
                var targetOsBox = FindRequiredByAutomationId<TextBox>(view, "Apps_PackageBuilder_TargetOsVersionTextBox");

                // Local inventory mode (even with both expanders expanded, local grid retains usable height)
                appsVm.ShowLocalInventoryCommand.Execute(null);
                localDetails.IsExpanded = true;
                catalogExpander.IsExpanded = true;
                Layout(view, 954, 721);

                Assert.Equal(Visibility.Visible, localPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, importedPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, pbScroll.Visibility);
                Assert.Equal(0, importedPanel.ActualHeight);
                Assert.Equal(0, pbScroll.ActualHeight);
                Assert.True(localGrid.ActualHeight >= 150, $"Expected Local DataGrid height >= 150, got {localGrid.ActualHeight}");

                // Imported inventory mode (remote snapshot reports Windows 10.0.26200.0 x64)
                appsVm.ShowImportedInventoryCommand.Execute(null);
                importedDetails.IsExpanded = true;
                Layout(view, 954, 721);

                Assert.Equal(Visibility.Collapsed, localPanel.Visibility);
                Assert.Equal(Visibility.Visible, importedPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, pbScroll.Visibility);
                Assert.Equal(0, localPanel.ActualHeight);
                Assert.Equal(0, pbScroll.ActualHeight);
                Assert.True(importedGrid.ActualHeight >= 150, $"Expected Imported DataGrid height >= 150, got {importedGrid.ActualHeight}");
                Assert.Contains("10.0.26200.0", appsVm.ImportedTargetText);

                // Switch to Package Builder: UI-06 operator-controlled TargetOsVersion remains 10.0.19045.0 (not silently overwritten)
                appsVm.ShowPackageBuilderCommand.Execute(null);
                Layout(view, 1694, 1041);

                Assert.Equal(Visibility.Collapsed, localPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, importedPanel.Visibility);
                Assert.Equal(Visibility.Visible, pbScroll.Visibility);
                Assert.Equal("10.0.19045.0", appsVm.PackageBuilder.TargetOsVersion);
                Assert.Equal("10.0.19045.0", targetOsBox.Text);
            }

            Assert.False(Directory.Exists(fs.TempRoot));
        });
    }

    [Fact]
    public void AnalysisFailure_BuildSuccess_OutputCollision_AndLongWarnings_LayOutCleanlyWithoutOverlap()
    {
        RunOnStaThread(() =>
        {
            // 1. Empty selection / analysis failure
            var (failVm, failFs) = CreateScenarioWithCustomOutcomeAsync(analysisFailure: true, simulateCollision: false).GetAwaiter().GetResult();
            using (failFs)
            {
                failVm.ShowPackageBuilderCommand.Execute(null);
                var failView = CreateArrangedView(failVm, 954, 721);
                var failError = FindRequiredByAutomationId<TextBlock>(failView, "Apps_PackageBuilder_ErrorText");
                Assert.True(failVm.PackageBuilder.HasError);
                Assert.Contains("CatalogResolutionFailed", failError.Text);
                Assert.True(failError.ActualHeight > 0);
            }

            Assert.False(Directory.Exists(failFs.TempRoot));

            // 2. Simulated build success with long warnings/notices
            var (okVm, okFs) = CreatePopulatedScenarioAsync(simulateCollision: false).GetAwaiter().GetResult();
            using (okFs)
            {
                okVm.ShowPackageBuilderCommand.Execute(null);
                var okView = CreateArrangedView(okVm, 1054, 681);
                var completionText = FindRequiredByAutomationId<TextBlock>(okView, "Apps_PackageBuilder_CompletionText");
                Assert.True(okVm.PackageBuilder.HasCompletedOutput);
                Assert.Equal(OfflineDeploymentPackageSchema.CompletionNotice, completionText.Text);
                Assert.True(completionText.ActualHeight > 0);
                AssertSequentialNonOverlappingInScrollContent(
                    FindRequiredByName<ScrollViewer>(okView, "Apps_PackageBuilder_ScrollViewer"),
                    FindRequiredByName<FrameworkElement>(okView, "PackageBuilderConfigCard"),
                    FindRequiredByName<FrameworkElement>(okView, "PackageBuilderStatusCard"),
                    FindRequiredByName<DataGrid>(okView, "Apps_PackageBuilder_PackagesDataGrid"),
                    FindRequiredByName<Expander>(okView, "Apps_PackageVerificationExpander"),
                    FindRequiredByName<TextBlock>(okView, "Apps_PackageBuilder_SafetyNoticeText"));
            }

            Assert.False(Directory.Exists(okFs.TempRoot));

            // 3. Simulated OutputCollision preserves overwrite protection & clearly explains no overwrite occurred
            var (colVm, colFs) = CreatePopulatedScenarioAsync(simulateCollision: true).GetAwaiter().GetResult();
            using (colFs)
            {
                colVm.ShowPackageBuilderCommand.Execute(null);
                var colView = CreateArrangedView(colVm, 954, 721);
                var statusText = FindRequiredByAutomationId<TextBlock>(colView, "Apps_PackageBuilder_StatusText");
                var errorText = FindRequiredByAutomationId<TextBlock>(colView, "Apps_PackageBuilder_ErrorText");
                Assert.False(colVm.PackageBuilder.HasCompletedOutput);
                Assert.True(colVm.PackageBuilder.HasError);
                Assert.Contains("OutputCollision", errorText.Text);
                Assert.Contains("no files overwritten", statusText.Text, StringComparison.OrdinalIgnoreCase);
                Assert.False(colVm.PackageBuilder.HasFailedPackages);
            }

            Assert.False(Directory.Exists(colFs.TempRoot));
        });
    }

    [Theory]
    [InlineData(954d, 721d)]
    [InlineData(798d, 537d)]
    public void PopulatedVerificationAndDryRunResults_InExpandedExpander_NeverOverlapAndStayScrollReachable(
        double viewportWidth, double viewportHeight)
    {
        RunOnStaThread(() =>
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "WinForgeAppsLayoutVerify_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                using var rsa = RSA.Create(2048);
                var keyEntry = InMemoryRsaSigningKey.CreateFromRsa(
                    rsa,
                    "WinForge Layout Test Signer",
                    notBeforeUtc: Timestamp.AddDays(-1),
                    notAfterUtc: Timestamp.AddDays(30));
                var signer = new WindowsPackageSigner([keyEntry], () => Timestamp);
                var policy = new SingleTrustedPolicyProvider(new TrustedSignerEntry(
                    keyEntry.Identity.KeyId,
                    keyEntry.Identity.PublicKeySpkiBase64,
                    keyEntry.Identity.DisplayName,
                    keyEntry.Identity.NotBeforeUtc,
                    keyEntry.Identity.NotAfterUtc));
                var verifier = new OfflinePackageVerificationService(
                    policy,
                    signer,
                    authenticodeInspector: new FixedAuthenticodeInspector(InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown),
                    utcNowProvider: () => Timestamp,
                    verifiedFileSystem: new WindowsVerifiedPackageFileSystem());
                var planner = new OfflineDeploymentPlanningService(
                    new OfflineDeploymentSecurityPreflight(verifier, new PassingPolicySecurityInspector()),
                    new ApprovedInstallerRecipeRegistry(),
                    () => Timestamp);

                string pkgDir = CreateSignedSyntheticPackage(tempRoot, "Signed7ZipLayout", "7zip.7zip", "7-Zip", "24.08", "msi", "7z.msi");
                var signResult = verifier.SignPreparedPackageAsync(pkgDir, keyEntry.Identity.KeyId).GetAwaiter().GetResult();
                Assert.True(signResult.IsSuccess);

                var (appsVm, fs) = CreateScenarioWithCustomOutcomeAsync(
                    analysisFailure: false,
                    simulateCollision: false,
                    verificationService: verifier,
                    deploymentPlanningService: planner).GetAwaiter().GetResult();
                using (fs)
                {
                    appsVm.PackageBuilder.VerificationPackagePath = pkgDir;
                    var verifyResult = appsVm.PackageBuilder.VerifyPackageAsync().GetAwaiter().GetResult();
                    var dryRunPlan = appsVm.PackageBuilder.PlanOfflineDeploymentDryRunAsync().GetAwaiter().GetResult();

                    Assert.NotNull(verifyResult);
                    Assert.NotNull(dryRunPlan);
                    Assert.True(appsVm.PackageBuilder.HasVerificationResult);
                    Assert.True(appsVm.PackageBuilder.HasDryRunPlan);
                    Assert.Single(appsVm.PackageBuilder.DryRunItems);

                    appsVm.ShowPackageBuilderCommand.Execute(null);
                    var view = CreateArrangedView(appsVm, viewportWidth, viewportHeight);

                    var scrollViewer = FindRequiredByName<ScrollViewer>(view, "Apps_PackageBuilder_ScrollViewer");
                    var configCard = FindRequiredByName<FrameworkElement>(view, "PackageBuilderConfigCard");
                    var statusCard = FindRequiredByName<FrameworkElement>(view, "PackageBuilderStatusCard");
                    var packagesGrid = FindRequiredByName<DataGrid>(view, "Apps_PackageBuilder_PackagesDataGrid");
                    var verificationExpander = FindRequiredByName<Expander>(view, "Apps_PackageVerificationExpander");
                    var dryRunGrid = FindRequiredByAutomationId<DataGrid>(view, "Apps_Deployment_DryRunDataGrid");
                    var dryRunButton = FindRequiredByAutomationId<Button>(view, "Apps_Deployment_DryRunButton");
                    var executeButton = FindRequiredByAutomationId<Button>(view, "Apps_Deployment_ExecuteButton");
                    var safetyNotice = FindRequiredByName<TextBlock>(view, "Apps_PackageBuilder_SafetyNoticeText");

                    verificationExpander.IsExpanded = true;
                    Layout(view, viewportWidth, viewportHeight);

                    AssertSequentialNonOverlappingInScrollContent(
                        scrollViewer, configCard, statusCard, packagesGrid, verificationExpander, safetyNotice);
                    Assert.InRange(packagesGrid.ActualHeight, 159.5, 280.5);
                    Assert.InRange(dryRunGrid.ActualHeight, 40.0, 220.5);

                    // Scroll down and verify DryRunDataGrid, DryRun/Execute buttons, and SafetyNotice are reachable inside viewport
                    if (scrollViewer.ScrollableHeight > 0)
                    {
                        scrollViewer.ScrollToVerticalOffset(scrollViewer.ScrollableHeight);
                        Layout(view, viewportWidth, viewportHeight);
                    }

                    Rect viewportRect = new(0, 0, scrollViewer.ViewportWidth, scrollViewer.ViewportHeight);
                    AssertElementWithinViewport(scrollViewer, dryRunButton, viewportRect);
                    AssertElementWithinViewport(scrollViewer, executeButton, viewportRect);
                    AssertElementWithinViewport(scrollViewer, safetyNotice, viewportRect);
                    Assert.False(executeButton.IsEnabled);

                    // Scroll directly to dryRunGrid to confirm it can be brought fully into viewport
                    Rect gridBoundsInContent = dryRunGrid.TransformToAncestor((Visual)scrollViewer.Content)
                        .TransformBounds(new Rect(0, 0, dryRunGrid.ActualWidth, dryRunGrid.ActualHeight));
                    scrollViewer.ScrollToVerticalOffset(Math.Max(0, gridBoundsInContent.Top - 16));
                    Layout(view, viewportWidth, viewportHeight);
                    AssertElementWithinViewport(scrollViewer, dryRunGrid, viewportRect);
                }

                Assert.False(Directory.Exists(fs.TempRoot));
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }

            Assert.False(Directory.Exists(tempRoot));
        });
    }

    [Fact]
    public void AutomationIds_PreservedAndUnique_AndAllButtonStylesMeetWcagContrastAndFocusVisual()
    {
        RunOnStaThread(() =>
        {
            var (appsVm, fs) = CreatePopulatedScenarioAsync(simulateCollision: true).GetAwaiter().GetResult();
            using (fs)
            {
                appsVm.ShowPackageBuilderCommand.Execute(null);
                var view = CreateArrangedView(appsVm, 1180, 760);

                var allIds = CollectAllAutomationIds(view);

                // Zero duplicate WinForge AutomationIds across the entire view (exclude WPF template-internal VerticalScrollBar/HorizontalScrollBar)
                var appsIds = allIds.Where(id => id.StartsWith("Apps_", StringComparison.Ordinal)).ToList();
                var duplicates = appsIds.GroupBy(id => id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
                Assert.Empty(duplicates);

                string[] requiredIds =
                [
                    // Existing preserved AutomationIds
                    "Apps_HeaderTitle",
                    "Apps_ExportButton",
                    "Apps_ImportButton",
                    "Apps_PackageBuilderButton",
                    "Apps_LocalInventoryButton",
                    "Apps_ImportedInventoryButton",
                    "Apps_CloseImportedButton",
                    "Apps_RefreshButton",
                    "Apps_CancelRefreshButton",
                    "Apps_SearchBox",
                    "Apps_ScopeComboBox",
                    "Apps_SortComboBox",
                    "Apps_SortDescendingCheckBox",
                    "Apps_LocalDataGrid",
                    "Apps_ImportedDataGrid",
                    "Apps_PackageBuilder_AnalyzeButton",
                    "Apps_PackageBuilder_BuildButton",
                    "Apps_PackageVerificationExpander",
                    "Apps_PackageBuilder_VerifyButton",
                    "Apps_PackageBuilder_SignButton",
                    "Apps_Deployment_GateNoticeText",
                    "Apps_Deployment_DryRunButton",
                    "Apps_Deployment_ExecuteButton",
                    "Apps_Deployment_StatusText",
                    "Apps_Deployment_DryRunDataGrid",
                    "Apps_Catalog_CheckUpdatesButton",
                    // Newly added stable AutomationIds
                    "Apps_ModeBadgeText",
                    "Apps_LocalInventory_ScrollViewer",
                    "Apps_ImportedInventory_ScrollViewer",
                    "Apps_LocalDetailsExpander",
                    "Apps_ImportedDetailsExpander",
                    "Apps_WinGetCatalogExpander",
                    "Apps_PackageBuilder_ScrollViewer",
                    "Apps_PackageBuilder_PackagesDataGrid",
                    "Apps_PackageBuilder_TargetOsVersionTextBox",
                    "Apps_PackageBuilder_TargetOsHintText",
                    "Apps_PackageBuilder_PlanSummaryText",
                    "Apps_PackageBuilder_StatusText",
                    "Apps_PackageBuilder_ErrorText",
                    "Apps_PackageBuilder_CompletionText",
                    "Apps_PackageBuilder_VerificationStatusText",
                    "Apps_PackageBuilder_SafetyNoticeText"
                ];

                foreach (string id in requiredIds)
                    Assert.Contains(id, allIds);

                // Disable Primary (Analyze, Verify) and Confirm (Build) buttons by clearing selection and verification path
                appsVm.PackageBuilder.ClearSelectionCommand.Execute(null);
                appsVm.PackageBuilder.VerificationPackagePath = "";
                FlushDispatcher();

                // Expand Verification so disabled Verify, Sign & Execute buttons render their templates
                var expander = FindRequiredByName<Expander>(view, "Apps_PackageVerificationExpander");
                expander.IsExpanded = true;
                Layout(view, 1180, 760);

                // Verify ALL THREE button styles (AppsActionButtonStyle, AppsPrimaryButtonStyle, AppsConfirmButtonStyle)
                // meet WCAG AA (>= 4.5:1) disabled contrast AND have explicit high-contrast FocusVisualStyle (UI-05)
                Button[] disabledButtonsAcrossAllThreeStyles =
                [
                    // AppsActionButtonStyle
                    FindRequiredByAutomationId<Button>(view, "Apps_PackageBuilderButton"),
                    FindRequiredByAutomationId<Button>(view, "Apps_PackageBuilder_SignButton"),
                    FindRequiredByAutomationId<Button>(view, "Apps_Deployment_ExecuteButton"),
                    // AppsPrimaryButtonStyle
                    FindRequiredByAutomationId<Button>(view, "Apps_PackageBuilder_AnalyzeButton"),
                    FindRequiredByAutomationId<Button>(view, "Apps_PackageBuilder_VerifyButton"),
                    // AppsConfirmButtonStyle
                    FindRequiredByAutomationId<Button>(view, "Apps_PackageBuilder_BuildButton")
                ];

                var expectedFocusVisual = Assert.IsType<Style>(view.FindResource("AppsButtonFocusVisualStyle"));

                foreach (Button btn in disabledButtonsAcrossAllThreeStyles)
                {
                    Assert.False(btn.IsEnabled, $"Expected '{AutomationProperties.GetAutomationId(btn)}' to be disabled for contrast check.");
                    Assert.Same(expectedFocusVisual, btn.FocusVisualStyle);
                    var border = FindDescendant<Border>(btn, "ButtonBorder");
                    Assert.NotNull(border);
                    var bg = Assert.IsType<SolidColorBrush>(border!.Background).Color;
                    var fg = Assert.IsType<SolidColorBrush>(btn.Foreground).Color;
                    double ratio = ComputeContrastRatio(fg, bg);
                    Assert.True(
                        ratio >= 4.5,
                        $"Disabled button '{AutomationProperties.GetAutomationId(btn)}' contrast {ratio:F2}:1 is below WCAG AA 4.5:1 (fg={fg}, bg={bg}).");
                }
            }

            Assert.False(Directory.Exists(fs.TempRoot));
        });
    }

    [Fact]
    public void SelectedDataGridRows_PreserveCellForegroundInheritance_AndSuppressEmptyTooltips()
    {
        RunOnStaThread(() =>
        {
            var (appsVm, fs) = CreatePopulatedScenarioAsync(simulateCollision: false).GetAwaiter().GetResult();
            using (fs)
            {
                // 1. Local DataGrid selected row foreground inheritance (no hardcoded dark Foreground override)
                appsVm.ShowLocalInventoryCommand.Execute(null);
                var view = CreateArrangedView(appsVm, 1054, 681);
                var localGrid = FindRequiredByAutomationId<DataGrid>(view, "Apps_LocalDataGrid");
                localGrid.SelectedIndex = 0;
                Layout(view, 1054, 681);

                var localRow = Assert.IsType<DataGridRow>(localGrid.ItemContainerGenerator.ContainerFromIndex(0));
                localRow.IsSelected = true;
                Layout(view, 1054, 681);
                AssertSelectedRowCellsInheritForegroundAndMeetContrast(localRow);

                // 2. Package Builder DataGrid selected row foreground inheritance & empty WarningsAndErrors tooltip suppression
                appsVm.ShowPackageBuilderCommand.Execute(null);
                Layout(view, 1054, 681);
                var pbGrid = FindRequiredByName<DataGrid>(view, "Apps_PackageBuilder_PackagesDataGrid");
                pbGrid.SelectedIndex = 0;
                Layout(view, 1054, 681);

                var pbRow = Assert.IsType<DataGridRow>(pbGrid.ItemContainerGenerator.ContainerFromIndex(0));
                pbRow.IsSelected = true;
                Layout(view, 1054, 681);
                AssertSelectedRowCellsInheritForegroundAndMeetContrast(pbRow);

                // Verify non-empty WarningsAndErrors exposes matching ToolTip, and empty WarningsAndErrors suppresses ToolTip
                int warningsColumnIndex = pbGrid.Columns
                    .Select((col, idx) => (col, idx))
                    .Single(x => string.Equals(x.col.Header?.ToString(), "Warnings / Errors", StringComparison.Ordinal))
                    .idx;
                var firstItem = Assert.IsType<SelectableOfflinePackageItem>(pbGrid.Items[0]);
                pbGrid.ScrollIntoView(firstItem, pbGrid.Columns[warningsColumnIndex]);
                Layout(view, 1054, 681);

                var cellsPresenter = FindDescendantOfType<DataGridCellsPresenter>(pbRow);
                Assert.NotNull(cellsPresenter);
                var warningsCell = Assert.IsType<DataGridCell>(cellsPresenter!.ItemContainerGenerator.ContainerFromIndex(warningsColumnIndex));
                var warningsText = Assert.IsType<TextBlock>(warningsCell.Content);
                Assert.False(string.IsNullOrEmpty(firstItem.WarningsAndErrors));
                Assert.Equal(firstItem.WarningsAndErrors, warningsText.ToolTip);

                appsVm.PackageBuilder.ClearSelectionCommand.Execute(null);
                FlushDispatcher();
                Layout(view, 1054, 681);
                Assert.Equal(string.Empty, firstItem.WarningsAndErrors);
                Assert.Null(warningsText.ToolTip);
            }

            Assert.False(Directory.Exists(fs.TempRoot));
        });
    }

    [Fact]
    public void NestedDataGridMouseWheel_ForwardsAtBoundary_IgnoresZeroDelta_AndPreservesInnerScrolling()
    {
        RunOnStaThread(() =>
        {
            var (appsVm, fs) = CreateScenarioWithCustomOutcomeAsync(
                analysisFailure: false,
                simulateCollision: false,
                isWebBootstrapInstaller: true).GetAwaiter().GetResult();
            using (fs)
            {
                appsVm.ShowPackageBuilderCommand.Execute(null);
                var view = CreateArrangedView(appsVm, 954, 520);

                var outerScroll = FindRequiredByName<ScrollViewer>(view, "Apps_PackageBuilder_ScrollViewer");
                var packagesGrid = FindRequiredByName<DataGrid>(view, "Apps_PackageBuilder_PackagesDataGrid");
                var verificationExpander = FindRequiredByName<Expander>(view, "Apps_PackageVerificationExpander");
                verificationExpander.IsExpanded = true;
                Layout(view, 954, 520);

                Assert.True(outerScroll.ScrollableHeight > 0);
                Assert.Equal(0, outerScroll.VerticalOffset);

                // 1. Delta == 0 must be ignored cleanly
                var zeroWheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 0)
                {
                    RoutedEvent = UIElement.PreviewMouseWheelEvent,
                    Source = packagesGrid
                };
                packagesGrid.RaiseEvent(zeroWheel);
                Assert.False(zeroWheel.Handled);
                Assert.Equal(0, outerScroll.VerticalOffset);

                // 2. Inner DataGrid ScrollViewer must be genuinely scrollable; scroll to bottom boundary
                var innerScroll = FindDescendantOfType<ScrollViewer>(packagesGrid);
                Assert.NotNull(innerScroll);
                Assert.True(
                    innerScroll!.ScrollableHeight > 0,
                    $"Expected nested DataGrid ScrollViewer to have ScrollableHeight > 0, got {innerScroll.ScrollableHeight:F1}.");

                innerScroll.ScrollToVerticalOffset(innerScroll.ScrollableHeight);
                Layout(view, 954, 520);
                Assert.True(
                    innerScroll.VerticalOffset > 0,
                    $"Expected nested DataGrid ScrollViewer VerticalOffset > 0 at bottom boundary, got {innerScroll.VerticalOffset:F1}.");

                // At bottom boundary, downward wheel forwards to outer ScrollViewer
                var downWheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 1, -120)
                {
                    RoutedEvent = UIElement.PreviewMouseWheelEvent,
                    Source = packagesGrid
                };
                packagesGrid.RaiseEvent(downWheel);
                Layout(view, 954, 520);
                Assert.True(downWheel.Handled);
                Assert.True(outerScroll.VerticalOffset > 0, "Expected outer ScrollViewer to scroll when nested DataGrid is at bottom boundary.");

                // 3. When inner DataGrid CAN scroll upward (VerticalOffset > 0), PreviewMouseWheel must NOT swallow the event
                double outerBefore = outerScroll.VerticalOffset;
                var upWheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 2, 120)
                {
                    RoutedEvent = UIElement.PreviewMouseWheelEvent,
                    Source = packagesGrid
                };
                packagesGrid.RaiseEvent(upWheel);
                Assert.False(upWheel.Handled);
                Assert.Equal(outerBefore, outerScroll.VerticalOffset);
            }

            Assert.False(Directory.Exists(fs.TempRoot));
        });
    }

    [Fact]
    public void CompactViewport798x537_WithBothStatusBanners_ImportedAndLocalDrawersStayUnclippedAndReachable()
    {
        RunOnStaThread(() =>
        {
            const double width = 798d;
            const double height = 537d;

            var (appsVm, fs) = CreatePopulatedScenarioAsync(simulateCollision: false).GetAwaiter().GetResult();
            using (fs)
            {
                Assert.False(string.IsNullOrWhiteSpace(appsVm.ExportStatusMessage));
                Assert.False(string.IsNullOrWhiteSpace(appsVm.ImportStatusMessage));

                var view = CreateArrangedView(appsVm, width, height);

                var importedOuterScroll = FindRequiredByName<ScrollViewer>(view, "Apps_ImportedInventory_ScrollViewer");
                var importedPanel = FindRequiredByName<FrameworkElement>(view, "ImportedInventoryPanel");
                var importedGrid = FindRequiredByAutomationId<DataGrid>(view, "Apps_ImportedDataGrid");
                var importedDrawer = FindRequiredByName<ScrollViewer>(view, "Apps_ImportedBottomScrollViewer");
                var importedDetails = FindRequiredByAutomationId<Expander>(view, "Apps_ImportedDetailsExpander");

                var localOuterScroll = FindRequiredByName<ScrollViewer>(view, "Apps_LocalInventory_ScrollViewer");
                var localPanel = FindRequiredByName<FrameworkElement>(view, "LocalInventoryPanel");
                var localGrid = FindRequiredByAutomationId<DataGrid>(view, "Apps_LocalDataGrid");
                var localDrawer = FindRequiredByName<ScrollViewer>(view, "Apps_LocalBottomScrollViewer");
                var localDetails = FindRequiredByAutomationId<Expander>(view, "Apps_LocalDetailsExpander");
                var catalogExpander = FindRequiredByAutomationId<Expander>(view, "Apps_WinGetCatalogExpander");

                // 1. ImportedInventoryPanel at 798x537 with both banners visible (collapsed & expanded)
                appsVm.ShowImportedInventoryCommand.Execute(null);
                foreach (bool expanded in new[] { false, true })
                {
                    importedDetails.IsExpanded = expanded;
                    importedOuterScroll.ScrollToTop();
                    Layout(view, width, height);

                    Assert.True(importedGrid.EnableRowVirtualization);
                    Assert.True(
                        importedGrid.ActualHeight >= 100,
                        $"Expected Imported DataGrid height >= 100 at 798x537 (expanded={expanded}), got {importedGrid.ActualHeight:F1}.");
                    AssertDrawerBelowGridWithinPanel(importedPanel, importedGrid, importedDrawer, $"Imported-798x537-expanded={expanded}");

                    double expectedMinDrawer = expanded ? 85 : 40;
                    Assert.True(
                        importedDrawer.ActualHeight >= expectedMinDrawer,
                        $"Expected Imported bottom drawer height >= {expectedMinDrawer} at 798x537 (expanded={expanded}), got {importedDrawer.ActualHeight:F1}.");

                    Rect outerBounds = importedOuterScroll.TransformToAncestor(view)
                        .TransformBounds(new Rect(0, 0, importedOuterScroll.ActualWidth, importedOuterScroll.ActualHeight));
                    Assert.True(
                        outerBounds.Bottom <= height,
                        $"Expected Apps_ImportedInventory_ScrollViewer bottom ({outerBounds.Bottom:F1}) <= {height:F1}.");

                    if (importedOuterScroll.ScrollableHeight > 0)
                    {
                        importedOuterScroll.ScrollToVerticalOffset(importedOuterScroll.ScrollableHeight);
                        Layout(view, width, height);
                    }

                    Rect viewportRect = new(0, 0, importedOuterScroll.ViewportWidth, importedOuterScroll.ViewportHeight);
                    AssertElementWithinViewport(importedOuterScroll, importedDrawer, viewportRect);
                    var importedHeader = FindDescendantOfType<ToggleButton>(importedDetails);
                    Assert.NotNull(importedHeader);
                    AssertElementWithinViewport(importedOuterScroll, importedHeader!, viewportRect);
                    if (!expanded)
                        AssertElementWithinViewport(importedOuterScroll, importedDetails, viewportRect);
                }

                // 2. LocalInventoryPanel at 798x537 with both banners visible (collapsed & expanded)
                appsVm.ShowLocalInventoryCommand.Execute(null);
                catalogExpander.IsExpanded = false;
                foreach (bool expanded in new[] { false, true })
                {
                    localDetails.IsExpanded = expanded;
                    localOuterScroll.ScrollToTop();
                    Layout(view, width, height);

                    Assert.True(localGrid.EnableRowVirtualization);
                    Assert.True(
                        localGrid.ActualHeight >= 100,
                        $"Expected Local DataGrid height >= 100 at 798x537 (expanded={expanded}), got {localGrid.ActualHeight:F1}.");
                    AssertDrawerBelowGridWithinPanel(localPanel, localGrid, localDrawer, $"Local-798x537-expanded={expanded}");

                    double expectedMinDrawer = expanded ? 85 : 40;
                    Assert.True(
                        localDrawer.ActualHeight >= expectedMinDrawer,
                        $"Expected Local bottom drawer height >= {expectedMinDrawer} at 798x537 (expanded={expanded}), got {localDrawer.ActualHeight:F1}.");

                    Rect outerBounds = localOuterScroll.TransformToAncestor(view)
                        .TransformBounds(new Rect(0, 0, localOuterScroll.ActualWidth, localOuterScroll.ActualHeight));
                    Assert.True(
                        outerBounds.Bottom <= height,
                        $"Expected Apps_LocalInventory_ScrollViewer bottom ({outerBounds.Bottom:F1}) <= {height:F1}.");

                    if (localOuterScroll.ScrollableHeight > 0)
                    {
                        localOuterScroll.ScrollToVerticalOffset(localOuterScroll.ScrollableHeight);
                        Layout(view, width, height);
                    }

                    Rect viewportRect = new(0, 0, localOuterScroll.ViewportWidth, localOuterScroll.ViewportHeight);
                    AssertElementWithinViewport(localOuterScroll, localDrawer, viewportRect);
                    var localHeader = FindDescendantOfType<ToggleButton>(localDetails);
                    Assert.NotNull(localHeader);
                    AssertElementWithinViewport(localOuterScroll, localHeader!, viewportRect);
                    if (!expanded)
                        AssertElementWithinViewport(localOuterScroll, localDetails, viewportRect);
                }
            }

            Assert.False(Directory.Exists(fs.TempRoot));
        });
    }

    [Fact]
    public void EmptyLocalAndEmptyImportedInventories_LayoutCleanlyAtMultipleWindowSizes()
    {
        RunOnStaThread(() =>
        {
            var provider = new FakeInstalledApplicationInventoryProvider();
            var offlineStore = new FakeOfflineInventoryStore();
            var appsVm = new AppsViewModel(
                new InstalledApplicationInventoryService(provider),
                offlineInventoryService: new OfflineInventoryService(offlineStore));
            appsVm.RefreshAsync().GetAwaiter().GetResult();
            appsVm.ExportInventoryAsync(@"C:\Synthetic\empty-inventory.json", allowOverwrite: true).GetAwaiter().GetResult();
            appsVm.ImportInventoryAsync(@"C:\Synthetic\empty-inventory.json").GetAwaiter().GetResult();

            var view = CreateArrangedView(appsVm, 954, 721);
            var localPanel = FindRequiredByName<FrameworkElement>(view, "LocalInventoryPanel");
            var importedPanel = FindRequiredByName<FrameworkElement>(view, "ImportedInventoryPanel");
            var localGrid = FindRequiredByAutomationId<DataGrid>(view, "Apps_LocalDataGrid");
            var importedGrid = FindRequiredByAutomationId<DataGrid>(view, "Apps_ImportedDataGrid");
            var localDrawer = FindRequiredByName<ScrollViewer>(view, "Apps_LocalBottomScrollViewer");
            var importedDrawer = FindRequiredByName<ScrollViewer>(view, "Apps_ImportedBottomScrollViewer");

            // Empty Local inventory across sizes
            appsVm.ShowLocalInventoryCommand.Execute(null);
            Assert.True(appsVm.IsEmpty);
            Layout(view, 954, 721);
            Assert.True(localGrid.ActualHeight >= 150);
            AssertDrawerBelowGridWithinPanel(localPanel, localGrid, localDrawer, "EmptyLocal");

            Layout(view, 1054, 681);
            Assert.True(localGrid.ActualHeight >= 150);
            AssertDrawerBelowGridWithinPanel(localPanel, localGrid, localDrawer, "EmptyLocal-1280x720");

            Layout(view, 1694, 1041);
            Assert.True(localGrid.ActualHeight >= 400);
            AssertDrawerBelowGridWithinPanel(localPanel, localGrid, localDrawer, "EmptyLocal-1920x1080");

            // Empty Imported inventory across sizes
            appsVm.ShowImportedInventoryCommand.Execute(null);
            Assert.True(appsVm.IsImportedEmpty);
            Layout(view, 954, 721);
            Assert.True(importedGrid.ActualHeight >= 150);
            AssertDrawerBelowGridWithinPanel(importedPanel, importedGrid, importedDrawer, "EmptyImported");

            Layout(view, 1054, 681);
            Assert.True(importedGrid.ActualHeight >= 150);
            AssertDrawerBelowGridWithinPanel(importedPanel, importedGrid, importedDrawer, "EmptyImported-1280x720");

            Layout(view, 1694, 1041);
            Assert.True(importedGrid.ActualHeight >= 400);
            AssertDrawerBelowGridWithinPanel(importedPanel, importedGrid, importedDrawer, "EmptyImported-1920x1080");
        });
    }

    private static async Task<(AppsViewModel ViewModel, FakeFileSystem FileSystem)> CreatePopulatedScenarioAsync(bool simulateCollision)
        => await CreateScenarioWithCustomOutcomeAsync(analysisFailure: false, simulateCollision: simulateCollision);

    private static async Task<(AppsViewModel ViewModel, FakeFileSystem FileSystem)> CreateScenarioWithCustomOutcomeAsync(
        bool analysisFailure,
        bool simulateCollision,
        OfflinePackageVerificationService? verificationService = null,
        OfflineDeploymentPlanningService? deploymentPlanningService = null,
        bool isWebBootstrapInstaller = false)
    {
        var localApps = Enumerable.Range(1, 8).Select(i => new InstalledApplication(
            new ApplicationRegistrationIdentity("Windows.UninstallRegistry", $"HKLM\\SOFTWARE\\APP_{i}"),
            $"Sample Application {i}",
            $"{i}.0.0",
            "Contoso",
            i % 2 == 0 ? InstallationScope.CurrentUser : InstallationScope.Machine,
            new InstalledApplicationMetadata(),
            Timestamp)).ToArray();

        var inventoryProvider = new FakeInstalledApplicationInventoryProvider
        {
            Result = new(localApps, [], Timestamp)
        };

        var offlineStore = new FakeOfflineInventoryStore();
        var offlineService = new OfflineInventoryService(offlineStore);

        byte[] payload = Encoding.UTF8.GetBytes("SYNTHETIC-TEST-PAYLOAD");
        string sha = Convert.ToHexStringLower(SHA256.HashData(payload));

        var candidates = CuratedOfflinePackages.Candidates.Select(c => new CatalogPackageResolutionCandidate(
            c.PackageId, c.DisplayName, "Vendor", OfficialSource, "1.2.3",
            PackageArchitecture.X64, PackageArchitecture.X64, "wix", null,
            InstallationScope.Machine, "en-US", "10.0.17763.0", 1024 * 1024, sha,
            false, false, false,
            [],
            Timestamp)).ToArray();

        IOfflinePackageCatalogResolver resolver = analysisFailure
            ? new FailingResolver()
            : new FakeResolver(candidates);

        var fs = new FakeFileSystem(simulateCollision);
        var downloader = new FakeDownloader((req, _) =>
        {
            fs.WriteStagedFile(req.StagingDirectory, $"{req.PackageId}.msi", payload);
            return Task.FromResult(new PackageDownloadAdapterResult(
                PackageDownloadStatus.Downloaded,
                [new StagedInstallerFile($"{req.PackageId}.msi", $"{req.PackageId}.msi", payload.Length, sha)],
                UpstreamExpectedSha256: sha,
                IsWebBootstrapInstaller: isWebBootstrapInstaller ? true : null));
        });

        var builderService = new OfflinePackageBuilderService(resolver, downloader, fs);
        var appsVm = new AppsViewModel(
            new InstalledApplicationInventoryService(inventoryProvider),
            offlineInventoryService: offlineService,
            offlinePackageBuilderService: builderService,
            offlinePackageVerificationService: verificationService,
            offlineDeploymentPlanningService: deploymentPlanningService);

        await appsVm.RefreshAsync();
        await appsVm.ExportInventoryAsync(@"C:\Synthetic\inventory.json", allowOverwrite: true);
        await appsVm.ImportInventoryAsync(@"C:\Synthetic\inventory.json");

        appsVm.PackageBuilder.DestinationPath = @"C:\SyntheticOut";
        await appsVm.PackageBuilder.AnalyzeAsync();
        if (!analysisFailure)
            await appsVm.PackageBuilder.BuildPackageAsync();

        return (appsVm, fs);
    }

    private static string CreateSignedSyntheticPackage(
        string tempRoot,
        string folderName,
        string packageId,
        string displayName,
        string pinnedVersion,
        string installerType,
        string fileName)
    {
        string pkgDir = Path.Combine(tempRoot, folderName);
        string installersDir = Path.Combine(pkgDir, "installers", packageId);
        Directory.CreateDirectory(installersDir);

        byte[] payload = Encoding.UTF8.GetBytes("inert-msi-layout-test-bytes");
        string relPath = $"installers/{packageId}/{fileName}";
        File.WriteAllBytes(Path.Combine(pkgDir, relPath.Replace('/', Path.DirectorySeparatorChar)), payload);
        string sha = Convert.ToHexStringLower(SHA256.HashData(payload));

        var fileRecord = new OfflinePackageFileRecord(
            relPath, fileName, payload.Length, sha, sha,
            ChecksumVerificationStatus.UpstreamHashVerified, "WinGetManifestSha256");

        var entry = new OfflinePackageManifestEntry(
            PackageId: packageId,
            PackageName: displayName,
            Publisher: "Test Publisher",
            Source: OfficialSource,
            PinnedVersion: pinnedVersion,
            TargetArchitecture: "x64",
            ResolvedArchitecture: "x64",
            InstallerType: installerType,
            Scope: InstallationScope.Machine,
            Locale: "en-US",
            MinimumOsVersion: "10.0.0.0",
            Files: [fileRecord],
            Dependencies: [],
            ChecksumVerificationStatus: ChecksumVerificationStatus.UpstreamHashVerified,
            ReadinessStatus: OfflineReadinessStatus.CandidateNotProvenOfflineReady,
            Limitations: [],
            CatalogResolvedAtUtc: Timestamp,
            DownloadedAtUtc: Timestamp);

        var manifest = new OfflineDeploymentPackageManifest(
            OfflineDeploymentPackageSchema.SchemaType,
            OfflineDeploymentPackageSchema.CurrentVersion,
            Timestamp,
            new OfflineInventoryProducer(OfflineInventorySchema.ProducerName, OfflineDeploymentPackageSchema.CurrentVersion),
            PackageTrustStatus.UnsignedManifestNotTrusted,
            OfflineDeploymentPackageSchema.TrustNotice,
            new OfflineInventoryTarget("Windows", "10.0.19045.0", "x64"),
            BundledRuntime: null,
            Packages: [entry]);

        File.WriteAllBytes(
            Path.Combine(pkgDir, OfflineDeploymentPackageSchema.ManifestFileName),
            OfflinePackageBuilderService.SerializeManifestToUtf8Bytes(manifest));
        return pkgDir;
    }

    private static AppsView CreateArrangedView(AppsViewModel vm, double width, double height)
    {
        var view = new AppsView { DataContext = vm };
        Layout(view, width, height);
        return view;
    }

    private static void Layout(UIElement element, double width, double height)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
    }

    private static void FlushDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new DispatcherOperationCallback(_ =>
            {
                frame.Continue = false;
                return null;
            }),
            null);
        Dispatcher.PushFrame(frame);
    }

    private static void AssertDrawerBelowGridWithinPanel(
        FrameworkElement panel,
        DataGrid grid,
        ScrollViewer drawer,
        string contextName)
    {
        Rect gridBounds = grid.TransformToAncestor(panel).TransformBounds(new Rect(0, 0, grid.ActualWidth, grid.ActualHeight));
        Rect drawerBounds = drawer.TransformToAncestor(panel).TransformBounds(new Rect(0, 0, drawer.ActualWidth, drawer.ActualHeight));

        Assert.True(
            drawerBounds.Top >= gridBounds.Bottom - 0.5,
            $"{contextName}: bottom drawer top ({drawerBounds.Top:F1}) overlaps DataGrid bottom ({gridBounds.Bottom:F1}).");
        Assert.True(
            drawerBounds.Bottom <= panel.ActualHeight + 1.0,
            $"{contextName}: bottom drawer bottom ({drawerBounds.Bottom:F1}) clips past panel height ({panel.ActualHeight:F1}).");
    }

    private static void AssertSelectedRowCellsInheritForegroundAndMeetContrast(DataGridRow row)
    {
        var cellsPresenter = FindDescendantOfType<DataGridCellsPresenter>(row);
        Assert.NotNull(cellsPresenter);

        int checkedTextCells = 0;
        for (int i = 0; i < cellsPresenter!.Items.Count; i++)
        {
            if (cellsPresenter.ItemContainerGenerator.ContainerFromIndex(i) is not DataGridCell cell)
                continue;

            TextBlock? textBlock = cell.Content as TextBlock ?? FindDescendantOfType<TextBlock>(cell);
            if (textBlock is null)
                continue;

            checkedTextCells++;
            // Verify TextBlock inherits DataGridCell.Foreground (not overridden by a hardcoded dark brush)
            Assert.Equal(DependencyProperty.UnsetValue, textBlock.ReadLocalValue(TextBlock.ForegroundProperty));
            Assert.Equal(cell.Foreground, textBlock.Foreground);

            if (cell.Foreground is SolidColorBrush fgBrush && cell.Background is SolidColorBrush bgBrush && bgBrush.Color.A == 255)
            {
                double ratio = ComputeContrastRatio(fgBrush.Color, bgBrush.Color);
                Assert.True(
                    ratio >= 4.5,
                    $"Selected DataGrid cell contrast {ratio:F2}:1 is below WCAG AA 4.5:1 (fg={fgBrush.Color}, bg={bgBrush.Color}).");
            }
        }

        Assert.True(checkedTextCells > 0, "Expected at least one text cell in selected DataGridRow.");
    }

    private static void AssertSequentialNonOverlappingInScrollContent(
        ScrollViewer scrollViewer,
        params FrameworkElement[] orderedElements)
    {
        var contentRoot = Assert.IsAssignableFrom<Visual>(scrollViewer.Content);
        double previousBottom = double.NegativeInfinity;
        for (int i = 0; i < orderedElements.Length; i++)
        {
            FrameworkElement current = orderedElements[i];
            Assert.Equal(Visibility.Visible, current.Visibility);
            Assert.True(current.ActualHeight > 0, $"Element '{current.Name}' collapsed to height {current.ActualHeight}.");
            Rect bounds = current.TransformToAncestor(contentRoot).TransformBounds(new Rect(0, 0, current.ActualWidth, current.ActualHeight));
            if (i > 0)
            {
                Assert.True(
                    bounds.Top >= previousBottom - 0.5,
                    $"Overlap detected: '{orderedElements[i - 1].Name}' bottom ({previousBottom:F1}) > '{current.Name}' top ({bounds.Top:F1}).");
            }

            previousBottom = bounds.Bottom;
        }
    }

    private static void AssertElementWithinViewport(ScrollViewer scrollViewer, FrameworkElement target, Rect viewport)
    {
        Assert.Equal(Visibility.Visible, target.Visibility);
        Assert.True(target.ActualHeight > 0, $"Target '{AutomationProperties.GetAutomationId(target)}' has zero height.");
        Rect bounds = target.TransformToAncestor(scrollViewer).TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
        Assert.True(
            bounds.Top >= viewport.Top - 1.0 && bounds.Bottom <= viewport.Bottom + 1.0,
            $"Control '{AutomationProperties.GetAutomationId(target)}' bounds [{bounds.Top:F1}..{bounds.Bottom:F1}] lie outside ScrollViewer viewport [{viewport.Top:F1}..{viewport.Bottom:F1}].");
    }

    private static double ComputeContrastRatio(Color foreground, Color background)
    {
        double l1 = RelativeLuminance(foreground);
        double l2 = RelativeLuminance(background);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    private static double RelativeLuminance(Color c)
    {
        static double Linear(byte channel)
        {
            double s = channel / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }

    private static T FindRequiredByName<T>(FrameworkElement root, string name) where T : FrameworkElement
    {
        T? found = root.FindName(name) as T ?? FindDescendant<T>(root, name);
        Assert.NotNull(found);
        return found!;
    }

    private static T FindRequiredByAutomationId<T>(DependencyObject root, string automationId) where T : DependencyObject
    {
        T? found = FindByAutomationId<T>(root, automationId);
        Assert.NotNull(found);
        return found!;
    }

    private static T? FindByAutomationId<T>(DependencyObject root, string automationId) where T : DependencyObject
    {
        if (root is T match && string.Equals(AutomationProperties.GetAutomationId(root), automationId, StringComparison.Ordinal))
            return match;

        foreach (DependencyObject child in EnumerateChildren(root))
        {
            T? found = FindByAutomationId<T>(child, automationId);
            if (found is not null)
                return found;
        }

        return null;
    }

    private static T? FindDescendant<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        if (root is not (Visual or System.Windows.Media.Media3D.Visual3D))
            return null;

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && string.Equals(match.Name, name, StringComparison.Ordinal))
                return match;

            T? nested = FindDescendant<T>(child, name);
            if (nested is not null)
                return nested;
        }

        return null;
    }

    private static T? FindDescendantOfType<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is not (Visual or System.Windows.Media.Media3D.Visual3D))
            return null;

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                return match;

            T? nested = FindDescendantOfType<T>(child);
            if (nested is not null)
                return nested;
        }

        return null;
    }

    private static List<string> CollectAllAutomationIds(DependencyObject root)
    {
        var visited = new HashSet<DependencyObject>();
        var ids = new List<string>();
        void Walk(DependencyObject node)
        {
            if (!visited.Add(node))
                return;

            string id = AutomationProperties.GetAutomationId(node);
            if (!string.IsNullOrWhiteSpace(id))
                ids.Add(id);

            foreach (DependencyObject child in EnumerateChildren(node))
                Walk(child);
        }

        Walk(root);
        return ids;
    }

    private static IEnumerable<DependencyObject> EnumerateChildren(DependencyObject root)
    {
        if (root is Visual or System.Windows.Media.Media3D.Visual3D)
        {
            int visualCount = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < visualCount; i++)
                yield return VisualTreeHelper.GetChild(root, i);
        }

        foreach (object logical in LogicalTreeHelper.GetChildren(root))
        {
            if (logical is DependencyObject dep)
                yield return dep;
        }
    }

    private static void RunOnStaThread(Action action)
    {
        ExceptionDispatchInfo? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        captured?.Throw();
    }

    private sealed class FixedAuthenticodeInspector(InstallerAuthenticodeStatus status) : IInstallerAuthenticodeInspector
    {
        public Task<InstallerAuthenticodeInspectResult> InspectFileHandleAsync(
            SafeFileHandle fileHandle, string fullFilePath, CancellationToken cancellationToken = default) =>
            InspectFileAsync(fullFilePath, cancellationToken);

        public Task<InstallerAuthenticodeInspectResult> InspectFileAsync(string fullFilePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(new InstallerAuthenticodeInspectResult(status, "WinForge Layout Test Publisher"));
    }

    private sealed class PassingPolicySecurityInspector : ITrustedSignerPolicySecurityInspector
    {
        public Task<TrustedSignerPolicySecurityResult> InspectPolicySecurityAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new TrustedSignerPolicySecurityResult(true, []));
    }

    private sealed class SingleTrustedPolicyProvider(TrustedSignerEntry entry) : ITrustedSignerPolicyProvider
    {
        public Task<TrustedSignerPolicyLoadResult> LoadPolicyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new TrustedSignerPolicyLoadResult(true, "Single", [entry], []));
    }

    private sealed class FakeOfflineInventoryStore : IOfflineInventoryStore
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);

        public OfflineInventoryTarget GetLocalTarget() => new("Windows", "10.0.26200.0", "x64");

        public Task<string> WriteExportFileAsync(
            string destinationPath,
            ReadOnlyMemory<byte> utf8Json,
            bool allowOverwrite = false,
            CancellationToken cancellationToken = default)
        {
            _files[destinationPath] = utf8Json.ToArray();
            return Task.FromResult(destinationPath);
        }

        public Task<byte[]> ReadImportFileAsync(
            string sourcePath,
            long maxBytes,
            CancellationToken cancellationToken = default)
        {
            if (!_files.TryGetValue(sourcePath, out byte[]? bytes))
                throw new FileNotFoundException("Missing", sourcePath);

            return Task.FromResult(bytes.ToArray());
        }
    }

    private sealed class FakeResolver(IReadOnlyList<CatalogPackageResolutionCandidate> candidates) : IOfflinePackageCatalogResolver
    {
        public Task<OfflinePackageCatalogResolutionResult> ResolveAsync(
            IReadOnlyList<string> packageIds,
            PackageArchitecture targetArchitecture,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new OfflinePackageCatalogResolutionResult(
                CatalogAvailability.Available,
                candidates.Where(c => packageIds.Contains(c.PackageId, StringComparer.OrdinalIgnoreCase)).ToArray(),
                [],
                Timestamp));
    }

    private sealed class FailingResolver : IOfflinePackageCatalogResolver
    {
        public Task<OfflinePackageCatalogResolutionResult> ResolveAsync(
            IReadOnlyList<string> packageIds,
            PackageArchitecture targetArchitecture,
            CancellationToken cancellationToken = default) =>
            throw new IOException("Simulated catalog resolution failure.");
    }

    private sealed class FakeDownloader(
        Func<PackageDownloadRequest, CancellationToken, Task<PackageDownloadAdapterResult>> handler) : IOfflinePackageDownloadClient
    {
        public Task<PackageDownloadAdapterResult> DownloadAsync(PackageDownloadRequest request, CancellationToken cancellationToken = default)
            => handler(request, cancellationToken);
    }

    private sealed class FakeFileSystem(bool simulateCollision) : IOfflinePackageFileSystem, IDisposable
    {
        public string TempRoot { get; } = Path.Combine(Path.GetTempPath(), "WinForgeAppsLayoutTest_" + Guid.NewGuid().ToString("N"));

        public TargetVolumeInfo InspectDestinationVolume(string destinationPath) =>
            new(@"C:\", true, true, "NTFS", 64L * 1024 * 1024 * 1024);

        public string CreateStagingDirectory(string prefix)
        {
            string dir = Path.Combine(TempRoot, prefix + "_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        public void DeleteDirectoryIfExists(string directoryPath)
        {
            if (Directory.Exists(directoryPath))
                Directory.Delete(directoryPath, true);
        }

        public void WriteStagedFile(string stagingDir, string fileName, byte[] bytes)
        {
            Directory.CreateDirectory(stagingDir);
            File.WriteAllBytes(Path.Combine(stagingDir, fileName), bytes);
        }

        public Task<StagedFileInspection> InspectAndHashStagedFileAsync(
            string stagingRootDirectory,
            string relativeFilePath,
            CancellationToken cancellationToken = default)
        {
            string full = Path.Combine(stagingRootDirectory, relativeFilePath);
            byte[] bytes = File.ReadAllBytes(full);
            return Task.FromResult(new StagedFileInspection(
                full,
                relativeFilePath,
                Path.GetFileName(full),
                bytes.Length,
                Convert.ToHexStringLower(SHA256.HashData(bytes))));
        }

        public Task<StagedFileInspection> InspectExternalFileAsync(string filePath, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<string> FinalizePackageOutputAsync(
            string stagingPackageRootDirectory,
            string destinationPath,
            string packageFolderName,
            OfflinePackageOutputFormat outputFormat,
            CancellationToken cancellationToken = default)
        {
            if (simulateCollision)
            {
                throw new IOException(
                    $"Output package path '{Path.Combine(destinationPath, packageFolderName)}' already exists.",
                    unchecked((int)0x80070050));
            }

            return Task.FromResult(Path.Combine(destinationPath, packageFolderName));
        }

        public void Dispose()
        {
            if (Directory.Exists(TempRoot))
                Directory.Delete(TempRoot, true);
        }
    }
}
