using ARSS.Core.Feeds;
using ARSS.Core.Guide;
using ARSS.Services;

namespace ARSS.Pages;

// Deliberately not a SubscriptionView: it cannot be saved, removed or monitored.
public sealed class AllFeedsView(string title) : IAccessibleListItem
{
    public string DisplayTitle => title;
    public string AccessibleName => title;
    public override string ToString() => title;
}

public sealed class FeedItemView : IAccessibleListItem
{
    public FeedItemView(FeedItem item, bool showDate = true, FeedSubscription? source = null, string unknownDate = "")
    {
        Item = item;
        Source = source;
        Title = item.Title.Length > 0 ? item.Title : item.Url.AbsoluteUri;
        SourceName = source is null ? string.Empty : AggregateFeeds.SourceTitle(source);
        Published = source is null ? FeedPresentationPolicy.Details(item, showDate, includeDuration: false)
            : string.IsNullOrWhiteSpace(item.PublishedText) ? unknownDate : item.PublishedText;
        AccessibleName = string.Join(", ", new[] { Title, SourceName, Published }.Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    public FeedItem Item { get; }
    public FeedSubscription? Source { get; }
    public string Title { get; }
    public string SourceName { get; }
    public string Published { get; }
    public string AccessibleName { get; }
    public override string ToString() => AccessibleName;
}

public sealed class PodcastEpisodeView : IAccessibleListItem
{
    public PodcastEpisodeView(FeedItem item, bool showDate = true, FeedSubscription? source = null, string unknownDate = "")
    {
        Item = item;
        Source = source;
        Title = item.Title.Length > 0 ? item.Title : item.Url.AbsoluteUri;
        SourceName = source is null ? string.Empty : AggregateFeeds.SourceTitle(source);
        Details = source is null ? FeedPresentationPolicy.Details(item, showDate, includeDuration: true)
            : string.Join(", ", new[] { string.IsNullOrWhiteSpace(item.PublishedText) ? unknownDate : item.PublishedText, item.DurationText }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
        AccessibleName = string.Join(", ", new[] { Title, SourceName, Details }.Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    public FeedItem Item { get; }
    public FeedSubscription? Source { get; }
    public string Title { get; }
    public string SourceName { get; }
    public string Details { get; }
    public string AccessibleName { get; }
    public override string ToString() => AccessibleName;
}

public sealed class SubscriptionView : IAccessibleListItem
{
    public SubscriptionView(FeedSubscription model, string? defaultLabel = null)
    {
        Model = model;
        Title = model.Title;
        DefaultLabel = defaultLabel;
    }

    internal FeedSubscription Model { get; }

    public string Title { get; set; }

    public string? DefaultLabel { get; }

    public string DisplayTitle => string.IsNullOrWhiteSpace(DefaultLabel) ? Title : $"{Title}, {DefaultLabel}";

    public string AccessibleName => string.IsNullOrWhiteSpace(Title) ? Model.Url.AbsoluteUri : DisplayTitle;

    // WinUI's data-item peer falls back to this before a container is realized.
    public override string ToString() => AccessibleName;
}

public sealed class StationView
{
    public StationView(GuideStation model)
    {
        Model = model;
        DisplayName = model.DisplayName;
        Id = model.Id;
    }

    internal GuideStation Model { get; }

    public string DisplayName { get; set; }

    public string Id { get; set; }

    public override string ToString() => DisplayName;
}
