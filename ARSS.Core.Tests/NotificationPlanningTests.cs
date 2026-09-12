using System.Text.Json;
using ARSS.Core.Feeds;
using ARSS.Core.Monitoring;

namespace ARSS.Core.Tests;

public sealed class NotificationPlanningTests
{
    [Fact]
    public async Task PlanLimitsDetailsPreservesOrderAndSoundsOnlyTheFirstNotification()
    {
        using var directory = new TemporaryDirectory();
        var store = new JsonNotificationTargetStore(directory.Path);
        var planner = new FeedNotificationPlanner(store);
        var items = Enumerable.Range(0, 10).Select(RssItem).ToArray();

        var plan = await planner.CreateAsync(new FeedMonitorResult(
            MonitorKind.Rss,
            items,
            Array.Empty<FeedMonitorFailure>()));

        Assert.Equal(10, plan.ActualNewItemCount);
        Assert.Equal(9, plan.Notifications.Count);
        var details = plan.Notifications
            .Where(value => value.NotificationKind == PlannedNotificationKind.Detail)
            .ToArray();
        Assert.Equal(FeedNotificationPlanner.MaximumDetailNotifications, details.Length);
        Assert.Equal(
            Enumerable.Range(0, 8).Select(index => $"Article {index}"),
            details.Select(value => value.ItemTitle));
        Assert.True(details[0].UseSound);
        Assert.All(details.Skip(1), value => Assert.False(value.UseSound));

        var summary = plan.Notifications[^1];
        Assert.Equal(PlannedNotificationKind.Summary, summary.NotificationKind);
        Assert.Equal(10, summary.ItemCount);
        Assert.False(summary.UseSound);

        var tokens = plan.Notifications.Select(value => value.ActivationArgument).ToArray();
        Assert.Equal(tokens.Length, tokens.Distinct(StringComparer.Ordinal).Count());
        Assert.All(tokens, token =>
        {
            Assert.True(OpaqueNotificationToken.IsValid(token));
            Assert.DoesNotContain("http", token, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(':', token);
            Assert.DoesNotContain('/', token);
            Assert.DoesNotContain('=', token);
        });

        for (var index = 0; index < details.Length; index++)
        {
            var target = Assert.IsType<NotificationTarget>(
                await store.ResolveAsync(details[index].ActivationArgument));
            Assert.Equal(NotificationTargetKind.Rss, target.Kind);
            Assert.Equal(items[index].Item.Url, target.ItemUrl);
            Assert.Null(target.SubscriptionId);
            Assert.Null(target.MediaUrl);
        }

        var summaryTarget = Assert.IsType<NotificationTarget>(
            await store.ResolveAsync(summary.ActivationArgument));
        Assert.Equal(NotificationTargetKind.RssOverview, summaryTarget.Kind);
        Assert.Null(summaryTarget.ItemUrl);
    }

    [Fact]
    public async Task PodcastDetailsUseInternalEpisodeTargetsAndSummaryUsesPodcastOverview()
    {
        using var directory = new TemporaryDirectory();
        var store = new JsonNotificationTargetStore(directory.Path);
        var planner = new FeedNotificationPlanner(store);
        var subscriptionId = Guid.Parse("df52ea86-1443-4073-a55b-020e66ead76e");
        var items = Enumerable.Range(0, 9)
            .Select(index => PodcastItem(index, subscriptionId))
            .ToArray();

        var plan = await planner.CreateAsync(new FeedMonitorResult(
            MonitorKind.Podcast,
            items,
            Array.Empty<FeedMonitorFailure>()));

        var first = plan.Notifications[0];
        var firstTarget = Assert.IsType<NotificationTarget>(
            await store.ResolveAsync(first.ActivationArgument));
        Assert.Equal(NotificationTargetKind.Podcast, firstTarget.Kind);
        Assert.Equal(subscriptionId, firstTarget.SubscriptionId);
        Assert.Equal(items[0].Item.Url, firstTarget.ItemUrl);
        Assert.Equal(items[0].Item.MediaUrl, firstTarget.MediaUrl);

        var summary = plan.Notifications[^1];
        Assert.Equal(9, summary.ItemCount);
        var summaryTarget = Assert.IsType<NotificationTarget>(
            await store.ResolveAsync(summary.ActivationArgument));
        Assert.Equal(NotificationTargetKind.PodcastOverview, summaryTarget.Kind);
        Assert.Null(summaryTarget.ItemUrl);
        Assert.Null(summaryTarget.SubscriptionId);
        Assert.Null(summaryTarget.MediaUrl);
    }

    [Fact]
    public async Task SkippedAndEmptyResultsProduceNoTargetsOrNotifications()
    {
        using var directory = new TemporaryDirectory();
        var planner = new FeedNotificationPlanner(
            new JsonNotificationTargetStore(directory.Path));

        var empty = await planner.CreateAsync(new FeedMonitorResult(
            MonitorKind.Rss,
            Array.Empty<NewFeedItem>(),
            Array.Empty<FeedMonitorFailure>()));
        var skipped = await planner.CreateAsync(new FeedMonitorResult(
            MonitorKind.Rss,
            [RssItem(0)],
            Array.Empty<FeedMonitorFailure>(),
            SkippedBecauseNotificationsUnavailable: true));

        Assert.Empty(empty.Notifications);
        Assert.Empty(skipped.Notifications);
        Assert.False(File.Exists(Path.Combine(
            directory.Path,
            JsonNotificationTargetStore.FileName)));
    }

    [Fact]
    public async Task InvalidOrCredentialBearingTargetsAreRejectedBeforePersistence()
    {
        var safe = new Uri("https://example.test/item");
        Assert.Throws<ArgumentException>(() =>
            NotificationTarget.ForRss(new Uri("file:///private/article")));
        Assert.Throws<ArgumentException>(() =>
            NotificationTarget.ForRss(new Uri("https://user:secret@example.test/item")));
        Assert.Throws<ArgumentException>(() =>
            NotificationTarget.ForPodcast(Guid.Empty, safe, safe));
        Assert.Throws<ArgumentException>(() =>
            NotificationTarget.ForPodcast(Guid.NewGuid(), safe, new Uri("ftp://example.test/audio.mp3")));
        Assert.Throws<ArgumentException>(() =>
            NotificationTarget.ForPodcast(
                Guid.NewGuid(),
                safe,
                new Uri("https://token:secret@example.test/audio.mp3")));

        using var directory = new TemporaryDirectory();
        var planner = new FeedNotificationPlanner(
            new JsonNotificationTargetStore(directory.Path));
        var subscription = new FeedSubscription(
            Guid.NewGuid(),
            "Unsafe",
            new Uri("https://example.test/feed"),
            SubscriptionKind.Rss);
        var invalidItem = new FeedItem(
            "Unsafe",
            new Uri("file:///private/article"),
            "unsafe",
            null,
            null,
            null,
            null,
            null);

        await Assert.ThrowsAsync<ArgumentException>(() => planner.CreateAsync(
            new FeedMonitorResult(
                MonitorKind.Rss,
                [new NewFeedItem(MonitorKind.Rss, subscription, invalidItem, "unsafe")],
                Array.Empty<FeedMonitorFailure>())));
        Assert.False(File.Exists(Path.Combine(
            directory.Path,
            JsonNotificationTargetStore.FileName)));
    }

    [Fact]
    public async Task StoreIsBoundedAndExpiredTokensFailClosed()
    {
        using var directory = new TemporaryDirectory();
        var clock = new ManualTimeProvider(
            DateTimeOffset.Parse("2026-09-01T12:00:00Z"));
        var store = new JsonNotificationTargetStore(
            directory.Path,
            tokenLifetime: TimeSpan.FromHours(1),
            timeProvider: clock,
            entryLimit: 2);
        var first = await store.StoreAsync(
            NotificationTarget.ForRss(new Uri("https://example.test/first")));
        clock.Advance(TimeSpan.FromSeconds(1));
        var second = await store.StoreAsync(
            NotificationTarget.ForRss(new Uri("https://example.test/second")));
        clock.Advance(TimeSpan.FromSeconds(1));
        var third = await store.StoreAsync(
            NotificationTarget.ForRss(new Uri("https://example.test/third")));

        Assert.Null(await store.ResolveAsync(first));
        Assert.NotNull(await store.ResolveAsync(second));
        Assert.NotNull(await store.ResolveAsync(third));

        clock.Advance(TimeSpan.FromHours(2));
        Assert.Null(await store.ResolveAsync(second));
        Assert.Null(await store.ResolveAsync(third));
    }

    [Fact]
    public async Task CorruptStateFailsClosedAndTheNextAtomicWriteRecovers()
    {
        using var directory = new TemporaryDirectory();
        var store = new JsonNotificationTargetStore(directory.Path);
        var oldToken = await store.StoreAsync(
            NotificationTarget.ForRss(new Uri("https://example.test/old")));
        await File.WriteAllTextAsync(store.FilePath, "{ definitely-not-json");

        Assert.Null(await new JsonNotificationTargetStore(directory.Path)
            .ResolveAsync(oldToken));

        var recoveredStore = new JsonNotificationTargetStore(directory.Path);
        var newToken = await recoveredStore.StoreAsync(
            NotificationTarget.ForRss(new Uri("https://example.test/new")));
        var resolved = Assert.IsType<NotificationTarget>(
            await new JsonNotificationTargetStore(directory.Path)
                .ResolveAsync(newToken));

        Assert.Equal("https://example.test/new", resolved.ItemUrl?.AbsoluteUri);
        using var document = JsonDocument.Parse(
            await File.ReadAllBytesAsync(recoveredStore.FilePath));
        Assert.Equal(1, document.RootElement.GetProperty("version").GetInt32());
        Assert.Empty(Directory.EnumerateFiles(directory.Path, "*.tmp"));
    }

    [Fact]
    public async Task CancelledReplacementLeavesThePreviousAtomicFileIntact()
    {
        using var directory = new TemporaryDirectory();
        var store = new JsonNotificationTargetStore(directory.Path);
        var existingToken = await store.StoreAsync(
            NotificationTarget.ForRss(new Uri("https://example.test/existing")));
        var original = await File.ReadAllBytesAsync(store.FilePath);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.StoreAsync(
            NotificationTarget.ForRss(new Uri("https://example.test/replacement")),
            cancellation.Token));

        Assert.Equal(original, await File.ReadAllBytesAsync(store.FilePath));
        Assert.NotNull(await new JsonNotificationTargetStore(directory.Path)
            .ResolveAsync(existingToken));
        Assert.Empty(Directory.EnumerateFiles(directory.Path, "*.tmp"));
    }

    private static NewFeedItem RssItem(int index)
    {
        var subscription = new FeedSubscription(
            Guid.Parse("34eeaa0b-b901-4347-a6c8-51b5f62718bd"),
            "News",
            new Uri("https://feeds.example.test/rss"),
            SubscriptionKind.Rss);
        var item = new FeedItem(
            $"Article {index}",
            new Uri($"https://articles.example.test/{index}"),
            $"rss-{index}",
            null,
            index,
            null,
            null,
            null);
        return new NewFeedItem(MonitorKind.Rss, subscription, item, $"rss-{index}");
    }

    private static NewFeedItem PodcastItem(int index, Guid subscriptionId)
    {
        var subscription = new FeedSubscription(
            subscriptionId,
            "Podcast",
            new Uri("https://feeds.example.test/podcast"),
            SubscriptionKind.Podcast);
        var item = new FeedItem(
            $"Episode {index}",
            new Uri($"https://podcasts.example.test/episodes/{index}"),
            $"podcast-{index}",
            null,
            index,
            new Uri($"https://media.example.test/{index}.mp3"),
            "audio/mpeg",
            null);
        return new NewFeedItem(
            MonitorKind.Podcast,
            subscription,
            item,
            $"podcast-{index}");
    }

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan value) => _now += value;
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"arss-notifications-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
