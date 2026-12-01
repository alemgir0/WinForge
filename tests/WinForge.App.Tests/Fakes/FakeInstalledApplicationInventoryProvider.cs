using WinForge.Core.Apps;

namespace WinForge.App.Tests.Fakes;

internal sealed class FakeInstalledApplicationInventoryProvider : IInstalledApplicationInventoryProvider
{
    public ApplicationInventoryResult Result { get; set; } = new([], [], DateTimeOffset.UtcNow);
    public Func<CancellationToken, Task<ApplicationInventoryResult>>? Collect { get; set; }
    public int Calls { get; private set; }
    public Task<ApplicationInventoryResult> CollectAsync(CancellationToken cancellationToken = default)
    {
        Calls++;
        return Collect?.Invoke(cancellationToken) ?? Task.FromResult(Result);
    }
}
