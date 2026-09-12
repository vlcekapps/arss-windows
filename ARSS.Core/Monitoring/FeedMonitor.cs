using System.Security.Cryptography;
using System.Text;
using ARSS.Core.Feeds;

namespace ARSS.Core.Monitoring;

public enum MonitorKind
{
    Rss,
    Podcast,
}

public static class FeedItemIdentity
{
    public const int MaximumInlineCodePoints = 512;

    private const char UnitSeparator = '\u001f';

    public static string Create(FeedItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        var sourceId = NonBlank(item.SourceId);
        if (sourceId is not null)
        {
            return Bounded("id", sourceId);
        }

        var articleUrl = UriText(item.Url);
        if (articleUrl is not null)
        {
            return Bounded("url", articleUrl);
        }

        var mediaUrl = UriText(item.MediaUrl);
        if (mediaUrl is not null)
        {
            return Bounded("media", mediaUrl);
        }

        return $"text:{Sha256($"{item.Title}{UnitSeparator}{item.PublishedText ?? string.Empty}")}";
    }

    private static string Bounded(string kind, string value) =>
        ExceedsCodePointLimit(value, MaximumInlineCodePoints)
            ? $"{kind}-hash:{Sha256(value)}"
            : $"{kind}:{value}";

    private static bool ExceedsCodePointLimit(string value, int maximum)
    {
        var count = 0;
        foreach (var _ in value.EnumerateRunes())
        {
            count++;
            if (count > maximum)
            {
                return true;
            }
        }

        return false;
    }

    private static string? UriText(Uri? value)
    {
        if (value is null)
        {
            return null;
        }

        var text = value.IsAbsoluteUri ? value.AbsoluteUri : value.OriginalString;
        return NonBlank(text);
    }

    private static string? NonBlank(string? value)
    {
        var normalized = value?.Trim();
        return string.IsNullOrEmpty(normalized) ? null : normalized;
    }

    private static string Sha256(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

public enum CheckpointEdge
{
    Unknown,
    Start,
    End,
}

public sealed class CheckpointState
{
    public const int MaximumIdsPerFeed = 256;

    public CheckpointState(
        IEnumerable<string> ids,
        CheckpointEdge edge = CheckpointEdge.Unknown,
        bool complete = true)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (!Enum.IsDefined(edge))
        {
            throw new ArgumentOutOfRangeException(nameof(edge));
        }

        var snapshot = ids.ToArray();
        if (snapshot.Length > MaximumIdsPerFeed)
        {
            throw new ArgumentException(
                $"A checkpoint may contain at most {MaximumIdsPerFeed} identities.",
                nameof(ids));
        }
        if (snapshot.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("Checkpoint identities must not be blank.", nameof(ids));
        }

        Ids = Array.AsReadOnly(snapshot);
        Edge = edge;
        Complete = complete;
    }

    public IReadOnlyList<string> Ids { get; }

    public CheckpointEdge Edge { get; }

    public bool Complete { get; }
}

public sealed record CheckpointDecision(
    IReadOnlyList<string> NewIds,
    CheckpointState State);

public sealed record CheckpointResult(
    bool IsBaseline,
    IReadOnlyList<string> NewIds);

public sealed class PendingCheckpointSnapshot
{
    internal PendingCheckpointSnapshot(
        MonitorKind kind,
        Uri feedUrl,
        CheckpointState expectedState,
        CheckpointState state)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }
        ArgumentNullException.ThrowIfNull(feedUrl);
        ArgumentNullException.ThrowIfNull(expectedState);
        ArgumentNullException.ThrowIfNull(state);
        _ = CheckpointKeys.Create(kind, feedUrl);

        Kind = kind;
        FeedUrl = feedUrl;
        ExpectedState = Copy(expectedState);
        State = Copy(state);
    }

    public MonitorKind Kind { get; }

    public Uri FeedUrl { get; }

    public CheckpointState State { get; }

    internal CheckpointState ExpectedState { get; }

    private static CheckpointState Copy(CheckpointState value) =>
        new(value.Ids, value.Edge, value.Complete);
}

public sealed class CheckpointPreparation
{
    internal CheckpointPreparation(
        bool isBaseline,
        IEnumerable<string> newIds,
        PendingCheckpointSnapshot? pendingCheckpoint)
    {
        ArgumentNullException.ThrowIfNull(newIds);
        IsBaseline = isBaseline;
        NewIds = Array.AsReadOnly(newIds.ToArray());
        PendingCheckpoint = pendingCheckpoint;
    }

    public bool IsBaseline { get; }

    public IReadOnlyList<string> NewIds { get; }

    public PendingCheckpointSnapshot? PendingCheckpoint { get; }
}

public static class CheckpointPolicy
{
    public static CheckpointDecision Evaluate(
        CheckpointState? previous,
        IEnumerable<string> currentIds)
    {
        ArgumentNullException.ThrowIfNull(currentIds);

        var current = UniqueNonBlank(currentIds);
        var currentComplete = current.Count <= CheckpointState.MaximumIdsPerFeed;
        IReadOnlyList<string> tracked;
        if (currentComplete)
        {
            tracked = current;
        }
        else
        {
            var firstHalf = CheckpointState.MaximumIdsPerFeed / 2;
            tracked = current
                .Take(firstHalf)
                .Concat(current.TakeLast(CheckpointState.MaximumIdsPerFeed - firstHalf))
                .ToArray();
        }

        var previousIds = previous?.Ids ?? Array.Empty<string>();
        var previousSet = previousIds.ToHashSet(StringComparer.Ordinal);
        var nextEdge = previous?.Edge ?? CheckpointEdge.Unknown;
        IReadOnlyList<string> newIds;

        if (previous is null)
        {
            nextEdge = CheckpointEdge.Unknown;
            newIds = Array.Empty<string>();
        }
        else if (previous.Complete && currentComplete)
        {
            newIds = current.Where(identity => !previousSet.Contains(identity)).ToArray();
        }
        else
        {
            var knownIndices = current
                .Select((identity, index) => (identity, index))
                .Where(value => previousSet.Contains(value.identity))
                .Select(value => value.index)
                .ToArray();
            if (knownIndices.Length == 0)
            {
                nextEdge = CheckpointEdge.Unknown;
                newIds = Array.Empty<string>();
            }
            else
            {
                var firstKnown = knownIndices[0];
                var lastKnown = knownIndices[^1];
                var prefix = current
                    .Take(firstKnown)
                    .Where(identity => !previousSet.Contains(identity))
                    .ToArray();
                var suffix = current
                    .Skip(lastKnown + 1)
                    .Where(identity => !previousSet.Contains(identity))
                    .ToArray();
                if (previous.Edge == CheckpointEdge.Start)
                {
                    newIds = prefix;
                }
                else if (previous.Edge == CheckpointEdge.End)
                {
                    newIds = suffix;
                }
                else if (prefix.Length > 0 && suffix.Length == 0)
                {
                    nextEdge = CheckpointEdge.Start;
                    newIds = prefix;
                }
                else if (suffix.Length > 0 && prefix.Length == 0)
                {
                    nextEdge = CheckpointEdge.End;
                    newIds = suffix;
                }
                else
                {
                    newIds = Array.Empty<string>();
                }
            }
        }

        var retained = new List<string>(CheckpointState.MaximumIdsPerFeed);
        var retainedSet = new HashSet<string>(StringComparer.Ordinal);
        foreach (var identity in tracked.Concat(previousIds))
        {
            if (retained.Count == CheckpointState.MaximumIdsPerFeed)
            {
                break;
            }
            if (retainedSet.Add(identity))
            {
                retained.Add(identity);
            }
        }

        return new CheckpointDecision(
            newIds,
            new CheckpointState(retained, nextEdge, currentComplete));
    }

    private static IReadOnlyList<string> UniqueNonBlank(IEnumerable<string> values)
    {
        var result = new List<string>();
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value) || !known.Add(value))
            {
                continue;
            }
            result.Add(value);
        }

        return result;
    }
}

public interface ICheckpointStore
{
    Task<CheckpointState?> LoadAsync(
        MonitorKind kind,
        Uri feedUrl,
        CancellationToken cancellationToken = default);

    Task<CheckpointResult> RecordSuccessfulFetchAsync(
        MonitorKind kind,
        Uri feedUrl,
        IEnumerable<string> currentIds,
        CancellationToken cancellationToken = default);

    Task<CheckpointPreparation> PrepareSuccessfulFetchAsync(
        MonitorKind kind,
        Uri feedUrl,
        IEnumerable<string> currentIds,
        CancellationToken cancellationToken = default);

    Task AcknowledgeAsync(
        PendingCheckpointSnapshot pendingCheckpoint,
        CancellationToken cancellationToken = default);
}

public sealed class MemoryCheckpointStore : ICheckpointStore, IDisposable
{
    private readonly Dictionary<string, CheckpointState> _states =
        new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<CheckpointState?> LoadAsync(
        MonitorKind kind,
        Uri feedUrl,
        CancellationToken cancellationToken = default)
    {
        var key = CheckpointKeys.Create(kind, feedUrl);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _states.GetValueOrDefault(key);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CheckpointResult> RecordSuccessfulFetchAsync(
        MonitorKind kind,
        Uri feedUrl,
        IEnumerable<string> currentIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(currentIds);
        var snapshot = currentIds.ToArray();
        var key = CheckpointKeys.Create(kind, feedUrl);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _states.TryGetValue(key, out var previous);
            var decision = CheckpointPolicy.Evaluate(previous, snapshot);
            _states[key] = decision.State;
            return new CheckpointResult(previous is null, decision.NewIds);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CheckpointPreparation> PrepareSuccessfulFetchAsync(
        MonitorKind kind,
        Uri feedUrl,
        IEnumerable<string> currentIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(currentIds);
        var snapshot = currentIds.ToArray();
        var key = CheckpointKeys.Create(kind, feedUrl);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _states.TryGetValue(key, out var previous);
            var decision = CheckpointPolicy.Evaluate(previous, snapshot);
            if (previous is null || decision.NewIds.Count == 0)
            {
                _states[key] = decision.State;
                return new CheckpointPreparation(
                    previous is null,
                    decision.NewIds,
                    pendingCheckpoint: null);
            }

            return new CheckpointPreparation(
                isBaseline: false,
                decision.NewIds,
                new PendingCheckpointSnapshot(kind, feedUrl, previous, decision.State));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task AcknowledgeAsync(
        PendingCheckpointSnapshot pendingCheckpoint,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pendingCheckpoint);
        var key = CheckpointKeys.Create(
            pendingCheckpoint.Kind,
            pendingCheckpoint.FeedUrl);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _states.TryGetValue(key, out var current);
            if (CheckpointStates.Equivalent(current, pendingCheckpoint.ExpectedState))
            {
                _states[key] = pendingCheckpoint.State;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}

public sealed record NewFeedItem(
    MonitorKind Kind,
    FeedSubscription Subscription,
    FeedItem Item,
    string StableId);

public sealed record FeedMonitorFailure(
    FeedSubscription? Subscription,
    Exception Error);

public sealed record FeedMonitorResult
{
    public FeedMonitorResult(
        MonitorKind Kind,
        IReadOnlyList<NewFeedItem> NewItems,
        IReadOnlyList<FeedMonitorFailure> Failures,
        bool SkippedBecauseBusy = false,
        bool SkippedBecauseNotificationsUnavailable = false,
        IReadOnlyList<PendingCheckpointSnapshot>? PendingCheckpoints = null)
    {
        ArgumentNullException.ThrowIfNull(NewItems);
        ArgumentNullException.ThrowIfNull(Failures);
        this.Kind = Kind;
        this.NewItems = Array.AsReadOnly(NewItems.ToArray());
        this.Failures = Array.AsReadOnly(Failures.ToArray());
        this.SkippedBecauseBusy = SkippedBecauseBusy;
        this.SkippedBecauseNotificationsUnavailable =
            SkippedBecauseNotificationsUnavailable;
        this.PendingCheckpoints = Array.AsReadOnly(
            (PendingCheckpoints ?? Array.Empty<PendingCheckpointSnapshot>()).ToArray());
    }

    public MonitorKind Kind { get; }

    public IReadOnlyList<NewFeedItem> NewItems { get; }

    public IReadOnlyList<FeedMonitorFailure> Failures { get; }

    public bool SkippedBecauseBusy { get; }

    public bool SkippedBecauseNotificationsUnavailable { get; }

    public IReadOnlyList<PendingCheckpointSnapshot> PendingCheckpoints { get; }
}

public delegate Task<ParsedFeed> FeedFetchAsync(
    Uri url,
    CancellationToken cancellationToken);

public delegate Task<IReadOnlyList<FeedSubscription>> SubscriptionLoadAsync(
    CancellationToken cancellationToken);

public delegate bool NotificationAvailability(MonitorKind kind);

public sealed class FeedMonitor : IDisposable
{
    private readonly FeedFetchAsync _fetchFeed;
    private readonly SubscriptionLoadAsync _loadSubscriptions;
    private readonly ICheckpointStore _checkpoints;
    private readonly NotificationAvailability _canNotify;
    private readonly SemaphoreSlim _rssRun = new(1, 1);
    private readonly SemaphoreSlim _podcastRun = new(1, 1);

    public FeedMonitor(
        FeedFetchAsync fetchFeed,
        SubscriptionLoadAsync loadSubscriptions,
        ICheckpointStore checkpoints,
        NotificationAvailability? canNotify = null)
    {
        ArgumentNullException.ThrowIfNull(fetchFeed);
        ArgumentNullException.ThrowIfNull(loadSubscriptions);
        ArgumentNullException.ThrowIfNull(checkpoints);
        _fetchFeed = fetchFeed;
        _loadSubscriptions = loadSubscriptions;
        _checkpoints = checkpoints;
        _canNotify = canNotify ?? (_ => true);
    }

    public async Task<FeedMonitorResult> RunOnceAsync(
        MonitorKind kind,
        CancellationToken cancellationToken = default)
    {
        ValidateKind(kind);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (!_canNotify(kind))
            {
                return NotificationsUnavailable(kind);
            }
        }
        catch (Exception error)
        {
            return new FeedMonitorResult(
                kind,
                Array.Empty<NewFeedItem>(),
                [new FeedMonitorFailure(null, error)],
                SkippedBecauseNotificationsUnavailable: true);
        }

        var runGate = RunGate(kind);
        if (!await runGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return new FeedMonitorResult(
                kind,
                Array.Empty<NewFeedItem>(),
                Array.Empty<FeedMonitorFailure>(),
                SkippedBecauseBusy: true);
        }

        try
        {
            IReadOnlyList<FeedSubscription> subscriptions;
            try
            {
                subscriptions = await _loadSubscriptions(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error)
            {
                return new FeedMonitorResult(
                    kind,
                    Array.Empty<NewFeedItem>(),
                    [new FeedMonitorFailure(null, error)]);
            }

            var newItems = new List<NewFeedItem>();
            var failures = new List<FeedMonitorFailure>();
            var pendingCheckpoints = new List<PendingCheckpointSnapshot>();
            foreach (var subscription in subscriptions.Where(value =>
                         value.Kind == SubscriptionKindFor(kind)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var feed = await _fetchFeed(subscription.Url, cancellationToken)
                        .ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    var indexed = IndexEligible(kind, feed.Items);
                    var checkpoint = await _checkpoints.PrepareSuccessfulFetchAsync(
                        kind,
                        subscription.Url,
                        indexed.Ids,
                        cancellationToken).ConfigureAwait(false);
                    if (checkpoint.IsBaseline)
                    {
                        continue;
                    }

                    foreach (var identity in checkpoint.NewIds)
                    {
                        if (indexed.Items.TryGetValue(identity, out var item))
                        {
                            newItems.Add(new NewFeedItem(kind, subscription, item, identity));
                        }
                    }

                    if (checkpoint.PendingCheckpoint is not null)
                    {
                        pendingCheckpoints.Add(checkpoint.PendingCheckpoint);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception error)
                {
                    failures.Add(new FeedMonitorFailure(subscription, error));
                }
            }

            return new FeedMonitorResult(
                kind,
                newItems,
                failures,
                PendingCheckpoints: pendingCheckpoints);
        }
        finally
        {
            runGate.Release();
        }
    }

    public async Task<CheckpointResult> RecordManualCheckpointAsync(
        MonitorKind kind,
        Uri feedUrl,
        ParsedFeed feed,
        CancellationToken cancellationToken = default)
    {
        ValidateKind(kind);
        ArgumentNullException.ThrowIfNull(feedUrl);
        ArgumentNullException.ThrowIfNull(feed);
        cancellationToken.ThrowIfCancellationRequested();
        var indexed = IndexEligible(kind, feed.Items);
        return await _checkpoints.RecordSuccessfulFetchAsync(
            kind,
            feedUrl,
            indexed.Ids,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task AcknowledgeAsync(
        FeedMonitorResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ValidateKind(result.Kind);
        cancellationToken.ThrowIfCancellationRequested();
        if (result.PendingCheckpoints.Count == 0)
        {
            return;
        }

        var runGate = RunGate(result.Kind);
        await runGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var pendingCheckpoint in result.PendingCheckpoints)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (pendingCheckpoint.Kind != result.Kind)
                {
                    throw new ArgumentException(
                        "A pending checkpoint kind does not match its monitor result.",
                        nameof(result));
                }

                await _checkpoints.AcknowledgeAsync(
                    pendingCheckpoint,
                    cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            runGate.Release();
        }
    }

    private static FeedMonitorResult NotificationsUnavailable(MonitorKind kind) => new(
        kind,
        Array.Empty<NewFeedItem>(),
        Array.Empty<FeedMonitorFailure>(),
        SkippedBecauseNotificationsUnavailable: true);

    private static IndexedItems IndexEligible(
        MonitorKind kind,
        IEnumerable<FeedItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var ids = new List<string>();
        var indexed = new Dictionary<string, FeedItem>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item is null || kind == MonitorKind.Podcast && item.MediaUrl is null)
            {
                continue;
            }

            var identity = FeedItemIdentity.Create(item);
            if (indexed.TryAdd(identity, item))
            {
                ids.Add(identity);
            }
        }

        return new IndexedItems(ids, indexed);
    }

    private SemaphoreSlim RunGate(MonitorKind kind) =>
        kind == MonitorKind.Rss ? _rssRun : _podcastRun;

    private static SubscriptionKind SubscriptionKindFor(MonitorKind kind) =>
        kind == MonitorKind.Rss ? SubscriptionKind.Rss : SubscriptionKind.Podcast;

    private static void ValidateKind(MonitorKind kind)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    public void Dispose()
    {
        _rssRun.Dispose();
        _podcastRun.Dispose();
    }

    private sealed record IndexedItems(
        IReadOnlyList<string> Ids,
        IReadOnlyDictionary<string, FeedItem> Items);
}

internal static class CheckpointStates
{
    public static bool Equivalent(CheckpointState? first, CheckpointState? second)
    {
        if (ReferenceEquals(first, second))
        {
            return true;
        }
        if (first is null || second is null)
        {
            return false;
        }

        return first.Edge == second.Edge &&
               first.Complete == second.Complete &&
               first.Ids.SequenceEqual(second.Ids, StringComparer.Ordinal);
    }
}

internal static class CheckpointKeys
{
    public static string Create(MonitorKind kind, Uri feedUrl)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }
        ArgumentNullException.ThrowIfNull(feedUrl);
        if (!feedUrl.IsAbsoluteUri ||
            (feedUrl.Scheme != Uri.UriSchemeHttp && feedUrl.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(feedUrl.Host) ||
            !string.IsNullOrEmpty(feedUrl.UserInfo))
        {
            throw new ArgumentException(
                "Checkpoint feed URL must be absolute HTTP(S) without credentials.",
                nameof(feedUrl));
        }

        var digest = Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(feedUrl.AbsoluteUri)));
        return $"{kind.ToString().ToLowerInvariant()}:{digest}";
    }
}
