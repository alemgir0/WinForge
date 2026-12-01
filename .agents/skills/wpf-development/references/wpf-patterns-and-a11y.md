# WPF Patterns, Threading, DPI & Accessibility Reference

## 1. Composition Root & Dependency Injection
- Wire providers -> module services -> ViewModels explicitly in `src/WinForge.App/App.xaml.cs`.
- Inject Core/Module interfaces or services via ViewModel constructors (with `ArgumentNullException.ThrowIfNull`) so `WinForge.App.Tests` can unit-test every ViewModel with deterministic fakes without WPF window instantiation or OS side effects.
- Treat `App.xaml.cs`, `MainWindow.xaml`, `MainWindowViewModel.cs`, and shared ResourceDictionaries as **shared-ownership files** coordinated by the Lead Engineer/Integrator.

## 2. Commands & CanExecute
- Use `RelayCommand` for synchronous UI actions and `AsyncRelayCommand` for asynchronous work.
- Disable destructive or unsupported actions cleanly through `CanExecute` (for example, offline deployment execution remains disabled while `IsDeploymentAuthorized == false`).
- Explicitly raise `CanExecuteChanged` whenever backing state (`IsBusy`, `SelectedItem`, `CanApply`) transitions.
- Avoid `async void` except strictly for WPF UI event handlers, which must wrap logic in `try/catch` and route failures into bounded UI error state.

## 3. Data Binding & Converters
- Prefer strongly typed `d:DataContext="{d:DesignInstance Type=vm:...}"` and explicit `DataType` on `DataTemplate`s.
- Keep value converters pure, stateless, and registered in `Presentation/Converters.cs` or shared ResourceDictionaries.
- Avoid silent binding failures: verify property names match ViewModel properties exactly and raise `OnPropertyChanged` for dependent computed properties.

## 4. Dispatcher, Progress & Cancellation
- Use `IProgress<T>` for incremental progress reporting from long-running module services (e.g., package downloads, verification scans).
- When cancelling a refresh or query, retain the previous valid snapshot and display a clear canceled status rather than clearing good data.
- Dispose any `CancellationTokenSource` owned by a ViewModel when replaced or when navigating away / shutting down.

## 5. DPI, Layout & ResourceDictionaries
- Use device-independent units (DIPs), fluid `Grid` star/auto sizing, `TextWrapping="Wrap"` / `TextTrimming="CharacterEllipsis"`, and `MinWidth`/`MinHeight` rather than brittle fixed pixel coordinates.
- Extract repeated colors, spacing, typography, and control styles into shared `ResourceDictionary` files only once reused across multiple views (avoid speculative theming frameworks).
- Test layout clarity at 100%, 125%, and 150% Windows DPI scaling where feasible.

## 6. AutomationId Naming Convention (WinForge)
Use deterministic PascalCase identifiers prefixed by view/module:
- Navigation items: `Nav_<PageName>` (e.g., `Nav_Printers`, `Nav_Apps`, `Nav_Dashboard`)
- Action buttons: `<Page>_<Action>Button` (e.g., `Apps_RefreshButton`, `Printers_RefreshButton`)
- Search/filter inputs: `<Page>_SearchBox`, `<Page>_ScopeFilter`
- Data views & banners: `<Page>_InventoryList`, `<Page>_StatusBanner`, `<Page>_EmptyState`
