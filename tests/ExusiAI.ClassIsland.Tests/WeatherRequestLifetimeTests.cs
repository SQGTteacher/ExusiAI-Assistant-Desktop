using ClassIsland.Helpers;

namespace ExusiAI.ClassIsland.Tests;

public sealed class WeatherRequestLifetimeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StopsPendingRequestsAndRejectsNewWork(bool hostStops)
    {
        using var host = new CancellationTokenSource();
        using var lifetime = new WeatherRequestLifetime(host.Token);
        var pending = lifetime.ReadAsync(async token =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return 1;
        });
        if (hostStops) host.Cancel();
        else lifetime.Dispose();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.True(lifetime.Stopped);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            lifetime.ReadAsync<int>(_ => throw new InvalidOperationException("Provider must not run.")));
    }

    [Fact]
    public async Task DiscardsLateLocationResultWithoutAffectingNextSession()
    {
        using var first = new WeatherRequestLifetime(default);
        var location = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = first.ReadAsync(_ => location.Task);
        first.Dispose();
        using var second = new WeatherRequestLifetime(default);
        location.SetResult(1);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(2, await second.ReadAsync(_ => Task.FromResult(2)));
    }

    [Fact]
    public async Task PreservesProviderFailuresWhileRunning()
    {
        using var lifetime = new WeatherRequestLifetime(default);
        await Assert.ThrowsAsync<IOException>(() => lifetime.ReadAsync<int>(_ => throw new IOException()));
        Assert.False(lifetime.Stopped);
    }
}
