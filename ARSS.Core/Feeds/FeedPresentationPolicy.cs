using ARSS.Core.Directories;

namespace ARSS.Core.Feeds;

/// <summary>UI-independent rules shared by list projections and playback controls.</summary>
public static class FeedPresentationPolicy
{
    public static IReadOnlyList<T> Filter<T>(IEnumerable<T> all, Func<T, FeedSubscription> model, string query) =>
        all.Where(item => DirectorySearch.Matches(query, model(item).Title, model(item).Url.AbsoluteUri)).ToArray();

    public static bool IsDefault(FeedSubscription item, string? defaultUrl) =>
        item.Kind == SubscriptionKind.Rss &&
        string.Equals(item.Url.AbsoluteUri, defaultUrl, StringComparison.Ordinal);

    public static string? RemainingDefault(string? defaultUrl, IEnumerable<FeedSubscription> all) =>
        all.Any(item => IsDefault(item, defaultUrl)) ? defaultUrl : null;

    public static string Details(FeedItem item, bool showDate, bool includeDuration) =>
        string.Join(", ", new[] { showDate ? item.PublishedText : null, includeDuration ? item.DurationText : null }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
}

public static class PodcastPlaybackPolicy
{
    public static IReadOnlyList<double> Rates { get; } = Array.AsReadOnly<double>([0.5, 0.75, 1, 1.25, 1.5, 1.75, 2]);

    public static double NormalizeRate(double value) => Rates.Contains(value) ? value : 1;

    public static TimeSpan? SeekTarget(TimeSpan position, TimeSpan duration, TimeSpan delta, bool canSeek)
    {
        if (!canSeek || duration <= TimeSpan.Zero) return null;
        // Decimal addition avoids overflowing TimeSpan at either boundary.
        var ticks = Math.Clamp((decimal)position.Ticks + delta.Ticks, 0, duration.Ticks);
        return TimeSpan.FromTicks((long)ticks);
    }
}
