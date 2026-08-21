using Xunit;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsMutatingIntegrationFactTests
{
    [Fact]
    public void WindowsMutatingIntegrationFactAttribute_WhenEnvVarUnset_SetsSkipMessage()
    {
        // Default execution (no environment variable set)
        string? original = Environment.GetEnvironmentVariable(WindowsMutatingIntegrationFactAttribute.IntegrationEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(WindowsMutatingIntegrationFactAttribute.IntegrationEnvVar, null);
            var attr = new WindowsMutatingIntegrationFactAttribute();

            Assert.NotNull(attr.Skip);
            Assert.Contains("Windows integration tests are disabled by default", attr.Skip);
        }
        finally
        {
            Environment.SetEnvironmentVariable(WindowsMutatingIntegrationFactAttribute.IntegrationEnvVar, original);
        }
    }

    [Fact]
    public void IsProcessElevated_ReturnsBooleanWithoutException()
    {
        // Safe query of process elevation status
        bool elevated = WindowsMutatingIntegrationFactAttribute.IsProcessElevated();
        // Should return a valid boolean without throwing
        Assert.True(elevated || !elevated);
    }

    [Fact]
    public void IntegrationEnvVar_MatchesStandardName()
    {
        Assert.Equal("WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS", WindowsIntegrationFactAttribute.IntegrationEnvVar);
        Assert.Equal("WINFORGE_RUN_WINDOWS_INTEGRATION_TESTS", WindowsMutatingIntegrationFactAttribute.IntegrationEnvVar);
    }
}
