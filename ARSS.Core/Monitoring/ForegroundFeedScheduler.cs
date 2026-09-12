using ARSS.Core.Storage;

namespace ARSS.Core.Monitoring;

public delegate Task<FeedMonitorResult> FeedMonitorRunOnceAsync(
    MonitorKind kind,
    CancellationToken cancellationToken);

public delegate Task FeedMonitorResultPublisherAsync(
    FeedMonitorResult result,
    CancellationToken cancellationToken);

public delegate Task FeedMonitorResultAcknowledgerAsync(
    FeedMonitorResult result,
    CancellationToken cancellationToken);

public delegate Task ForegroundFeedDelayAsync(
    MonitorKind kind,
    TimeSpan delay,
    CancellationToken cancellationToken);

public delegate void ForegroundFeedSchedulerErrorHandler(
    MonitorKind kind,
    Exception error);

public sealed class ForegroundFeedScheduler : IDisposable, IAsyncDisposable
{
    public static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(1);

    private readonly Func<AppSettings> _settingsProvider;
    private readonly FeedMonitorRunOnceAsync _runOnceAsync;
    private readonly FeedMonitorResultPublisherAsync _publishAsync;
    private readonly FeedMonitorResultAcknowledgerAsync _acknowledgeAsync;
    private readonly TimeProvider _timeProvider;
    private readonly ForegroundFeedDelayAsync _delayAsync;
    private readonly ForegroundFeedSchedulerErrorHandler? _errorHandler;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly TaskCompletionSource<bool> _disposeCompletion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Worker? _rssWorker;
    private Worker? _podcastWorker;
    private int _rssIntervalMinutes;
    private int _podcastIntervalMinutes;
    private int _disposeRequested;
    private bool _started;

    public ForegroundFeedScheduler(
        Func<AppSettings> settingsProvider,
        FeedMonitorRunOnceAsync runOnceAsync,
        FeedMonitorResultPublisherAsync publishAsync,
        FeedMonitorResultAcknowledgerAsync acknowledgeAsync,
        TimeProvider? timeProvider = null,
        ForegroundFeedDelayAsync? delayAsync = null,
        ForegroundFeedSchedulerErrorHandler? errorHandler = null)
    {
        ArgumentNullException.ThrowIfNull(settingsProvider);
        ArgumentNullException.ThrowIfNull(runOnceAsync);
        ArgumentNullException.ThrowIfNull(publishAsync);
        ArgumentNullException.ThrowIfNull(acknowledgeAsync);

        _settingsProvider = settingsProvider;
        _runOnceAsync = runOnceAsync;
        _publishAsync = publishAsync;
        _acknowledgeAsync = acknowledgeAsync;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _delayAsync = delayAsync ?? DefaultDelayAsync;
        _errorHandler = errorHandler;
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposeRequested();
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposeRequested();
            if (_started)
            {
                return;
            }

            var intervals = ReadIntervals();
            _rssIntervalMinutes = intervals.Rss;
            _podcastIntervalMinutes = intervals.Podcast;
            _started = true;
            _rssWorker = CreateWorker(MonitorKind.Rss, _rssIntervalMinutes);
            _podcastWorker = CreateWorker(MonitorKind.Podcast, _podcastIntervalMinutes);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposeRequested();
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposeRequested();
            if (!_started)
            {
                return;
            }

            var intervals = ReadIntervals();
            var rssChanged = intervals.Rss != _rssIntervalMinutes;
            var podcastChanged = intervals.Podcast != _podcastIntervalMinutes;
            if (!rssChanged && !podcastChanged)
            {
                return;
            }

            var oldRss = rssChanged ? DetachWorker(MonitorKind.Rss) : null;
            var oldPodcast = podcastChanged ? DetachWorker(MonitorKind.Podcast) : null;
            _rssIntervalMinutes = intervals.Rss;
            _podcastIntervalMinutes = intervals.Podcast;

            Cancel(oldRss);
            Cancel(oldPodcast);
            await Task.WhenAll(
                ReplaceWorkerAsync(
                    MonitorKind.Rss,
                    oldRss,
                    _rssIntervalMinutes,
                    rssChanged),
                ReplaceWorkerAsync(
                    MonitorKind.Podcast,
                    oldPodcast,
                    _podcastIntervalMinutes,
                    podcastChanged)).ConfigureAwait(false);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposeRequested();
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposeRequested();
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task StopCoreAsync()
    {
        if (!_started)
        {
            return;
        }

        _started = false;
        _rssIntervalMinutes = AppSettings.CheckManually;
        _podcastIntervalMinutes = AppSettings.CheckManually;
        var rss = DetachWorker(MonitorKind.Rss);
        var podcast = DetachWorker(MonitorKind.Podcast);
        Cancel(rss);
        Cancel(podcast);
        await AwaitWorkersAsync(rss, podcast).ConfigureAwait(false);
    }

    private Worker? CreateWorker(MonitorKind kind, int intervalMinutes)
    {
        if (intervalMinutes == AppSettings.CheckManually)
        {
            return null;
        }

        var cancellation = new CancellationTokenSource();
        return new Worker(
            cancellation,
            RunLoopAsync(kind, intervalMinutes, cancellation.Token));
    }

    private async Task ReplaceWorkerAsync(
        MonitorKind kind,
        Worker? previous,
        int intervalMinutes,
        bool changed)
    {
        if (!changed)
        {
            return;
        }

        await AwaitWorkerAsync(previous).ConfigureAwait(false);
        var replacement = CreateWorker(kind, intervalMinutes);
        if (kind == MonitorKind.Rss)
        {
            _rssWorker = replacement;
        }
        else
        {
            _podcastWorker = replacement;
        }
    }

    private async Task RunLoopAsync(
        MonitorKind kind,
        int intervalMinutes,
        CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromMinutes(intervalMinutes);
        var anchorTimestamp = _timeProvider.GetTimestamp();
        var expectedElapsed = InitialDelay;

        while (true)
        {
            await DelayUntilAsync(
                kind,
                anchorTimestamp,
                expectedElapsed,
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var result = await _runOnceAsync(kind, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (result.NewItems.Count > 0)
                {
                    await _publishAsync(result, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    await _acknowledgeAsync(result, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error)
            {
                ReportError(kind, error);
            }

            var elapsed = _timeProvider.GetElapsedTime(
                anchorTimestamp,
                _timeProvider.GetTimestamp());
            expectedElapsed = NextExpectedElapsed(expectedElapsed, interval, elapsed);
        }
    }

    private async Task DelayUntilAsync(
        MonitorKind kind,
        long anchorTimestamp,
        TimeSpan expectedElapsed,
        CancellationToken cancellationToken)
    {
        var elapsed = _timeProvider.GetElapsedTime(
            anchorTimestamp,
            _timeProvider.GetTimestamp());
        var delay = expectedElapsed - elapsed;
        if (delay > TimeSpan.Zero)
        {
            await _delayAsync(kind, delay, cancellationToken).ConfigureAwait(false);
        }
    }

    private Task DefaultDelayAsync(
        MonitorKind _,
        TimeSpan delay,
        CancellationToken cancellationToken) =>
        Task.Delay(delay, _timeProvider, cancellationToken);

    private static TimeSpan NextExpectedElapsed(
        TimeSpan previousElapsed,
        TimeSpan interval,
        TimeSpan elapsed)
    {
        var next = previousElapsed + interval;
        if (next >= elapsed)
        {
            return next;
        }

        var missedIntervals = ((elapsed - next).Ticks / interval.Ticks) + 1;
        return next + TimeSpan.FromTicks(checked(missedIntervals * interval.Ticks));
    }

    private (int Rss, int Podcast) ReadIntervals()
    {
        var settings = _settingsProvider()
            ?? throw new InvalidOperationException("The settings provider returned null.");
        return (
            AppSettings.NormalizeCheckInterval(settings.RssCheckIntervalMinutes),
            AppSettings.NormalizeCheckInterval(settings.PodcastCheckIntervalMinutes));
    }

    private Worker? DetachWorker(MonitorKind kind)
    {
        if (kind == MonitorKind.Rss)
        {
            var worker = _rssWorker;
            _rssWorker = null;
            return worker;
        }

        var podcastWorker = _podcastWorker;
        _podcastWorker = null;
        return podcastWorker;
    }

    private static void Cancel(Worker? worker)
    {
        worker?.Cancellation.Cancel();
    }

    private static async Task AwaitWorkersAsync(Worker? first, Worker? second)
    {
        await Task.WhenAll(AwaitWorkerAsync(first), AwaitWorkerAsync(second)).ConfigureAwait(false);
    }

    private static async Task AwaitWorkerAsync(Worker? worker)
    {
        if (worker is null)
        {
            return;
        }

        try
        {
            await worker.Loop.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (worker.Cancellation.IsCancellationRequested)
        {
        }
        finally
        {
            worker.Cancellation.Dispose();
        }
    }

    private void ReportError(MonitorKind kind, Exception error)
    {
        try
        {
            _errorHandler?.Invoke(kind, error);
        }
        catch
        {
            // An observer must not permanently stop automatic checks.
        }
    }

    private void ThrowIfDisposeRequested()
    {
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposeRequested) != 0,
            this);
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeRequested, 1) != 0)
        {
            await _disposeCompletion.Task.ConfigureAwait(false);
            return;
        }

        try
        {
            await _lifecycle.WaitAsync().ConfigureAwait(false);
            try
            {
                await StopCoreAsync().ConfigureAwait(false);
            }
            finally
            {
                _lifecycle.Release();
            }

            _disposeCompletion.TrySetResult(true);
        }
        catch (Exception error)
        {
            _disposeCompletion.TrySetException(error);
            throw;
        }

        GC.SuppressFinalize(this);
    }

    private sealed record Worker(
        CancellationTokenSource Cancellation,
        Task Loop);
}
