using System.Collections.Concurrent;
using System.Threading.Channels;
using ARSS.Core.Feeds;
using ARSS.Core.Monitoring;
using ARSS.Core.Storage;

namespace ARSS.Core.Tests;

public sealed class ForegroundFeedSchedulerTests
{
    [Fact]
    public async Task ManualAndUnsupportedIntervalsDoNotCreateLoops()
    {
        var settings = new SettingsSource(new AppSettings(
            RssCheckIntervalMinutes: AppSettings.CheckManually,
            PodcastCheckIntervalMinutes: 2));
        var delay = new ControlledDelay();
        var runs = 0;
        await using var scheduler = new ForegroundFeedScheduler(
            settings.Get,
            (kind, cancellationToken) =>
            {
                Interlocked.Increment(ref runs);
                return Task.FromResult(EmptyResult(kind));
            },
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            new ManualTimeProvider(),
            delay.DelayAsync);

        await scheduler.StartAsync();
        await scheduler.RefreshAsync();

        Assert.Equal(0, Volatile.Read(ref runs));
        Assert.False(delay.TryTake(MonitorKind.Rss, out _));
        Assert.False(delay.TryTake(MonitorKind.Podcast, out _));
    }

    [Fact]
    public async Task StartRunsKindsIndependentlyAfterOneSecondAndPublishesOnlyNewItems()
    {
        var clock = new ManualTimeProvider();
        var delay = new ControlledDelay();
        var settings = new SettingsSource(new AppSettings(
            RssCheckIntervalMinutes: 1,
            PodcastCheckIntervalMinutes: 5));
        var rssRan = Completion();
        var podcastRan = Completion();
        var published = new ConcurrentQueue<FeedMonitorResult>();
        var publishedPodcast = Completion();
        var acknowledgedPodcast = Completion();
        await using var scheduler = new ForegroundFeedScheduler(
            settings.Get,
            (kind, cancellationToken) =>
            {
                if (kind == MonitorKind.Rss)
                {
                    rssRan.TrySetResult(true);
                    return Task.FromResult(EmptyResult(kind));
                }

                podcastRan.TrySetResult(true);
                return Task.FromResult(ResultWithNewItem(kind));
            },
            (result, cancellationToken) =>
            {
                published.Enqueue(result);
                publishedPodcast.TrySetResult(true);
                return Task.CompletedTask;
            },
            (result, cancellationToken) =>
            {
                acknowledgedPodcast.TrySetResult(true);
                return Task.CompletedTask;
            },
            clock,
            delay.DelayAsync);

        await scheduler.StartAsync();
        var rssInitial = await delay.NextAsync(MonitorKind.Rss);
        var podcastInitial = await delay.NextAsync(MonitorKind.Podcast);

        Assert.Equal(ForegroundFeedScheduler.InitialDelay, rssInitial.Delay);
        Assert.Equal(ForegroundFeedScheduler.InitialDelay, podcastInitial.Delay);
        clock.Advance(ForegroundFeedScheduler.InitialDelay);
        rssInitial.Release();
        podcastInitial.Release();
        await Task.WhenAll(
                rssRan.Task,
                podcastRan.Task,
                publishedPodcast.Task,
                acknowledgedPodcast.Task)
            .WaitAsync(TimeSpan.FromSeconds(5));

        var notification = Assert.Single(published);
        Assert.Equal(MonitorKind.Podcast, notification.Kind);
        Assert.NotEmpty(notification.NewItems);
    }

    [Fact]
    public async Task RefreshRearmsOnlyChangedKindAndZeroStopsIt()
    {
        var clock = new ManualTimeProvider();
        var delay = new ControlledDelay();
        var settings = new SettingsSource(new AppSettings(
            RssCheckIntervalMinutes: 1,
            PodcastCheckIntervalMinutes: 5));
        var scheduler = new ForegroundFeedScheduler(
            settings.Get,
            (kind, cancellationToken) => Task.FromResult(EmptyResult(kind)),
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            clock,
            delay.DelayAsync);

        await scheduler.StartAsync();
        var oldRss = await delay.NextAsync(MonitorKind.Rss);
        var unchangedPodcast = await delay.NextAsync(MonitorKind.Podcast);
        settings.Set(new AppSettings(
            RssCheckIntervalMinutes: 10,
            PodcastCheckIntervalMinutes: 5));

        await scheduler.RefreshAsync();

        await oldRss.CancellationObserved.WaitAsync(TimeSpan.FromSeconds(5));
        var rearmedRss = await delay.NextAsync(MonitorKind.Rss);
        Assert.Equal(ForegroundFeedScheduler.InitialDelay, rearmedRss.Delay);
        Assert.False(delay.TryTake(MonitorKind.Podcast, out _));
        Assert.False(unchangedPodcast.CancellationObserved.IsCompleted);

        settings.Set(new AppSettings(
            RssCheckIntervalMinutes: AppSettings.CheckManually,
            PodcastCheckIntervalMinutes: 5));
        await scheduler.RefreshAsync();

        await rearmedRss.CancellationObserved.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(delay.TryTake(MonitorKind.Rss, out _));
        Assert.False(unchangedPodcast.CancellationObserved.IsCompleted);

        await scheduler.DisposeAsync();
        await unchangedPodcast.CancellationObserved.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ExpectedDueAnchorPreventsDriftAndLateWakeSkipsMissedPoints()
    {
        var clock = new ManualTimeProvider();
        var delay = new ControlledDelay();
        var settings = new SettingsSource(new AppSettings(RssCheckIntervalMinutes: 1));
        var firstRun = Completion();
        var secondRun = Completion();
        var runCount = 0;
        await using var scheduler = new ForegroundFeedScheduler(
            settings.Get,
            (kind, cancellationToken) =>
            {
                var current = Interlocked.Increment(ref runCount);
                if (current == 1)
                {
                    clock.Advance(TimeSpan.FromSeconds(20));
                    firstRun.TrySetResult(true);
                }
                else if (current == 2)
                {
                    secondRun.TrySetResult(true);
                }
                return Task.FromResult(EmptyResult(kind));
            },
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            clock,
            delay.DelayAsync);

        await scheduler.StartAsync();
        var initial = await delay.NextAsync(MonitorKind.Rss);
        clock.Advance(TimeSpan.FromSeconds(1));
        initial.Release();
        await firstRun.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var anchored = await delay.NextAsync(MonitorKind.Rss);
        Assert.Equal(TimeSpan.FromSeconds(40), anchored.Delay);

        // Simulate resume long after this requested delay. Due points at 121, 181,
        // and 241 seconds are skipped; the next expected point is 301 seconds.
        clock.Advance(TimeSpan.FromSeconds(230));
        anchored.Release();
        await secondRun.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var afterSleep = await delay.NextAsync(MonitorKind.Rss);
        Assert.Equal(TimeSpan.FromSeconds(50), afterSleep.Delay);
        Assert.Equal(2, Volatile.Read(ref runCount));
    }

    [Fact]
    public async Task BackwardWallClockChangeDoesNotDelayMonotonicSchedule()
    {
        var clock = new ManualTimeProvider();
        var delay = new ControlledDelay();
        var settings = new SettingsSource(new AppSettings(RssCheckIntervalMinutes: 1));
        var firstRun = Completion();
        await using var scheduler = new ForegroundFeedScheduler(
            settings.Get,
            (kind, cancellationToken) =>
            {
                clock.ShiftWallClock(TimeSpan.FromHours(-6));
                firstRun.TrySetResult(true);
                return Task.FromResult(EmptyResult(kind));
            },
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            clock,
            delay.DelayAsync);

        await scheduler.StartAsync();
        var initial = await delay.NextAsync(MonitorKind.Rss);
        clock.Advance(ForegroundFeedScheduler.InitialDelay);
        initial.Release();
        await firstRun.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var next = await delay.NextAsync(MonitorKind.Rss);
        Assert.Equal(TimeSpan.FromMinutes(1), next.Delay);
    }

    [Fact]
    public async Task FailedPublishIsNotAcknowledgedAndSuccessfulRetryIs()
    {
        var clock = new ManualTimeProvider();
        var delay = new ControlledDelay();
        var settings = new SettingsSource(new AppSettings(RssCheckIntervalMinutes: 1));
        var publishFailureObserved = Completion();
        var acknowledgementObserved = Completion();
        var publishAttempts = 0;
        var acknowledgementCount = 0;
        await using var scheduler = new ForegroundFeedScheduler(
            settings.Get,
            (kind, cancellationToken) => Task.FromResult(ResultWithNewItem(kind)),
            (result, cancellationToken) =>
            {
                if (Interlocked.Increment(ref publishAttempts) == 1)
                {
                    throw new IOException("Notification service is temporarily unavailable.");
                }
                return Task.CompletedTask;
            },
            (result, cancellationToken) =>
            {
                Interlocked.Increment(ref acknowledgementCount);
                acknowledgementObserved.TrySetResult(true);
                return Task.CompletedTask;
            },
            clock,
            delay.DelayAsync,
            (kind, error) => publishFailureObserved.TrySetResult(true));

        await scheduler.StartAsync();
        var first = await delay.NextAsync(MonitorKind.Rss);
        clock.Advance(ForegroundFeedScheduler.InitialDelay);
        first.Release();
        await publishFailureObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, Volatile.Read(ref acknowledgementCount));
        var retry = await delay.NextAsync(MonitorKind.Rss);
        Assert.Equal(TimeSpan.FromMinutes(1), retry.Delay);
        clock.Advance(TimeSpan.FromMinutes(1));
        retry.Release();
        await acknowledgementObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, Volatile.Read(ref publishAttempts));
        Assert.Equal(1, Volatile.Read(ref acknowledgementCount));
    }

    [Fact]
    public async Task ChangedKindWaitsForOldRunWhileOtherKindRemainsIndependent()
    {
        var clock = new ManualTimeProvider();
        var delay = new ControlledDelay();
        var settings = new SettingsSource(new AppSettings(
            RssCheckIntervalMinutes: 1,
            PodcastCheckIntervalMinutes: 1));
        var firstRssStarted = Completion();
        var releaseFirstRss = Completion();
        var secondRssFinished = Completion();
        var podcastFinished = Completion();
        var rssRuns = 0;
        var activeRss = 0;
        var maximumActiveRss = 0;
        var activeGate = new object();
        await using var scheduler = new ForegroundFeedScheduler(
            settings.Get,
            async (kind, cancellationToken) =>
            {
                if (kind == MonitorKind.Podcast)
                {
                    podcastFinished.TrySetResult(true);
                    return EmptyResult(kind);
                }

                var invocation = Interlocked.Increment(ref rssRuns);
                lock (activeGate)
                {
                    activeRss++;
                    maximumActiveRss = Math.Max(maximumActiveRss, activeRss);
                }
                try
                {
                    if (invocation == 1)
                    {
                        firstRssStarted.TrySetResult(true);
                        await releaseFirstRss.Task.ConfigureAwait(false);
                    }
                    return EmptyResult(kind);
                }
                finally
                {
                    lock (activeGate)
                    {
                        activeRss--;
                    }
                    if (invocation == 2)
                    {
                        secondRssFinished.TrySetResult(true);
                    }
                }
            },
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            clock,
            delay.DelayAsync);

        await scheduler.StartAsync();
        var rssInitial = await delay.NextAsync(MonitorKind.Rss);
        var podcastInitial = await delay.NextAsync(MonitorKind.Podcast);
        clock.Advance(TimeSpan.FromSeconds(1));
        rssInitial.Release();
        podcastInitial.Release();
        await Task.WhenAll(firstRssStarted.Task, podcastFinished.Task)
            .WaitAsync(TimeSpan.FromSeconds(5));

        var oldPodcastNext = await delay.NextAsync(MonitorKind.Podcast);
        settings.Set(new AppSettings(
            RssCheckIntervalMinutes: 5,
            PodcastCheckIntervalMinutes: 5));
        var refresh = scheduler.RefreshAsync();
        Assert.False(refresh.IsCompleted);
        Assert.False(delay.TryTake(MonitorKind.Rss, out _));

        await oldPodcastNext.CancellationObserved.WaitAsync(TimeSpan.FromSeconds(5));
        var rearmedPodcast = await delay.NextAsync(MonitorKind.Podcast);
        Assert.Equal(ForegroundFeedScheduler.InitialDelay, rearmedPodcast.Delay);
        Assert.False(refresh.IsCompleted);

        releaseFirstRss.TrySetResult(true);
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));
        var rearmedRss = await delay.NextAsync(MonitorKind.Rss);
        Assert.Equal(ForegroundFeedScheduler.InitialDelay, rearmedRss.Delay);
        clock.Advance(ForegroundFeedScheduler.InitialDelay);
        rearmedRss.Release();
        await secondRssFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));

        lock (activeGate)
        {
            Assert.Equal(1, maximumActiveRss);
            Assert.Equal(0, activeRss);
        }
    }

    [Fact]
    public async Task StopPreventsPublishAfterCancellationAndDisposeIsIdempotent()
    {
        var clock = new ManualTimeProvider();
        var delay = new ControlledDelay();
        var settings = new SettingsSource(new AppSettings(RssCheckIntervalMinutes: 1));
        var runStarted = Completion();
        var releaseRun = Completion();
        var publishCount = 0;
        var scheduler = new ForegroundFeedScheduler(
            settings.Get,
            async (kind, cancellationToken) =>
            {
                runStarted.TrySetResult(true);
                await releaseRun.Task.ConfigureAwait(false);
                return ResultWithNewItem(kind);
            },
            (result, cancellationToken) =>
            {
                Interlocked.Increment(ref publishCount);
                return Task.CompletedTask;
            },
            (result, cancellationToken) =>
            {
                throw new Xunit.Sdk.XunitException(
                    "A cancelled result must not be acknowledged.");
            },
            clock,
            delay.DelayAsync);

        await scheduler.StartAsync();
        var initial = await delay.NextAsync(MonitorKind.Rss);
        clock.Advance(ForegroundFeedScheduler.InitialDelay);
        initial.Release();
        await runStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var stopping = scheduler.StopAsync();
        Assert.False(stopping.IsCompleted);
        releaseRun.TrySetResult(true);
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        await scheduler.StopAsync();

        Assert.Equal(0, Volatile.Read(ref publishCount));
        await scheduler.DisposeAsync();
        await scheduler.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => scheduler.StartAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => scheduler.RefreshAsync());
    }

    private static FeedMonitorResult EmptyResult(MonitorKind kind) => new(
        kind,
        Array.Empty<NewFeedItem>(),
        Array.Empty<FeedMonitorFailure>());

    private static FeedMonitorResult ResultWithNewItem(MonitorKind kind)
    {
        var subscriptionKind = kind == MonitorKind.Rss
            ? SubscriptionKind.Rss
            : SubscriptionKind.Podcast;
        var subscription = new FeedSubscription(
            Guid.NewGuid(),
            "Feed",
            new Uri("https://feeds.example.test/source"),
            subscriptionKind);
        var item = new FeedItem(
            "New item",
            new Uri("https://example.test/item"),
            "new-item",
            null,
            null,
            kind == MonitorKind.Podcast
                ? new Uri("https://media.example.test/item.mp3")
                : null,
            kind == MonitorKind.Podcast ? "audio/mpeg" : null,
            null);
        return new FeedMonitorResult(
            kind,
            [new NewFeedItem(kind, subscription, item, "new-item")],
            Array.Empty<FeedMonitorFailure>());
    }

    private static TaskCompletionSource<bool> Completion() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class SettingsSource(AppSettings settings)
    {
        private readonly object _gate = new();
        private AppSettings _settings = settings;

        public AppSettings Get()
        {
            lock (_gate)
            {
                return _settings;
            }
        }

        public void Set(AppSettings value)
        {
            lock (_gate)
            {
                _settings = value;
            }
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private readonly object _gate = new();
        private DateTimeOffset _now = DateTimeOffset.Parse("2026-09-01T12:00:00Z");
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow()
        {
            lock (_gate)
            {
                return _now;
            }
        }

        public override long GetTimestamp()
        {
            lock (_gate)
            {
                return _timestamp;
            }
        }

        public void Advance(TimeSpan value)
        {
            lock (_gate)
            {
                _now += value;
                _timestamp = checked(_timestamp + value.Ticks);
            }
        }

        public void ShiftWallClock(TimeSpan value)
        {
            lock (_gate)
            {
                _now += value;
            }
        }
    }

    private sealed class ControlledDelay
    {
        private readonly IReadOnlyDictionary<MonitorKind, Channel<DelayRequest>> _requests =
            new Dictionary<MonitorKind, Channel<DelayRequest>>
            {
                [MonitorKind.Rss] = Channel.CreateUnbounded<DelayRequest>(),
                [MonitorKind.Podcast] = Channel.CreateUnbounded<DelayRequest>(),
            };

        public async Task DelayAsync(
            MonitorKind kind,
            TimeSpan delay,
            CancellationToken cancellationToken)
        {
            var request = new DelayRequest(delay);
            if (!_requests[kind].Writer.TryWrite(request))
            {
                throw new InvalidOperationException("The test delay queue is closed.");
            }

            await request.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task<DelayRequest> NextAsync(MonitorKind kind) =>
            await _requests[kind].Reader.ReadAsync().AsTask()
                .WaitAsync(TimeSpan.FromSeconds(5));

        public bool TryTake(MonitorKind kind, out DelayRequest? request) =>
            _requests[kind].Reader.TryRead(out request);
    }

    private sealed class DelayRequest(TimeSpan delay)
    {
        private readonly TaskCompletionSource<bool> _release = Completion();
        private readonly TaskCompletionSource<bool> _cancellationObserved = Completion();

        public TimeSpan Delay { get; } = delay;

        public Task CancellationObserved => _cancellationObserved.Task;

        public void Release() => _release.TrySetResult(true);

        public async Task WaitAsync(CancellationToken cancellationToken)
        {
            try
            {
                await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _cancellationObserved.TrySetResult(true);
                throw;
            }
        }
    }
}
