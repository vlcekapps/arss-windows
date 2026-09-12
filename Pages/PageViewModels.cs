using ARSS.Core.Feeds;
using ARSS.Core.Guide;
using ARSS.Services;

namespace ARSS.Pages;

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
