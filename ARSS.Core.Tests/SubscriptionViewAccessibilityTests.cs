using ARSS.Core.Feeds;
using ARSS.Pages;
using ARSS.Services;

namespace ARSS.Core.Tests;

public sealed class SubscriptionViewAccessibilityTests
{
    [Theory]
    [InlineData(SubscriptionKind.Rss, "České noviny – zprávy")]
    [InlineData(SubscriptionKind.Rss, "World news & technology")]
    [InlineData(SubscriptionKind.Podcast, "Srdce nevidomého dopraváka")]
    [InlineData(SubscriptionKind.Podcast, "Science & discovery")]
    public void NameIsAvailableBeforeAnyVisualContainerExists(SubscriptionKind kind, string title)
    {
        var view = CreateView(kind, title);

        Assert.Equal(title, view.Title);
        AssertFriendlyName(view, title);
    }

    [Theory]
    [InlineData(SubscriptionKind.Rss)]
    [InlineData(SubscriptionKind.Podcast)]
    public void AccessibleAndFallbackNamesFollowTheCurrentDisplayTitle(SubscriptionKind kind)
    {
        var view = CreateView(kind, "Original title");

        view.Title = "Nový název – aktualizováno";

        AssertFriendlyName(view, view.Title);
    }

    [Theory]
    [InlineData(SubscriptionKind.Rss, "")]
    [InlineData(SubscriptionKind.Rss, " ")]
    [InlineData(SubscriptionKind.Rss, "\t\r\n")]
    [InlineData(SubscriptionKind.Podcast, "")]
    [InlineData(SubscriptionKind.Podcast, " ")]
    [InlineData(SubscriptionKind.Podcast, "\t\r\n")]
    public void MissingDisplayTitleFallsBackToTheFeedUrl(SubscriptionKind kind, string title)
    {
        // Stored/imported models can lack a title even though the Add dialog
        // rejects one. The name must still be useful before template binding.
        var view = CreateView(kind, title);

        AssertFriendlyName(view, view.Model.Url.AbsoluteUri);
    }

    [Theory]
    [InlineData(SubscriptionKind.Rss)]
    [InlineData(SubscriptionKind.Podcast)]
    public void TitleCanRecoverAfterAnEmptyTitleWithoutCachingTheFallback(SubscriptionKind kind)
    {
        var view = CreateView(kind, "Original title");
        view.Title = " ";
        AssertFriendlyName(view, view.Model.Url.AbsoluteUri);

        view.Title = "Restored title";

        AssertFriendlyName(view, "Restored title");
    }

    private static SubscriptionView CreateView(SubscriptionKind kind, string title) => new(
        new FeedSubscription(
            Guid.Parse("6fc3b366-f0c4-43a0-942b-89fdfb213dfe"),
            title,
            new Uri("https://example.test/feed.xml?language=cs&format=rss"),
            kind));

    private static void AssertFriendlyName(SubscriptionView view, string expected)
    {
        var accessibleItem = Assert.IsAssignableFrom<IAccessibleListItem>(view);
        Assert.Equal(expected, accessibleItem.AccessibleName);
        // Query through object, as WinUI's unmaterialized data-item fallback
        // does. An accidental removal of the override must fail this test.
        var fallback = ((object)view).ToString();
        Assert.Equal(expected, fallback);
        Assert.NotEqual(typeof(SubscriptionView).FullName, fallback);
    }
}
