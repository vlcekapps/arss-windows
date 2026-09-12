namespace ARSS.Core.Monitoring;

/// <summary>
/// Keeps fetch, publish and checkpoint acknowledgement in one cross-process lease.
/// File sharing, unlike thread-affine Mutex ownership, is safe across async awaits.
/// </summary>
public sealed class BackgroundMonitorTransaction(string dataDirectory)
{
    public async Task<FeedMonitorResult> ExecuteAsync(
        MonitorKind kind, FeedMonitorRunOnceAsync fetch, FeedMonitorResultPublisherAsync publish,
        FeedMonitorResultAcknowledgerAsync acknowledge, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(dataDirectory);
        using var lease = TryAcquireLease(Path.Combine(dataDirectory,
            $".monitor-{BackgroundTaskPolicy.KindArgument(kind)}.lock"));
        if (lease is null)
            return new FeedMonitorResult(kind, [], [], SkippedBecauseBusy: true);

        var result = await fetch(kind, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result.NewItems.Count > 0)
        {
            await publish(result, cancellationToken).ConfigureAwait(false);
            // Delivery succeeded. A closing UI or a changed interval must not leave
            // that delivered batch unacknowledged and notify it again next time.
            // Keep the lease until this bounded, independent finalization finishes.
            using var acknowledgementTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await acknowledge(result, acknowledgementTimeout.Token).ConfigureAwait(false);
        }

        // These notifications have already been published under the lease. A caller
        // using ForegroundFeedScheduler must not publish the same result again.
        return new FeedMonitorResult(kind, [], result.Failures,
            result.SkippedBecauseBusy, result.SkippedBecauseNotificationsUnavailable);
    }

    public static FileStream? TryAcquireLease(string path)
    {
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
        {
            return null;
        }
    }
}
