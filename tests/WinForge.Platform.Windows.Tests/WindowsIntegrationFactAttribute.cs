using System.Security.Principal;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace WinForge.Platform.Windows.Tests;

/// <summary>
/// Custom xUnit fact attribute that skips the test unless running on Windows and
/// the <c>WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS</c> environment variable is explicitly set to <c>"1"</c>.
/// Intended for read-only integration tests that do not perform destructive or elevated mutations.
/// </summary>
public sealed class WindowsIntegrationFactAttribute : FactAttribute
{
    public const string IntegrationEnvVar = "WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS";

    public WindowsIntegrationFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Windows integration test requires Windows operating system.";
        }
        else if (Environment.GetEnvironmentVariable(IntegrationEnvVar) != "1")
        {
            Skip = $"Windows integration tests are disabled by default. Set {IntegrationEnvVar}=1 to run.";
        }
    }
}

/// <summary>
/// Custom xUnit fact attribute for Windows integration tests that perform mutations requiring administrative privileges.
/// - When WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS is not "1": Skipped (default test runs).
/// - When WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS is "1" but process is NOT elevated: Skipped (avoids false-positive PASS on Access Denied).
/// - When WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS is "1" and process IS elevated: Executes the full mutation, verification, and cleanup.
/// </summary>
public sealed class WindowsMutatingIntegrationFactAttribute : FactAttribute
{
    public const string IntegrationEnvVar = "WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS";

    public WindowsMutatingIntegrationFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Windows integration test requires Windows operating system.";
        }
        else if (Environment.GetEnvironmentVariable(IntegrationEnvVar) != "1")
        {
            Skip = $"Windows integration tests are disabled by default. Set {IntegrationEnvVar}=1 to run.";
        }
        else if (!IsProcessElevated())
        {
            Skip = "Mutating Windows integration tests require administrator privileges. Run from an elevated session.";
        }
    }

    public static bool IsProcessElevated()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Custom xUnit theory attribute that skips the test unless running on Windows and
/// the <c>WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS</c> environment variable is explicitly set to <c>"1"</c>.
/// </summary>
public sealed class WindowsIntegrationTheoryAttribute : TheoryAttribute
{
    public const string IntegrationEnvVar = "WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS";

    public WindowsIntegrationTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Windows integration test requires Windows operating system.";
        }
        else if (Environment.GetEnvironmentVariable(IntegrationEnvVar) != "1")
        {
            Skip = $"Windows integration tests are disabled by default. Set {IntegrationEnvVar}=1 to run.";
        }
    }
}
