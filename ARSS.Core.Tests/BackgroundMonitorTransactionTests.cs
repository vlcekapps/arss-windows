using ARSS.Core.Feeds;
using ARSS.Core.Monitoring;

namespace ARSS.Core.Tests;

public sealed class BackgroundMonitorTransactionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "arss-background-test-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task FetchPublishAndAcknowledgeAreOneExclusiveTransaction()
    {
        var transaction = new BackgroundMonitorTransaction(_directory);
        var publishing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var acknowledged = false;
        var first = transaction.ExecuteAsync(MonitorKind.Rss, (_, _) => Task.FromResult(NewItem()),
            async (_, _) => { publishing.SetResult(); await release.Task; },
            (_, _) => { acknowledged = true; return Task.CompletedTask; }, CancellationToken.None);
        await publishing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = await new BackgroundMonitorTransaction(_directory).ExecuteAsync(MonitorKind.Rss,
            (_, _) => throw new InvalidOperationException("Should not fetch while another process is publishing."),
            (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, CancellationToken.None);
        Assert.True(second.SkippedBecauseBusy);
        Assert.False(acknowledged);
        release.SetResult();
        var result = await first;
        Assert.True(acknowledged);
        Assert.Empty(result.NewItems); // The scheduler must not publish twice.
    }

    [Fact]
    public async Task FailedDeliveryIsNotAcknowledgedAndReleasesLease()
    {
        var transaction = new BackgroundMonitorTransaction(_directory);
        var acknowledged = false;
        await Assert.ThrowsAsync<IOException>(() => transaction.ExecuteAsync(MonitorKind.Rss,
            (_, _) => Task.FromResult(NewItem()), (_, _) => throw new IOException("Unavailable"),
            (_, _) => { acknowledged = true; return Task.CompletedTask; }, CancellationToken.None));
        Assert.False(acknowledged);
        var retry = await transaction.ExecuteAsync(MonitorKind.Rss, (_, _) => Task.FromResult(NewItem()),
            (_, _) => Task.CompletedTask, (_, _) => { acknowledged = true; return Task.CompletedTask; }, CancellationToken.None);
        Assert.False(retry.SkippedBecauseBusy);
        Assert.True(acknowledged);
    }

    [Fact]
    public async Task CancellationAfterFetchNeverPublishesOrAcknowledges()
    {
        using var cancellation = new CancellationTokenSource();
        var transaction = new BackgroundMonitorTransaction(_directory);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transaction.ExecuteAsync(MonitorKind.Rss,
            (_, _) => { cancellation.Cancel(); return Task.FromResult(NewItem()); },
            (_, _) => throw new InvalidOperationException("Must not publish"),
            (_, _) => throw new InvalidOperationException("Must not acknowledge"), cancellation.Token));
    }

    [Fact]
    public async Task CancellationAfterSuccessfulDeliveryStillAcknowledgesUnderLease()
    {
        using var cancellation = new CancellationTokenSource();
        var acknowledged = false;
        await new BackgroundMonitorTransaction(_directory).ExecuteAsync(MonitorKind.Rss,
            (_, _) => Task.FromResult(NewItem()), (_, _) => { cancellation.Cancel(); return Task.CompletedTask; },
            (_, token) =>
            {
                Assert.False(token.IsCancellationRequested);
                Assert.True(token.CanBeCanceled);
                using var competingLease = BackgroundMonitorTransaction.TryAcquireLease(Path.Combine(_directory, ".monitor-rss.lock"));
                Assert.Null(competingLease);
                acknowledged = true;
                return Task.CompletedTask;
            }, cancellation.Token);
        Assert.True(acknowledged);
    }

    [Fact]
    public async Task KindsUseIndependentLeases()
    {
        Directory.CreateDirectory(_directory);
        using var lease = BackgroundMonitorTransaction.TryAcquireLease(Path.Combine(_directory, ".monitor-rss.lock"));
        var result = await new BackgroundMonitorTransaction(_directory).ExecuteAsync(MonitorKind.Podcast,
            (kind, _) => Task.FromResult(new FeedMonitorResult(kind, [], [])),
            (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask, CancellationToken.None);
        Assert.False(result.SkippedBecauseBusy);
    }

    private static FeedMonitorResult NewItem()
    {
        var subscription = FeedSubscription.Create("Test", "https://example.test/feed", SubscriptionKind.Rss);
        var item = new FeedItem("Article", new Uri("https://example.test/article"), "item", null, null, null, null, null);
        return new FeedMonitorResult(MonitorKind.Rss, [new NewFeedItem(MonitorKind.Rss, subscription, item, "item")], []);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
