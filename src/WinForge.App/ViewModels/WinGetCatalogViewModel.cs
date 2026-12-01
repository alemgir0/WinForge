using WinForge.App.Presentation;
using WinForge.Core.Apps;
using WinForge.Modules.Apps;

namespace WinForge.App.ViewModels;

public sealed class WinGetCatalogViewModel : ObservableObject
{
    private readonly PackageCatalogService _service;
    private readonly Func<ApplicationInventoryResult?> _getInventory;
    private CancellationTokenSource? _cancellation;
    private PackageCatalogCheckResult? _currentResult;
    private IReadOnlyList<PackageResolution> _packages = [];
    private bool _isLoading;
    private bool _offline;
    private string _status = "Catalog has not been queried. Local inventory is available without WinGet or a network connection.";
    private string? _diagnostics;
    private int _inventoryRevision;

    public WinGetCatalogViewModel(PackageCatalogService service, Func<ApplicationInventoryResult?> getInventory)
    {
        _service = service;
        _getInventory = getInventory;
        CheckCommand = new AsyncRelayCommand(() => CheckAsync(), () => !IsLoading && _getInventory() is not null);
        CancelCommand = new RelayCommand(() => _cancellation?.Cancel(), () => IsLoading);
    }

    public AsyncRelayCommand CheckCommand { get; }
    public RelayCommand CancelCommand { get; }
    public PackageCatalogCheckResult? CurrentResult { get => _currentResult; private set => SetField(ref _currentResult, value); }
    public IReadOnlyList<PackageResolution> Packages { get => _packages; private set => SetField(ref _packages, value); }
    public bool IsLoading { get => _isLoading; private set => SetField(ref _isLoading, value); }
    public bool Offline
    {
        get => _offline;
        set
        {
            if (SetField(ref _offline, value))
            {
                Invalidate();
                Status = value ? "Offline mode: no WinGet catalog queries will run. Local inventory remains available." : "Ready to check the WinGet catalog.";
            }
        }
    }
    public string Status { get => _status; private set => SetField(ref _status, value); }
    public string? Diagnostics { get => _diagnostics; private set => SetField(ref _diagnostics, value); }

    public async Task CheckAsync(CancellationToken cancellationToken = default)
    {
        var inventory = _getInventory();
        if (IsLoading || inventory is null) return;
        int revision = _inventoryRevision;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cancellation = cancellation;
        IsLoading = true;
        CurrentResult = null;
        Packages = [];
        Diagnostics = null;
        Status = Offline ? "Offline mode." : "Querying WinGet metadata. Sources may contact the network and refresh local WinGet caches…";
        NotifyCommands();
        try
        {
            var result = await _service.CheckAsync(inventory, Offline, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (revision != _inventoryRevision) return;
            CurrentResult = result;
            Packages = result.Packages;
            Diagnostics = string.Join(Environment.NewLine, result.Diagnostics.Select(d =>
                $"{d.Code}: {d.Message}{(d.ErrorCode.HasValue ? $" (0x{d.ErrorCode:X8})" : "")}"));
            Status = $"WinGet: {result.Availability} · queried {result.QueriedAt.ToLocalTime():g}. Compatibility and offline installation are not evaluated.";
        }
        catch (OperationCanceledException)
        {
            if (revision == _inventoryRevision) Status = "WinGet check canceled. No update conclusion was made.";
        }
        finally
        {
            _cancellation = null;
            IsLoading = false;
            NotifyCommands();
        }
    }

    public void Cancel() => _cancellation?.Cancel();

    public void Invalidate()
    {
        _inventoryRevision++;
        Cancel();
        CurrentResult = null;
        Packages = [];
        Diagnostics = null;
        Status = "Local inventory changed. Check the WinGet catalog again to resolve this snapshot.";
        NotifyCommands();
    }

    public void NotifyCommands()
    {
        CheckCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
    }
}
