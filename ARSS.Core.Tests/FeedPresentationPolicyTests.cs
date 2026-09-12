using ARSS.Core.Feeds;
using ARSS.Core.Guide;
using ARSS.Pages;

namespace ARSS.Core.Tests;

public sealed class FeedPresentationPolicyTests
{
    private static FeedSubscription Rss(string title, string suffix) => FeedSubscription.Create(title, $"https://example.test/{suffix}", SubscriptionKind.Rss);

    [Fact]
    public void StationFallbackUsesTheCurrentDisplayedName()
    {
        var station = new GuideStation("tv.ct1", GuideMedium.Television, "ČT 1", 1, "ct", [], new Dictionary<string, GuideProvider>());
        var view = new StationView(station);
        Assert.Equal("ČT 1", ((object)view).ToString());
        view.DisplayName = "ČT 1 – televize";
        Assert.Equal(view.DisplayName, ((object)view).ToString());
    }

    [Theory]
    [InlineData("srdce nevi", 1)]
    [InlineData("SRDCE NEVIDOMÉHO", 1)]
    [InlineData("example.test/one", 1)]
    [InlineData("", 2)]
    [InlineData("not found", 0)]
    public void FilterIsAProjectionAndNeverRemovesSavedItems(string query, int expected)
    {
        var all = new[] { Rss("Srdce nevidomého", "one"), Rss("News", "two") };
        var before = all.ToArray();
        var visible = FeedPresentationPolicy.Filter(all, item => item, query);
        Assert.Equal(expected, visible.Count);
        Assert.Equal(before, all);
        Assert.All(visible, item => Assert.Contains(item, all));
    }

    [Fact]
    public void RemovingAnotherFeedPreservesDefaultAndRemovingDefaultClearsIt()
    {
        var first = Rss("One", "one");
        var second = Rss("Two", "two");
        Assert.Equal(first.Url.AbsoluteUri, FeedPresentationPolicy.RemainingDefault(first.Url.AbsoluteUri, [first]));
        Assert.Null(FeedPresentationPolicy.RemainingDefault(first.Url.AbsoluteUri, [second]));
        Assert.Null(FeedPresentationPolicy.RemainingDefault(first.Url.AbsoluteUri, []));
        Assert.Null(FeedPresentationPolicy.RemainingDefault(null, [first]));
    }

    [Fact]
    public void PodcastWithSameUrlCannotBecomeDefaultRss()
    {
        var feed = Rss("One", "one") with { Kind = SubscriptionKind.Podcast };
        Assert.False(FeedPresentationPolicy.IsDefault(feed, feed.Url.AbsoluteUri));
    }

    [Fact]
    public void DefaultMarkerIsBothVisibleAndAccessibleButDoesNotChangeStoredTitle()
    {
        var feed = Rss("České zprávy", "one");
        var view = new SubscriptionView(feed, "výchozí RSS kanál");
        Assert.Equal("České zprávy, výchozí RSS kanál", view.DisplayTitle);
        Assert.Equal(view.DisplayTitle, view.AccessibleName);
        Assert.Equal(view.AccessibleName, view.ToString());
        Assert.Equal("České zprávy", view.Title);
        Assert.Equal("České zprávy", feed.Title);
    }

    [Theory]
    [InlineData(true, true, "Today, 12:34")]
    [InlineData(false, true, "12:34")]
    [InlineData(true, false, "Today")]
    [InlineData(false, false, "")]
    public void DatePreferenceDoesNotHideEpisodeDuration(bool showDate, bool duration, string expected)
    {
        var item = new FeedItem("Title", new Uri("https://example.test/a"), null, "Today", null, null, null, "12:34");
        Assert.Equal(expected, FeedPresentationPolicy.Details(item, showDate, duration));
    }

    [Theory]
    [InlineData(0, -15, 100, 0)]
    [InlineData(10, -15, 100, 0)]
    [InlineData(20, -15, 100, 5)]
    [InlineData(90, 30, 100, 100)]
    [InlineData(20, 30, 100, 50)]
    public void SeekClampsAtEpisodeBoundaries(int position, int delta, int duration, int expected) =>
        Assert.Equal(TimeSpan.FromSeconds(expected), PodcastPlaybackPolicy.SeekTarget(TimeSpan.FromSeconds(position), TimeSpan.FromSeconds(duration), TimeSpan.FromSeconds(delta), true));

    [Fact]
    public void SeekRejectsUnavailableAndUnknownDurationAndCannotOverflow()
    {
        Assert.Null(PodcastPlaybackPolicy.SeekTarget(TimeSpan.Zero, TimeSpan.FromSeconds(100), TimeSpan.FromSeconds(30), false));
        Assert.Null(PodcastPlaybackPolicy.SeekTarget(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromSeconds(30), true));
        Assert.Equal(TimeSpan.MaxValue, PodcastPlaybackPolicy.SeekTarget(TimeSpan.MaxValue, TimeSpan.MaxValue, TimeSpan.MaxValue, true));
        Assert.Equal(TimeSpan.Zero, PodcastPlaybackPolicy.SeekTarget(TimeSpan.MinValue, TimeSpan.MaxValue, TimeSpan.MinValue, true));
    }

    [Theory]
    [InlineData(0.5, 0.5)]
    [InlineData(0.75, 0.75)]
    [InlineData(1.25, 1.25)]
    [InlineData(2, 2)]
    [InlineData(0, 1)]
    [InlineData(5, 1)]
    [InlineData(double.NaN, 1)]
    [InlineData(double.PositiveInfinity, 1)]
    public void OnlySupportedPlaybackSpeedsAreAccepted(double input, double expected) =>
        Assert.Equal(expected, PodcastPlaybackPolicy.NormalizeRate(input));
}
