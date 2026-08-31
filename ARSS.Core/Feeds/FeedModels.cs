namespace ARSS.Core.Feeds;

public enum SubscriptionKind
{
    Rss,
    Podcast,
}

public sealed record FeedSubscription(
    Guid Id,
    string Title,
    Uri Url,
    SubscriptionKind Kind)
{
    public static FeedSubscription Create(string title, string url, SubscriptionKind kind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) ||
            (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(address.UserInfo))
        {
            throw new ArgumentException("Feed URL must be an absolute HTTP or HTTPS URL without credentials.", nameof(url));
        }

        return new FeedSubscription(Guid.NewGuid(), title.Trim(), address, kind);
    }
}

public sealed record FeedItem(
    string Title,
    Uri Url,
    string? SourceId,
    string? PublishedText,
    long? PublishedAtMillis,
    Uri? MediaUrl,
    string? MediaType,
    string? DurationText)
{
    public bool IsPodcastEpisode => MediaUrl is not null;
}

public sealed record ParsedFeed(string Title, IReadOnlyList<FeedItem> Items);
