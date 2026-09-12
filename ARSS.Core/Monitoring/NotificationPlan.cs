using ARSS.Core.Feeds;

namespace ARSS.Core.Monitoring;

public enum NotificationTargetKind
{
    Rss,
    Podcast,
    RssOverview,
    PodcastOverview,
}

/// <summary>
/// A validated destination kept only in local application data. System notification
/// arguments contain an opaque lookup token, never any of these values.
/// </summary>
public sealed class NotificationTarget
{
    public const int MaximumUrlCodePoints = 4_096;

    private NotificationTarget(
        NotificationTargetKind kind,
        Uri? itemUrl,
        Guid? subscriptionId,
        Uri? mediaUrl)
    {
        Kind = kind;
        ItemUrl = itemUrl;
        SubscriptionId = subscriptionId;
        MediaUrl = mediaUrl;
    }

    public NotificationTargetKind Kind { get; }

    /// <summary>
    /// The external article URL for RSS, or the episode page URL for a podcast.
    /// </summary>
    public Uri? ItemUrl { get; }

    public Guid? SubscriptionId { get; }

    public Uri? MediaUrl { get; }

    public static NotificationTarget ForRss(Uri articleUrl) => new(
        NotificationTargetKind.Rss,
        RequireExternalWebUrl(articleUrl, nameof(articleUrl)),
        subscriptionId: null,
        mediaUrl: null);

    public static NotificationTarget ForPodcast(
        Guid subscriptionId,
        Uri itemUrl,
        Uri mediaUrl)
    {
        if (subscriptionId == Guid.Empty)
        {
            throw new ArgumentException(
                "A podcast notification requires a non-empty subscription ID.",
                nameof(subscriptionId));
        }

        return new NotificationTarget(
            NotificationTargetKind.Podcast,
            RequireExternalWebUrl(itemUrl, nameof(itemUrl)),
            subscriptionId,
            RequireExternalWebUrl(mediaUrl, nameof(mediaUrl)));
    }

    public static NotificationTarget ForOverview(MonitorKind kind) => kind switch
    {
        MonitorKind.Rss => new NotificationTarget(
            NotificationTargetKind.RssOverview,
            itemUrl: null,
            subscriptionId: null,
            mediaUrl: null),
        MonitorKind.Podcast => new NotificationTarget(
            NotificationTargetKind.PodcastOverview,
            itemUrl: null,
            subscriptionId: null,
            mediaUrl: null),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    internal static bool TryRestore(
        string? kind,
        string? itemUrl,
        string? subscriptionId,
        string? mediaUrl,
        out NotificationTarget target)
    {
        target = null!;
        try
        {
            if (string.Equals(kind, "rss-overview", StringComparison.Ordinal) ||
                string.Equals(kind, "podcast-overview", StringComparison.Ordinal))
            {
                if (itemUrl is not null || subscriptionId is not null || mediaUrl is not null)
                {
                    return false;
                }

                target = ForOverview(
                    kind == "rss-overview" ? MonitorKind.Rss : MonitorKind.Podcast);
                return true;
            }

            if (!Uri.TryCreate(itemUrl, UriKind.Absolute, out var parsedItem))
            {
                return false;
            }

            if (string.Equals(kind, "rss", StringComparison.Ordinal))
            {
                if (subscriptionId is not null || mediaUrl is not null)
                {
                    return false;
                }

                target = ForRss(parsedItem);
                return true;
            }

            if (!string.Equals(kind, "podcast", StringComparison.Ordinal) ||
                !Guid.TryParseExact(subscriptionId, "D", out var parsedId) ||
                !Uri.TryCreate(mediaUrl, UriKind.Absolute, out var parsedMedia))
            {
                return false;
            }

            target = ForPodcast(parsedId, parsedItem, parsedMedia);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static Uri RequireExternalWebUrl(Uri? value, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        if (!value.IsAbsoluteUri ||
            (value.Scheme != Uri.UriSchemeHttp && value.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(value.Host) ||
            !string.IsNullOrEmpty(value.UserInfo) ||
            ExceedsCodePointLimit(value.AbsoluteUri, MaximumUrlCodePoints))
        {
            throw new ArgumentException(
                "A notification target must be an absolute HTTP(S) URL without credentials.",
                parameterName);
        }

        return value;
    }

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
}

public interface INotificationTargetStore
{
    Task<string> StoreAsync(
        NotificationTarget target,
        CancellationToken cancellationToken = default);

    Task<NotificationTarget?> ResolveAsync(
        string opaqueToken,
        CancellationToken cancellationToken = default);
}

public enum PlannedNotificationKind
{
    Detail,
    Summary,
}

/// <summary>
/// Platform-neutral material for one system notification. ActivationArgument is
/// deliberately the bare opaque token and is safe to pass to the Windows adapter.
/// </summary>
public sealed record PlannedFeedNotification(
    PlannedNotificationKind NotificationKind,
    MonitorKind MonitorKind,
    string ActivationArgument,
    bool UseSound,
    string? SubscriptionTitle,
    string? ItemTitle,
    int ItemCount);

public sealed record FeedNotificationPlan(
    MonitorKind Kind,
    int ActualNewItemCount,
    IReadOnlyList<PlannedFeedNotification> Notifications);

public sealed class FeedNotificationPlanner
{
    public const int MaximumDetailNotifications = 8;

    private readonly INotificationTargetStore _targets;

    public FeedNotificationPlanner(INotificationTargetStore targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        _targets = targets;
    }

    public async Task<FeedNotificationPlan> CreateAsync(
        FeedMonitorResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ValidateKind(result.Kind);
        cancellationToken.ThrowIfCancellationRequested();

        var items = result.NewItems ?? throw new ArgumentException(
            "A monitor result must contain a new-item collection.",
            nameof(result));
        if (result.SkippedBecauseBusy ||
            result.SkippedBecauseNotificationsUnavailable ||
            items.Count == 0)
        {
            return new FeedNotificationPlan(
                result.Kind,
                items.Count,
                Array.Empty<PlannedFeedNotification>());
        }

        var detailCount = Math.Min(items.Count, MaximumDetailNotifications);
        var selected = new List<(NewFeedItem Item, NotificationTarget Target)>(detailCount);
        for (var index = 0; index < detailCount; index++)
        {
            var item = RequireItem(items[index], result.Kind, index);
            selected.Add((item, CreateTarget(item)));
        }

        var notifications = new List<PlannedFeedNotification>(selected.Count);
        for (var index = 0; index < detailCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (item, target) = selected[index];
            var token = await _targets.StoreAsync(target, cancellationToken)
                .ConfigureAwait(false);
            RequireOpaqueToken(token);
            notifications.Add(new PlannedFeedNotification(
                PlannedNotificationKind.Detail,
                result.Kind,
                token,
                UseSound: index == 0,
                NormalizeText(item.Subscription.Title),
                NormalizeText(item.Item.Title),
                ItemCount: 1));
        }

        if (items.Count > detailCount)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var summaryTarget = NotificationTarget.ForOverview(result.Kind);
            var token = await _targets.StoreAsync(summaryTarget, cancellationToken)
                .ConfigureAwait(false);
            RequireOpaqueToken(token);
            notifications.Add(new PlannedFeedNotification(
                PlannedNotificationKind.Summary,
                result.Kind,
                token,
                UseSound: false,
                SubscriptionTitle: null,
                ItemTitle: null,
                ItemCount: items.Count));
        }

        return new FeedNotificationPlan(result.Kind, items.Count, notifications);
    }

    private static NewFeedItem RequireItem(
        NewFeedItem? item,
        MonitorKind resultKind,
        int index)
    {
        if (item is null ||
            item.Subscription is null ||
            item.Item is null ||
            item.Kind != resultKind ||
            item.Subscription.Kind != SubscriptionKindFor(resultKind))
        {
            throw new ArgumentException(
                $"New item at index {index} does not belong to the monitor result.");
        }

        return item;
    }

    private static NotificationTarget CreateTarget(NewFeedItem item)
    {
        if (item.Kind == MonitorKind.Rss)
        {
            return NotificationTarget.ForRss(item.Item.Url);
        }

        if (item.Item.MediaUrl is null)
        {
            throw new ArgumentException(
                "A podcast notification requires a playable media URL.");
        }

        return NotificationTarget.ForPodcast(
            item.Subscription.Id,
            item.Item.Url,
            item.Item.MediaUrl);
    }

    private static string NormalizeText(string? value)
    {
        var normalized = value?.Trim();
        return string.IsNullOrEmpty(normalized) ? string.Empty : normalized;
    }

    private static void RequireOpaqueToken(string token)
    {
        if (!OpaqueNotificationToken.IsValid(token))
        {
            throw new InvalidDataException(
                "The notification target store returned an invalid opaque token.");
        }
    }

    private static SubscriptionKind SubscriptionKindFor(MonitorKind kind) =>
        kind == MonitorKind.Rss ? SubscriptionKind.Rss : SubscriptionKind.Podcast;

    private static void ValidateKind(MonitorKind kind)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }
}
