using WinForge.Core.Apps;

namespace WinForge.Platform.Windows.Apps;

internal interface IWinGetCatalogClient
{
    Task<WinGetCatalogSnapshot> QueryAsync(IReadOnlyList<string> packageIds, CancellationToken cancellationToken);
}

/// <summary>Bounds the caller's wait even if an underlying synchronous COM/RPC call is slow.</summary>
public sealed class WindowsWinGetCatalogProvider : IWinGetCatalogProvider
{
    private readonly IWinGetCatalogClient _client;
    private readonly TimeSpan _timeout;
    private int _active;

    public WindowsWinGetCatalogProvider() : this(new WinGetComCatalogClient(), TimeSpan.FromSeconds(60)) { }

    internal WindowsWinGetCatalogProvider(IWinGetCatalogClient client, TimeSpan timeout)
    {
        _client = client;
        _timeout = timeout;
    }

    public async Task<WinGetCatalogSnapshot> QueryAsync(IReadOnlyList<string> packageIds, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(packageIds);
        var ids = packageIds.ToArray();
        if (Interlocked.CompareExchange(ref _active, 1, 0) != 0)
            return Failure(CatalogAvailability.Unavailable, "Busy", "A previous WinGet query is still finishing.");

        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        var token = timeout.Token;
        var worker = Task.Run(() => _client.QueryAsync(ids, token), token);
        _ = worker.ContinueWith(completed =>
        {
            _ = completed.Exception; // Observe faults even when the caller has already canceled/timed out.
            timeout.Dispose();
            Interlocked.Exchange(ref _active, 0);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try { return await worker.WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failure(CatalogAvailability.TimedOut, "Timeout", "WinGet catalog query exceeded its time limit; no update conclusion was made.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return Failure(CatalogAvailability.Unavailable, "ApiUnavailable", "The WinGet COM API is unavailable or incompatible. No repair or installation was attempted.", ex.HResult);
        }
    }

    private static WinGetCatalogSnapshot Failure(CatalogAvailability status, string code, string message, int? error = null) =>
        new(status, [], [new(code, message, ErrorCode: error)], DateTimeOffset.UtcNow);
}
