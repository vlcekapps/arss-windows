using System.Globalization;

namespace ARSS.Core.Feeds;

public sealed record AggregateFeedItem(FeedSubscription Source, FeedItem Item, int ItemPosition);
public sealed record AggregateFeedResult(
    IReadOnlyList<(FeedSubscription Source, ParsedFeed Feed)> Loaded,
    IReadOnlyList<FeedSubscription> Failed)
{
    public IReadOnlyList<AggregateFeedItem> Items => Loaded.SelectMany(result =>
        result.Feed.Items.Select((item, index) => new AggregateFeedItem(result.Source, item, index))).ToArray();

    // A mixed podcast feed may also contain ordinary news entries. Only actual
    // enclosures belong in the combined episode list; do not invent media URLs.
    public IReadOnlyList<AggregateFeedItem> ItemsFor(SubscriptionKind kind) => Items
        .Where(row => row.Source.Kind == kind && (kind != SubscriptionKind.Podcast || row.Item.IsPodcastEpisode))
        .ToArray();
}

/// <summary>A transient projection only. Never creates a subscription or monitoring target.</summary>
public static class AggregateFeeds
{
    public const string DateSort = "date";
    public const string SourceSort = "source";
    public static readonly TimeSpan DefaultSourceTimeout = TimeSpan.FromSeconds(35);
    public static bool ShouldOffer(int subscriptionCount) => subscriptionCount >= 2;
    public static string NormalizeSort(string? value) => value == SourceSort ? SourceSort : DateSort;

    public static IReadOnlyList<AggregateFeedItem> Sort(
        IEnumerable<AggregateFeedItem> items, string? order, CultureInfo culture)
    {
        var names = StringComparer.Create(culture, ignoreCase: true);
        IOrderedEnumerable<AggregateFeedItem> sorted;
        if (NormalizeSort(order) == SourceSort)
        {
            sorted = items.OrderBy(item => SourceTitle(item.Source), names)
                .ThenBy(item => item.Source.Url.AbsoluteUri, StringComparer.Ordinal)
                .ThenBy(item => item.Source.Id)
                .ThenByDescending(item => item.Item.PublishedAtMillis.HasValue)
                .ThenByDescending(item => item.Item.PublishedAtMillis);
        }
        else
        {
            sorted = items.OrderByDescending(item => item.Item.PublishedAtMillis.HasValue)
                .ThenByDescending(item => item.Item.PublishedAtMillis)
                .ThenBy(item => SourceTitle(item.Source), names)
                .ThenBy(item => item.Source.Url.AbsoluteUri, StringComparer.Ordinal)
                .ThenBy(item => item.Source.Id);
        }
        return sorted.ThenBy(item => item.Item.Title, names)
            .ThenBy(item => item.Item.Url.AbsoluteUri, StringComparer.Ordinal)
            .ThenBy(item => item.Item.MediaUrl?.AbsoluteUri, StringComparer.Ordinal)
            .ThenBy(item => item.Item.SourceId, StringComparer.Ordinal)
            .ThenBy(item => item.ItemPosition).ToArray();
    }

    public static string SourceTitle(FeedSubscription source) =>
        string.IsNullOrWhiteSpace(source.Title) ? source.Url.AbsoluteUri : source.Title;

    public static async Task<AggregateFeedResult> LoadAsync(
        IEnumerable<FeedSubscription> subscriptions,
        Func<Uri, CancellationToken, Task<ParsedFeed>> fetch,
        CancellationToken cancellationToken = default,
        TimeSpan? sourceTimeout = null)
    {
        var timeout = sourceTimeout ?? DefaultSourceTimeout;
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(2))
            throw new ArgumentOutOfRangeException(nameof(sourceTimeout));
        using var slots = new SemaphoreSlim(4);
        var results = await Task.WhenAll(subscriptions.Select(async source =>
        {
            await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                // HttpClient's ResponseHeadersRead timeout ends after headers.
                // This deadline also covers a stalled response body and parsing.
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                deadline.CancelAfter(timeout);
                var feed = await fetch(source.Url, deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                return (Source: source, Feed: feed);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error) when (error is HttpRequestException or IOException or
                InvalidDataException or System.Xml.XmlException or ArgumentException or OperationCanceledException)
            {
                return (Source: source, Feed: (ParsedFeed?)null);
            }
            finally { slots.Release(); }
        })).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return new AggregateFeedResult(
            results.Where(result => result.Feed is not null).Select(result => (result.Source, result.Feed!)).ToArray(),
            results.Where(result => result.Feed is null).Select(result => result.Source).ToArray());
    }
}
