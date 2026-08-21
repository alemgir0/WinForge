using WinForge.Core.Remediation;
using WinForge.Platform.Windows.Printing;

namespace WinForge.Platform.Windows.Tests;

public sealed class VerifiedCleanupResult
{
    public bool Success { get; init; }
    public string ResourceName { get; init; } = string.Empty;
    public bool WasAlreadyAbsent { get; init; }
    public bool DeleteReportedSuccess { get; init; }
    public bool AbsenceVerified { get; init; }
    public int Attempts { get; init; }
    public string? ErrorMessage { get; init; }

    public static VerifiedCleanupResult AlreadyAbsent(string resourceName) =>
        new()
        {
            Success = true,
            ResourceName = resourceName,
            WasAlreadyAbsent = true,
            DeleteReportedSuccess = false,
            AbsenceVerified = true,
            Attempts = 0
        };

    public static VerifiedCleanupResult DeleteFailed(string resourceName, string? errorMessage) =>
        new()
        {
            Success = false,
            ResourceName = resourceName,
            WasAlreadyAbsent = false,
            DeleteReportedSuccess = false,
            AbsenceVerified = false,
            Attempts = 1,
            ErrorMessage = errorMessage ?? "Deletion primitive reported failure."
        };

    public static VerifiedCleanupResult DeletedAndVerified(string resourceName, int attempts) =>
        new()
        {
            Success = true,
            ResourceName = resourceName,
            WasAlreadyAbsent = false,
            DeleteReportedSuccess = true,
            AbsenceVerified = true,
            Attempts = attempts
        };

    public static VerifiedCleanupResult AbsenceVerificationFailed(string resourceName, int attempts, string? details = null) =>
        new()
        {
            Success = false,
            ResourceName = resourceName,
            WasAlreadyAbsent = false,
            DeleteReportedSuccess = true,
            AbsenceVerified = false,
            Attempts = attempts,
            ErrorMessage = details ?? $"Resource '{resourceName}' remained present after deletion reported success and {attempts} verification attempts."
        };
}

public static class WindowsTestCleanupHelper
{
    public const int DefaultMaxAttempts = 5;
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromMilliseconds(200);

    public static async Task<VerifiedCleanupResult> ExecuteVerifiedCleanupCoreAsync(
        string resourceName,
        Func<string, bool> existsCheck,
        Func<string, (bool Success, string? ErrorMessage)> deleteAction,
        int maxAttempts = DefaultMaxAttempts,
        TimeSpan delay = default,
        Func<TimeSpan, CancellationToken, Task>? delayFunc = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(resourceName))
        {
            throw new ArgumentException("Resource name cannot be null or whitespace.", nameof(resourceName));
        }

        ArgumentNullException.ThrowIfNull(existsCheck);
        ArgumentNullException.ThrowIfNull(deleteAction);

        if (maxAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxAttempts), "Max attempts must be at least 1.");
        }

        delayFunc ??= (d, ct) => Task.Delay(d, ct);

        // A. If the test-owned resource is already absent: cleanup succeeds
        if (!existsCheck(resourceName))
        {
            return VerifiedCleanupResult.AlreadyAbsent(resourceName);
        }

        // B. Call the supported deletion primitive for the exact resource
        var (deleteSuccess, deleteError) = deleteAction(resourceName);
        if (!deleteSuccess)
        {
            return VerifiedCleanupResult.DeleteFailed(resourceName, deleteError);
        }

        // C, D, E. Do not treat deletion call alone as proof of cleanup; independently verify absence with bounded retry
        bool stillExists = true;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (attempt > 1 && delay > TimeSpan.Zero)
            {
                await delayFunc(delay, cancellationToken).ConfigureAwait(false);
            }

            stillExists = existsCheck(resourceName);
            if (!stillExists)
            {
                return VerifiedCleanupResult.DeletedAndVerified(resourceName, attempt);
            }
        }

        // F. If the resource remains after the bounded verification period: fail with clear diagnostics
        return VerifiedCleanupResult.AbsenceVerificationFailed(resourceName, maxAttempts);
    }

    /// <summary>
    /// Guaranteed verified cleanup for a test-owned Standard TCP/IP port.
    /// Fails loudly with diagnostic details if the port cannot be cleaned up.
    /// Operates strictly on the exact unique port name supplied.
    /// </summary>
    public static async Task EnsurePortDeletedAsync(
        string portName,
        int maxAttempts = DefaultMaxAttempts,
        TimeSpan? delay = null,
        CancellationToken cancellationToken = default)
    {
        var result = await ExecuteVerifiedCleanupCoreAsync(
            portName,
            WindowsTcpIpPrinterPortCreationProvider.CheckPortExists,
            name =>
            {
                var (success, errorMsg, _, _) = WindowsTcpIpPrinterPortCreationProvider.DeletePortCore(name);
                return (success, errorMsg);
            },
            maxAttempts,
            delay ?? DefaultDelay,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!result.Success)
        {
            throw new InvalidOperationException(
                $"[Test Teardown Failure] Failed to clean up test Standard TCP/IP port '{portName}': {result.ErrorMessage}");
        }
    }

    /// <summary>
    /// Guaranteed verified cleanup for a test-owned printer queue.
    /// Fails loudly with diagnostic details if the queue cannot be cleaned up.
    /// Operates strictly on the exact unique queue name supplied.
    /// </summary>
    public static async Task EnsurePrinterQueueDeletedAsync(
        string queueName,
        int maxAttempts = DefaultMaxAttempts,
        TimeSpan? delay = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(queueName))
        {
            throw new ArgumentException("Queue name cannot be null or whitespace.", nameof(queueName));
        }

        if (!WindowsPrinterQueueCreationProvider.CheckPrinterExists(queueName))
        {
            return;
        }

        var removalProvider = new WindowsPrinterRemovalProvider();
        var plan = await removalProvider.PlanPrinterRemovalAsync(queueName, cancellationToken).ConfigureAwait(false);
        if (!plan.CanApply)
        {
            throw new InvalidOperationException(
                $"[Test Teardown Failure] Cannot plan removal for test printer queue '{queueName}': {plan.Assessment}");
        }

        var removalResult = await removalProvider.ApplyPrinterRemovalAsync(plan, cancellationToken).ConfigureAwait(false);
        if (!removalResult.Success || removalResult.VerificationStatus != RemediationVerificationStatus.Succeeded)
        {
            throw new InvalidOperationException(
                $"[Test Teardown Failure] Failed to remove test printer queue '{queueName}': {removalResult.Message}");
        }

        // Independent absence verification check
        bool queueStillExists = WindowsPrinterQueueCreationProvider.CheckPrinterExists(queueName);
        if (queueStillExists)
        {
            throw new InvalidOperationException(
                $"[Test Teardown Failure] Test printer queue '{queueName}' is still present in Print Spooler after removal.");
        }
    }
}
