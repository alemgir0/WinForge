using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace WinForge.Platform.Windows.Tests;

/// <summary>
/// Custom xUnit fact attribute that skips the test unless running on Windows and
/// the <c>WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS</c> environment variable is explicitly set to <c>"1"</c>.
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
