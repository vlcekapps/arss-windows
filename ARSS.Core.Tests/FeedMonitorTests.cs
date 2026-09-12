using ARSS.Core.Feeds;
using ARSS.Core.Monitoring;

namespace ARSS.Core.Tests;

public sealed class FeedMonitorTests
{
    [Fact]
    public void IdentityUsesStablePrecedenceAndBoundsUntrustedValues()
    {
        var withSource = Item(
            "Title",
            sourceId: " stable-id ",
            articleUrl: "https://example.test/article",
            mediaUrl: "https://example.test/audio.mp3");
        var withArticle = Item(
            "Title",
            articleUrl: "https://example.test/article",
            mediaUrl: "https://example.test/audio.mp3");
        var withMedia = Item(
            "Title",
            articleUrl: null,
            mediaUrl: "https://example.test/audio.mp3");
        var textOnly = Item(
            "Title",
            articleUrl: null,
            published: "Today");
        var textChanged = Item(
            "Title",
            articleUrl: null,
            published: "Tomorrow");
        var longSource = Item(
            "Title",
            sourceId: string.Concat(Enumerable.Repeat("😀", 513)));

        Assert.Equal("id:stable-id", FeedItemIdentity.Create(withSource));
        Assert.Equal("url:https://example.test/article", FeedItemIdentity.Create(withArticle));
        Assert.Equal("media:https://example.test/audio.mp3", FeedItemIdentity.Create(withMedia));
        Assert.StartsWith("text:", FeedItemIdentity.Create(textOnly), StringComparison.Ordinal);
        Assert.NotEqual(FeedItemIdentity.Create(textOnly), FeedItemIdentity.Create(textChanged));
        var bounded = FeedItemIdentity.Create(longSource);
        Assert.StartsWith("id-hash:", bounded, StringComparison.Ordinal);
        Assert.Equal(72, bounded.Length);
    }

    [Fact]
    public async Task FirstSuccessfulFetchIsSilentAndKindsRemainIndependent()
    {
        using var checkpoints = new MemoryCheckpointStore();
        var url = new Uri("https://example.test/feed");

        var rssBaseline = await checkpoints.RecordSuccessfulFetchAsync(
            MonitorKind.Rss,
            url,
            ["old"]);
        var podcastBaseline = await checkpoints.RecordSuccessfulFetchAsync(
            MonitorKind.Podcast,
            url,
            ["old"]);
        var rssNext = await checkpoints.RecordSuccessfulFetchAsync(
            MonitorKind.Rss,
            url,
            ["new", "old"]);

        Assert.True(rssBaseline.IsBaseline);
        Assert.Empty(rssBaseline.NewIds);
        Assert.True(podcastBaseline.IsBaseline);
        Assert.Empty(podcastBaseline.NewIds);
        Assert.False(rssNext.IsBaseline);
        Assert.Equal(["new"], rssNext.NewIds);
    }

    [Fact]
    public void LongFeedsLearnBothInsertionEdgesAndIgnoreAmbiguousMiddleChanges()
    {
        var initial = Enumerable.Range(0, 300).Select(index => $"item-{index}").ToArray();

        var startBaseline = CheckpointPolicy.Evaluate(null, initial).State;
        var firstAtStart = CheckpointPolicy.Evaluate(
            startBaseline,
            ["start-1", .. initial]);
        var secondAtStart = CheckpointPolicy.Evaluate(
            firstAtStart.State,
            ["start-2", "start-1", .. initial]);

        Assert.Equal(["start-1"], firstAtStart.NewIds);
        Assert.Equal(CheckpointEdge.Start, firstAtStart.State.Edge);
        Assert.Equal(["start-2"], secondAtStart.NewIds);
        Assert.False(secondAtStart.State.Complete);
        Assert.Equal(CheckpointState.MaximumIdsPerFeed, secondAtStart.State.Ids.Count);

        var reversed = initial.Reverse().ToArray();
        var endBaseline = CheckpointPolicy.Evaluate(null, initial).State;
        var learnedReversal = CheckpointPolicy.Evaluate(endBaseline, reversed);
        var firstAtEnd = CheckpointPolicy.Evaluate(
            learnedReversal.State,
            [.. reversed, "end-1"]);
        var secondAtEnd = CheckpointPolicy.Evaluate(
            firstAtEnd.State,
            [.. reversed, "end-1", "end-2"]);

        Assert.Empty(learnedReversal.NewIds);
        Assert.Equal(["end-1"], firstAtEnd.NewIds);
        Assert.Equal(CheckpointEdge.End, firstAtEnd.State.Edge);
        Assert.Equal(["end-2"], secondAtEnd.NewIds);

        var ambiguousBaseline = CheckpointPolicy.Evaluate(null, initial).State;
        var ambiguous = CheckpointPolicy.Evaluate(
            ambiguousBaseline,
            [.. initial[..150], "unknown-middle", .. initial[150..]]);
        Assert.Empty(ambiguous.NewIds);
        Assert.Equal(CheckpointEdge.Unknown, ambiguous.State.Edge);
    }

    [Fact]
    public async Task MonitorBaselinesSilentlyThenReturnsOnlyNewItems()
    {
        var subscription = Subscription(
            "News",
            "https://example.test/rss",
            SubscriptionKind.Rss);
        var old = Item("Old", sourceId: "old");
        var added = Item("New", sourceId: "new");
        var feeds = new Queue<ParsedFeed>(
        [
            new ParsedFeed("News", [old]),
            new ParsedFeed("News", [added, old]),
        ]);
        using var checkpoints = new MemoryCheckpointStore();
        using var monitor = new FeedMonitor(
            (_, _) => Task.FromResult(feeds.Dequeue()),
            _ => Task.FromResult<IReadOnlyList<FeedSubscription>>([subscription]),
            checkpoints);

        var first = await monitor.RunOnceAsync(MonitorKind.Rss);
        var second = await monitor.RunOnceAsync(MonitorKind.Rss);

        Assert.Empty(first.NewItems);
        var discovered = Assert.Single(second.NewItems);
        Assert.Equal("New", discovered.Item.Title);
        Assert.Equal("id:new", discovered.StableId);
        Assert.Empty(second.Failures);
    }

    [Fact]
    public async Task FailedFetchDoesNotAdvanceCheckpointAndOtherFeedsContinue()
    {
        var broken = Subscription(
            "Broken",
            "https://example.test/broken",
            SubscriptionKind.Rss);
        var working = Subscription(
            "Working",
            "https://example.test/working",
            SubscriptionKind.Rss);
        var old = Item("Old", sourceId: "old");
        var added = Item("New", sourceId: "new");
        var brokenAttempt = 0;
        var workingAttempt = 0;
        using var checkpoints = new MemoryCheckpointStore();
        using var monitor = new FeedMonitor(
            (url, _) =>
            {
                if (url == broken.Url)
                {
                    brokenAttempt++;
                    return brokenAttempt switch
                    {
                        1 => Task.FromResult(new ParsedFeed("Broken", [old])),
                        2 => Task.FromException<ParsedFeed>(new IOException("Offline")),
                        _ => Task.FromResult(new ParsedFeed("Broken", [added, old])),
                    };
                }

                workingAttempt++;
                return Task.FromResult(new ParsedFeed("Working", []));
            },
            _ => Task.FromResult<IReadOnlyList<FeedSubscription>>([broken, working]),
            checkpoints);

        Assert.Empty((await monitor.RunOnceAsync(MonitorKind.Rss)).NewItems);
        var failed = await monitor.RunOnceAsync(MonitorKind.Rss);
        var recovered = await monitor.RunOnceAsync(MonitorKind.Rss);

        Assert.Equal(broken, Assert.Single(failed.Failures).Subscription);
        Assert.Equal(3, workingAttempt);
        Assert.Equal("New", Assert.Single(recovered.NewItems).Item.Title);
    }

    [Fact]
    public async Task PodcastMonitorIgnoresItemsWithoutMedia()
    {
        var subscription = Subscription(
            "Show",
            "https://example.test/podcast",
            SubscriptionKind.Podcast);
        var old = Item(
            "Old episode",
            sourceId: "old",
            mediaUrl: "https://example.test/old.mp3");
        var textOnly = Item("Article", sourceId: "article");
        var newEpisode = Item(
            "New episode",
            sourceId: "new",
            mediaUrl: "https://example.test/new.mp3");
        var newArticle = Item("New article", sourceId: "new-article");
        var feeds = new Queue<ParsedFeed>(
        [
            new ParsedFeed("Show", [old, textOnly]),
            new ParsedFeed("Show", [newArticle, newEpisode, textOnly, old]),
        ]);
        using var checkpoints = new MemoryCheckpointStore();
        using var monitor = new FeedMonitor(
            (_, _) => Task.FromResult(feeds.Dequeue()),
            _ => Task.FromResult<IReadOnlyList<FeedSubscription>>([subscription]),
            checkpoints);

        Assert.Empty((await monitor.RunOnceAsync(MonitorKind.Podcast)).NewItems);
        var result = await monitor.RunOnceAsync(MonitorKind.Podcast);

        Assert.Equal("New episode", Assert.Single(result.NewItems).Item.Title);
    }

    [Fact]
    public async Task SameKindGuardIsNonBlockingButRssAndPodcastRunIndependently()
    {
        var rss = Subscription("RSS", "https://example.test/rss", SubscriptionKind.Rss);
        var podcast = Subscription(
            "Podcast",
            "https://example.test/podcast",
            SubscriptionKind.Podcast);
        var rssEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRss = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var checkpoints = new MemoryCheckpointStore();
        using var monitor = new FeedMonitor(
            async (url, cancellationToken) =>
            {
                if (url == rss.Url)
                {
                    rssEntered.SetResult(true);
                    await releaseRss.Task.WaitAsync(cancellationToken);
                }
                return new ParsedFeed("Feed", []);
            },
            _ => Task.FromResult<IReadOnlyList<FeedSubscription>>([rss, podcast]),
            checkpoints);

        var firstRss = monitor.RunOnceAsync(MonitorKind.Rss);
        await rssEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var secondRss = await monitor.RunOnceAsync(MonitorKind.Rss);
        var podcastResult = await monitor.RunOnceAsync(MonitorKind.Podcast);
        releaseRss.SetResult(true);
        await firstRss;

        Assert.True(secondRss.SkippedBecauseBusy);
        Assert.False(podcastResult.SkippedBecauseBusy);
    }

    [Fact]
    public async Task UnavailableNotificationsSkipNetworkSubscriptionsAndCheckpoints()
    {
        var subscriptionLoads = 0;
        var fetches = 0;
        var canNotify = false;
        var checkpoints = new TrackingCheckpointStore();
        using var monitor = new FeedMonitor(
            (_, _) =>
            {
                fetches++;
                return Task.FromResult(new ParsedFeed("Feed", []));
            },
            _ =>
            {
                subscriptionLoads++;
                return Task.FromResult<IReadOnlyList<FeedSubscription>>([]);
            },
            checkpoints,
            _ => canNotify);

        var skipped = await monitor.RunOnceAsync(MonitorKind.Rss);

        Assert.True(skipped.SkippedBecauseNotificationsUnavailable);
        Assert.Equal(0, subscriptionLoads);
        Assert.Equal(0, fetches);
        Assert.Equal(0, checkpoints.RecordCalls);

        canNotify = true;
        var enabled = await monitor.RunOnceAsync(MonitorKind.Rss);
        Assert.False(enabled.SkippedBecauseNotificationsUnavailable);
        Assert.Equal(1, subscriptionLoads);
    }

    [Fact]
    public async Task ManualCheckpointPreventsNotificationsForItemsAlreadyOpened()
    {
        var subscription = Subscription(
            "News",
            "https://example.test/rss",
            SubscriptionKind.Rss);
        var old = Item("Old", sourceId: "old");
        var added = Item("New", sourceId: "new");
        var feeds = new Queue<ParsedFeed>(
        [
            new ParsedFeed("News", [old]),
            new ParsedFeed("News", [added, old]),
        ]);
        using var checkpoints = new MemoryCheckpointStore();
        using var monitor = new FeedMonitor(
            (_, _) => Task.FromResult(feeds.Dequeue()),
            _ => Task.FromResult<IReadOnlyList<FeedSubscription>>([subscription]),
            checkpoints);

        var manual = await monitor.RecordManualCheckpointAsync(
            MonitorKind.Rss,
            subscription.Url,
            new ParsedFeed("News", [old]));
        var unchanged = await monitor.RunOnceAsync(MonitorKind.Rss);
        var changed = await monitor.RunOnceAsync(MonitorKind.Rss);

        Assert.True(manual.IsBaseline);
        Assert.Empty(unchanged.NewItems);
        Assert.Equal("New", Assert.Single(changed.NewItems).Item.Title);
    }

    [Fact]
    public async Task NewItemsRemainPendingAndRetryUntilAcknowledged()
    {
        var subscription = Subscription(
            "News",
            "https://example.test/two-phase",
            SubscriptionKind.Rss);
        var old = Item("Old", sourceId: "old");
        var added = Item("New", sourceId: "new");
        var current = new ParsedFeed("News", [old]);
        using var checkpoints = new MemoryCheckpointStore();
        using var monitor = new FeedMonitor(
            (_, _) => Task.FromResult(current),
            _ => Task.FromResult<IReadOnlyList<FeedSubscription>>([subscription]),
            checkpoints);

        var baseline = await monitor.RunOnceAsync(MonitorKind.Rss);
        current = new ParsedFeed("News", [added, old]);
        var firstAttempt = await monitor.RunOnceAsync(MonitorKind.Rss);
        var retry = await monitor.RunOnceAsync(MonitorKind.Rss);

        Assert.Empty(baseline.NewItems);
        Assert.Empty(baseline.PendingCheckpoints);
        Assert.Equal("New", Assert.Single(firstAttempt.NewItems).Item.Title);
        Assert.Single(firstAttempt.PendingCheckpoints);
        Assert.Equal("New", Assert.Single(retry.NewItems).Item.Title);
        Assert.Single(retry.PendingCheckpoints);
        Assert.Equal(
            ["id:old"],
            (await checkpoints.LoadAsync(MonitorKind.Rss, subscription.Url))!.Ids);

        await monitor.AcknowledgeAsync(retry);
        var afterAcknowledgement = await monitor.RunOnceAsync(MonitorKind.Rss);

        Assert.Equal(
            ["id:new", "id:old"],
            (await checkpoints.LoadAsync(MonitorKind.Rss, subscription.Url))!.Ids);
        Assert.Empty(afterAcknowledgement.NewItems);
        Assert.Empty(afterAcknowledgement.PendingCheckpoints);
    }

    [Fact]
    public async Task CancelledAcknowledgementLeavesItemsPendingForRetry()
    {
        var subscription = Subscription(
            "News",
            "https://example.test/cancelled-ack",
            SubscriptionKind.Rss);
        var old = Item("Old", sourceId: "old");
        var added = Item("New", sourceId: "new");
        var current = new ParsedFeed("News", [old]);
        using var checkpoints = new MemoryCheckpointStore();
        using var monitor = new FeedMonitor(
            (_, _) => Task.FromResult(current),
            _ => Task.FromResult<IReadOnlyList<FeedSubscription>>([subscription]),
            checkpoints);
        Assert.Empty((await monitor.RunOnceAsync(MonitorKind.Rss)).NewItems);
        current = new ParsedFeed("News", [added, old]);
        var pending = await monitor.RunOnceAsync(MonitorKind.Rss);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            monitor.AcknowledgeAsync(pending, cancellation.Token));
        var retry = await monitor.RunOnceAsync(MonitorKind.Rss);

        Assert.Equal("New", Assert.Single(retry.NewItems).Item.Title);
        Assert.Single(retry.PendingCheckpoints);
    }

    [Fact]
    public async Task CancellationPropagatesAndReleasesTheKindGuard()
    {
        var subscription = Subscription(
            "News",
            "https://example.test/rss",
            SubscriptionKind.Rss);
        var block = true;
        using var checkpoints = new MemoryCheckpointStore();
        using var monitor = new FeedMonitor(
            async (_, cancellationToken) =>
            {
                if (block)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                return new ParsedFeed("News", []);
            },
            _ => Task.FromResult<IReadOnlyList<FeedSubscription>>([subscription]),
            checkpoints);
        using var cancellation = new CancellationTokenSource();

        var running = monitor.RunOnceAsync(MonitorKind.Rss, cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);

        block = false;
        var next = await monitor.RunOnceAsync(MonitorKind.Rss);
        Assert.False(next.SkippedBecauseBusy);
    }

    private static FeedSubscription Subscription(
        string title,
        string url,
        SubscriptionKind kind) => new(
            Guid.NewGuid(),
            title,
            new Uri(url),
            kind);

    private static FeedItem Item(
        string title,
        string? sourceId = null,
        string? articleUrl = "https://example.test/article",
        string? mediaUrl = null,
        string? published = null) => new(
            title,
            articleUrl is null ? null! : new Uri(articleUrl),
            sourceId,
            published,
            null,
            mediaUrl is null ? null : new Uri(mediaUrl),
            mediaUrl is null ? null : "audio/mpeg",
            null);

    private sealed class TrackingCheckpointStore : ICheckpointStore
    {
        private readonly MemoryCheckpointStore _inner = new();

        public int RecordCalls { get; private set; }

        public Task<CheckpointState?> LoadAsync(
            MonitorKind kind,
            Uri feedUrl,
            CancellationToken cancellationToken = default) =>
            _inner.LoadAsync(kind, feedUrl, cancellationToken);

        public Task<CheckpointResult> RecordSuccessfulFetchAsync(
            MonitorKind kind,
            Uri feedUrl,
            IEnumerable<string> currentIds,
            CancellationToken cancellationToken = default)
        {
            RecordCalls++;
            return _inner.RecordSuccessfulFetchAsync(
                kind,
                feedUrl,
                currentIds,
                cancellationToken);
        }

        public Task<CheckpointPreparation> PrepareSuccessfulFetchAsync(
            MonitorKind kind,
            Uri feedUrl,
            IEnumerable<string> currentIds,
            CancellationToken cancellationToken = default)
        {
            RecordCalls++;
            return _inner.PrepareSuccessfulFetchAsync(
                kind,
                feedUrl,
                currentIds,
                cancellationToken);
        }

        public Task AcknowledgeAsync(
            PendingCheckpointSnapshot pendingCheckpoint,
            CancellationToken cancellationToken = default) =>
            _inner.AcknowledgeAsync(pendingCheckpoint, cancellationToken);
    }
}
