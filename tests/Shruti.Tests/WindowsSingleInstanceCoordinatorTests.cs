using Shruti.Platform.Windows;
using Xunit;

namespace Shruti.Tests;

public sealed class WindowsSingleInstanceCoordinatorTests
{
    [Fact]
    public async Task SecondaryStart_SignalsPrimaryAndDoesNotBecomePrimary()
    {
        (string mutexName, string pipeName) = CreateUniqueNames();
        using var primary = new WindowsSingleInstanceCoordinator(mutexName, pipeName);
        using var secondary = new WindowsSingleInstanceCoordinator(mutexName, pipeName);
        var activation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        primary.ActivationRequested += (_, _) => activation.TrySetResult();

        Assert.True(await primary.TryStartAsync());

        bool isSecondaryPrimary = await secondary.TryStartAsync();

        Assert.False(isSecondaryPrimary);
        await activation.Task.WaitAsync(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task DisposedPrimary_AllowsNewPrimary()
    {
        (string mutexName, string pipeName) = CreateUniqueNames();
        using var primary = new WindowsSingleInstanceCoordinator(mutexName, pipeName);

        Assert.True(await primary.TryStartAsync());
        primary.Dispose();

        using var replacement = new WindowsSingleInstanceCoordinator(mutexName, pipeName);
        Assert.True(await replacement.TryStartAsync());
    }

    [Fact]
    public async Task CreateForInstanceId_IsolatesDistinctInstances()
    {
        string firstId = $"verify-a-{Guid.NewGuid():N}";
        string secondId = $"verify-b-{Guid.NewGuid():N}";
        using var first = WindowsSingleInstanceCoordinator.CreateForInstanceId(firstId);
        using var second = WindowsSingleInstanceCoordinator.CreateForInstanceId(secondId);

        Assert.True(await first.TryStartAsync());
        Assert.True(await second.TryStartAsync());
    }

    [Fact]
    public async Task CreateForInstanceId_SignalsSameInstanceId()
    {
        string instanceId = $"verify-same-{Guid.NewGuid():N}";
        using var primary = WindowsSingleInstanceCoordinator.CreateForInstanceId(instanceId);
        using var secondary = WindowsSingleInstanceCoordinator.CreateForInstanceId(instanceId);
        var activation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        primary.ActivationRequested += (_, _) => activation.TrySetResult();

        Assert.True(await primary.TryStartAsync());
        Assert.False(await secondary.TryStartAsync());
        await activation.Task.WaitAsync(TimeSpan.FromSeconds(3));
    }

    private static (string MutexName, string PipeName) CreateUniqueNames()
    {
        string suffix = Guid.NewGuid().ToString("N");
        return (
            $"Local\\Shruti.Tests.SingleInstance.{suffix}",
            $"Shruti.Tests.SingleInstance.{suffix}");
    }
}
