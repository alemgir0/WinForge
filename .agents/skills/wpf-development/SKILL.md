---
name: wpf-development
description: >-
  Build and maintain WPF views and ViewModels in WinForge.App (.NET 10 / WPF):
  MVVM without heavy frameworks, commands and CanExecute, manual composition
  root DI, data binding, Dispatcher threading, cancellation, progress,
  accessibility, AutomationId, DPI awareness, ResourceDictionaries, loading/
  empty/error states, and UI virtualization. Use for any WPF UI work; never
  convert WinForge from WPF to WinUI.
---

# WPF Development (WinForge.App)

Preserve WinForge's lightweight, native **.NET 10 / WPF** architecture (`ObservableObject`, `RelayCommand`, `AsyncRelayCommand`, manual composition root in `src/WinForge.App/App.xaml.cs`). Do not introduce Prism, ReactiveUI, CommunityToolkit.Mvvm, or WinUI unless explicitly approved.

## Core Rules

1. **Keep business logic out of code-behind**: Views (`*.xaml.cs`) host only `InitializeComponent()` and strictly view-specific behavior (e.g., focus management, scroll behavior, dialog wiring) when abstraction adds no value.
2. **Never block the WPF Dispatcher thread**: Execute registry, WMI/CIM, WinGet COM, Spooler, filesystem, and cryptographic operations asynchronously off the UI thread. Marshal state updates cleanly back to the UI thread using `await` synchronization context or `Dispatcher.InvokeAsync` (never `Task.Wait()` / `.Result` — deadlocks the STA dispatcher!).
3. **Explicit UI states**: Every async view must model and test distinct **Idle**, **Loading**, **Empty**, **NoMatches** (when filtered), **PartialSuccess**, **Error** (human-readable bounded diagnostic), and **Canceled** (preserving the prior valid snapshot) states.
4. **Cancellation & re-entrancy**: Cancel superseded refreshes via `CancellationTokenSource`, guard concurrent actions via `AsyncRelayCommand` `CanExecute` / `IsBusy` flags, and dispose `CancellationTokenSource` instances cleanly.
5. **Accessibility & UI Automation**:
   - Assign stable, unique `AutomationProperties.AutomationId` values on every navigation item, primary button, filter input, status banner, and list/grid container.
   - Provide `AutomationProperties.Name` for icon-only controls, keyboard `TabIndex`/focus flow, and readable contrast.
6. **Performance & Virtualization**: Enable UI virtualization (`VirtualizingPanel.IsVirtualizing="True"`, `VirtualizingPanel.VirtualizationMode="Recycling"`) on potentially large `ListView`/`DataGrid`/`ItemsControl` collections (e.g., installed applications, audit logs). Avoid placing virtualized lists inside unbounded `ScrollViewer` or `StackPanel` containers that disable virtualization!

For detailed binding, command, DPI, ResourceDictionary, and accessibility checklists, read [references/wpf-patterns-and-a11y.md](references/wpf-patterns-and-a11y.md).
