using Xunit;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsTestCleanupHelperTests
{
    [Fact]
    public async Task ExecuteVerifiedCleanupCoreAsync_WhenResourceAlreadyAbsent_ReturnsSuccessWithoutCallingDelete()
    {
        bool deleteCalled = false;
        string target = "TestPort_Absent";

        var result = await WindowsTestCleanupHelper.ExecuteVerifiedCleanupCoreAsync(
            target,
            existsCheck: name => false,
            deleteAction: name =>
            {
                deleteCalled = true;
                return (true, null);
            });

        Assert.NotNull(result);
        Assert.True(result.Success);
        Assert.True(result.WasAlreadyAbsent);
        Assert.False(result.DeleteReportedSuccess);
        Assert.True(result.AbsenceVerified);
        Assert.Equal(0, result.Attempts);
        Assert.Equal(target, result.ResourceName);
        Assert.False(deleteCalled);
    }

    [Fact]
    public async Task ExecuteVerifiedCleanupCoreAsync_WhenDeleteActionReportsFailure_ReturnsFailureWithDiagnostic()
    {
        string target = "TestPort_FailDelete";
        string expectedError = "Access is denied (Win32 error 5).";

        var result = await WindowsTestCleanupHelper.ExecuteVerifiedCleanupCoreAsync(
            target,
            existsCheck: name => true,
            deleteAction: name => (false, expectedError));

        Assert.NotNull(result);
        Assert.False(result.Success);
        Assert.False(result.WasAlreadyAbsent);
        Assert.False(result.DeleteReportedSuccess);
        Assert.False(result.AbsenceVerified);
        Assert.Equal(target, result.ResourceName);
        Assert.Contains(expectedError, result.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteVerifiedCleanupCoreAsync_WhenDeleteReportsSuccessAndResourceImmediatelyAbsent_ReturnsSuccess()
    {
        string target = "TestPort_ImmediateSuccess";
        bool exists = true;

        var result = await WindowsTestCleanupHelper.ExecuteVerifiedCleanupCoreAsync(
            target,
            existsCheck: name => exists,
            deleteAction: name =>
            {
                exists = false;
                return (true, null);
            },
            maxAttempts: 3);

        Assert.NotNull(result);
        Assert.True(result.Success);
        Assert.False(result.WasAlreadyAbsent);
        Assert.True(result.DeleteReportedSuccess);
        Assert.True(result.AbsenceVerified);
        Assert.Equal(1, result.Attempts);
        Assert.Equal(target, result.ResourceName);
        Assert.Null(result.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteVerifiedCleanupCoreAsync_WhenDeleteReportsSuccessAndResourceDisappearsAfterRetries_ReturnsSuccess()
    {
        string target = "TestPort_DelayedDisappearance";
        int checkCount = 0;
        int delaysCount = 0;

        // checkCount 1 (initial check): exists (true)
        // deleteAction: sets checkCount to 1
        // checkCount 2 (attempt 1 post-delete): still exists (true)
        // checkCount 3 (attempt 2 post-delete): disappeared (false)
        var result = await WindowsTestCleanupHelper.ExecuteVerifiedCleanupCoreAsync(
            target,
            existsCheck: name =>
            {
                checkCount++;
                return checkCount <= 2;
            },
            deleteAction: name => (true, null),
            maxAttempts: 5,
            delay: TimeSpan.FromMilliseconds(10),
            delayFunc: (d, ct) =>
            {
                delaysCount++;
                return Task.CompletedTask;
            });

        Assert.NotNull(result);
        Assert.True(result.Success);
        Assert.True(result.DeleteReportedSuccess);
        Assert.True(result.AbsenceVerified);
        Assert.Equal(2, result.Attempts);
        Assert.Equal(1, delaysCount);
        Assert.Equal(target, result.ResourceName);
    }

    [Fact]
    public async Task ExecuteVerifiedCleanupCoreAsync_WhenDeleteReportsSuccessButResourceRemainsThroughRetryLimit_ReturnsFailure()
    {
        string target = "TestPort_StubbornResource";
        int delaysCount = 0;

        var result = await WindowsTestCleanupHelper.ExecuteVerifiedCleanupCoreAsync(
            target,
            existsCheck: name => true, // never disappears
            deleteAction: name => (true, null),
            maxAttempts: 4,
            delay: TimeSpan.FromMilliseconds(10),
            delayFunc: (d, ct) =>
            {
                delaysCount++;
                return Task.CompletedTask;
            });

        Assert.NotNull(result);
        Assert.False(result.Success);
        Assert.True(result.DeleteReportedSuccess);
        Assert.False(result.AbsenceVerified);
        Assert.Equal(4, result.Attempts);
        Assert.Equal(3, delaysCount); // delays before attempts 2, 3, 4
        Assert.Equal(target, result.ResourceName);
        Assert.Contains(target, result.ErrorMessage);
        Assert.Contains("remained present", result.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteVerifiedCleanupCoreAsync_TargetsOnlyExactSuppliedResourceName()
    {
        var existingResources = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "WinForge_TestPort_ExactA",
            "WinForge_TestPort_ExactB",
            "WinForge_TestPort_ExactC"
        };

        string deletedTarget = string.Empty;

        var result = await WindowsTestCleanupHelper.ExecuteVerifiedCleanupCoreAsync(
            "WinForge_TestPort_ExactB",
            existsCheck: name => existingResources.Contains(name),
            deleteAction: name =>
            {
                deletedTarget = name;
                existingResources.Remove(name);
                return (true, null);
            });

        Assert.True(result.Success);
        Assert.Equal("WinForge_TestPort_ExactB", deletedTarget);
        Assert.Contains("WinForge_TestPort_ExactA", existingResources);
        Assert.DoesNotContain("WinForge_TestPort_ExactB", existingResources);
        Assert.Contains("WinForge_TestPort_ExactC", existingResources);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ExecuteVerifiedCleanupCoreAsync_WhenResourceNameInvalid_ThrowsArgumentException(string? invalidName)
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            WindowsTestCleanupHelper.ExecuteVerifiedCleanupCoreAsync(
                invalidName!,
                existsCheck: _ => true,
                deleteAction: _ => (true, null)));
    }

    [Fact]
    public async Task ExecuteVerifiedCleanupCoreAsync_WhenMaxAttemptsLessThanOne_ThrowsArgumentOutOfRangeException()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            WindowsTestCleanupHelper.ExecuteVerifiedCleanupCoreAsync(
                "TestPort",
                existsCheck: _ => true,
                deleteAction: _ => (true, null),
                maxAttempts: 0));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task EnsurePortDeletedAsync_WhenPortNameInvalid_ThrowsArgumentException(string? invalidPortName)
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            WindowsTestCleanupHelper.EnsurePortDeletedAsync(invalidPortName!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task EnsurePrinterQueueDeletedAsync_WhenQueueNameInvalid_ThrowsArgumentException(string? invalidQueueName)
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            WindowsTestCleanupHelper.EnsurePrinterQueueDeletedAsync(invalidQueueName!));
    }
}
