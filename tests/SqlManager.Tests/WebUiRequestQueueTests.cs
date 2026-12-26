namespace SqlManager.Tests;

public sealed class WebUiRequestQueueTests
{
    [Fact]
    public async Task CancellingAQueuedQueryNeverRunsItOrInterruptsItsNeighbour()
    {
        using var requests = new WebUiRequestQueue();
        var token = TestContext.Current.CancellationToken;
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = requests.TryRunAsync(firstId, ct => release.Task.WaitAsync(ct), token);
        var secondRan = false;
        var second = requests.TryRunAsync(secondId, _ =>
        {
            secondRan = true;
            return Task.CompletedTask;
        }, token);

        Assert.Equal("running", requests.GetStatus(firstId));
        Assert.Equal("queued", requests.GetStatus(secondId));
        Assert.False(await requests.TryRunAsync(firstId, _ => Task.CompletedTask, token));
        Assert.True(requests.TryCancel(secondId));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        release.SetResult();
        Assert.True(await first);
        Assert.False(secondRan);
        Assert.Equal("inactive", requests.GetStatus(secondId));
        Assert.False(requests.TryCancel(firstId));
        Assert.False(requests.TryCancel(secondId));
    }

    [Fact]
    public async Task CancellingAnActiveQueryReleasesTheQueueAndLateCancelIsHarmless()
    {
        using var requests = new WebUiRequestQueue();
        var token = TestContext.Current.CancellationToken;
        var id = Guid.NewGuid();
        var first = requests.TryRunAsync(id, ct => Task.Delay(Timeout.Infinite, ct), token);
        var next = requests.TryRunAsync(Guid.Empty, ct =>
        {
            Assert.False(requests.TryCancel(Guid.Empty));
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }, token);

        Assert.True(requests.TryCancel(id));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.False(requests.TryCancel(id));
        Assert.True(await next);
    }
}
