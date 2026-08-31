using ARSS.Core.Feeds;
using ARSS.Core.Guide;

namespace ARSS.Pages;

public sealed class SubscriptionView
{
    public SubscriptionView(FeedSubscription model)
    {
        Model = model;
        Title = model.Title;
    }

    internal FeedSubscription Model { get; }

    public string Title { get; set; }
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
}
