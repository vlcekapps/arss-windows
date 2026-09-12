using System.Globalization;
using ARSS.Core.Feeds;
using ARSS.Core.Storage;
using ARSS.Pages;

namespace ARSS.Core.Tests;

public sealed class AggregateFeedTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void AllStartsAtTwoSubscriptionsForBothKinds(int count, bool visible) =>
        Assert.Equal(visible, AggregateFeeds.ShouldOffer(count));

    [Fact]
    public void VirtualRowHasFriendlyNameButNoSubscriptionModel()
    {
        var view = new AllFeedsView("Vše");
        Assert.Equal("Vše", view.DisplayTitle);
        Assert.Equal("Vše", view.AccessibleName);
        Assert.Equal("Vše", ((object)view).ToString());
        Assert.False((object)view is SubscriptionView);
        Assert.DoesNotContain(typeof(AllFeedsView).GetProperties(), property => property.PropertyType == typeof(FeedSubscription));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("invalid")]
    [InlineData("date")]
    public void DefaultSortIsNewestFirstWithMissingDatesLast(string? order)
    {
        var source = Source("tn.cz");
        var rows = new[] { Row(source, "undated", null), Row(source, "older", 1), Row(source, "newer", 2) };
        Assert.Equal(["newer", "older", "undated"], AggregateFeeds.Sort(rows, order, CultureInfo.GetCultureInfo("cs-CZ")).Select(row => row.Item.Title));
    }

    [Fact]
    public void SourceSortUsesCzechAlphabetThenDescendingDatesWithinSource()
    {
        var sources = new[] { Source("tn.cz"), Source("iDNES"), Source("Chrudim"), Source("Hradec") };
        var rows = sources.SelectMany(source => new[] { Row(source, source.Title + " old", 1), Row(source, source.Title + " new", 2) }).Reverse();
        Assert.Equal(["Hradec new", "Hradec old", "Chrudim new", "Chrudim old", "iDNES new", "iDNES old", "tn.cz new", "tn.cz old"],
            AggregateFeeds.Sort(rows, "source", CultureInfo.GetCultureInfo("cs-CZ")).Select(row => row.Item.Title));
    }

    [Theory]
    [InlineData("date")]
    [InlineData("source")]
    public void TieOrderIsStableAndNeverMergesIdenticalItemsAcrossSources(string order)
    {
        var first = Source("Same", "/a");
        var second = Source("Same", "/b");
        var rows = new[] { Row(second, "Same title", 1), Row(first, "Same title", 1), Row(first, "Before", 1) };
        var expected = AggregateFeeds.Sort(rows, order, CultureInfo.InvariantCulture);
        Assert.Equal(expected, AggregateFeeds.Sort(rows.Reverse(), order, CultureInfo.InvariantCulture));
        Assert.Equal(3, expected.Count);
        Assert.Same(first, expected[0].Source);
        Assert.Same(second, expected[^1].Source);
    }

    [Fact]
    public async Task FailedSourceDoesNotDiscardSuccessOrItsMediaIdentity()
    {
        var good = Source("Podcast", "/good", SubscriptionKind.Podcast);
        var bad = Source("Offline", "/bad", SubscriptionKind.Podcast);
        var episode = Row(good, "Episode", 1).Item with { MediaUrl = new Uri("https://media.example.test/episode.mp3") };
        var result = await AggregateFeeds.LoadAsync([bad, good], (url, _) => url == bad.Url
            ? Task.FromException<ParsedFeed>(new HttpRequestException("Offline"))
            : Task.FromResult(new ParsedFeed("Remote title", [episode])));
        Assert.Equal([bad], result.Failed);
        var row = Assert.Single(result.Items);
        Assert.Same(good, row.Source);
        Assert.Same(episode, row.Item);
        Assert.Equal(episode.MediaUrl, row.Item.MediaUrl);
    }

    [Fact]
    public async Task PerSourceTimeoutIsPartialFailureNotWholeOperationCancellation()
    {
        var source = Source("Timeout");
        var result = await AggregateFeeds.LoadAsync([source], (_, _) => Task.FromException<ParsedFeed>(new TaskCanceledException()));
        Assert.Empty(result.Items);
        Assert.Equal([source], result.Failed);
    }

    [Theory]
    [InlineData("date")]
    [InlineData("source")]
    public void MixedPodcastFeedsExcludeNewsButRetainExactEpisodeSourceAndMedia(string order)
    {
        var podcast = Source("Podcast", "/podcast", SubscriptionKind.Podcast);
        var news = Source("News", "/rss");
        var episode = Row(podcast, "Episode", 1).Item with { MediaUrl = new Uri("https://media.example.test/episode.mp3") };
        var announcement = Row(podcast, "Announcement without media", 2).Item;
        var result = new AggregateFeedResult(
            [(podcast, new ParsedFeed("Mixed feed", [announcement, episode])), (news, new ParsedFeed("News", [episode]))], []);

        var episodes = AggregateFeeds.Sort(result.ItemsFor(SubscriptionKind.Podcast), order, CultureInfo.InvariantCulture);
        var only = Assert.Single(episodes);
        Assert.Same(podcast, only.Source);
        Assert.Same(episode, only.Item);
        Assert.Same(episode.MediaUrl, only.Item.MediaUrl);
        Assert.Equal(1, only.ItemPosition);
        Assert.Equal(3, result.Items.Count);
        Assert.Single(result.ItemsFor(SubscriptionKind.Rss));
    }

    [Fact]
    public async Task CancellationPropagatesAndDoesNotMasqueradeAsPartialSuccess()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AggregateFeeds.LoadAsync([Source("One")],
            (_, _) => Task.FromResult(new ParsedFeed("", [])), cancellation.Token));
    }

    [Fact]
    public async Task StalledSourceTimesOutWithoutHidingSuccessfulSources()
    {
        var good = Source("Good", "/good");
        var stalled = Source("Stalled body", "/stalled");
        var item = Row(good, "Available article", 1).Item;
        var sawCancellation = false;
        var result = await AggregateFeeds.LoadAsync([stalled, good], async (url, token) =>
        {
            if (url == good.Url) return new ParsedFeed("Good", [item]);
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { sawCancellation = true; throw; }
            return new ParsedFeed("Never reached", []);
        }, sourceTimeout: TimeSpan.FromMilliseconds(50)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(sawCancellation);
        Assert.Equal([stalled], result.Failed);
        Assert.Same(item, Assert.Single(result.Items).Item);
    }

    [Fact]
    public async Task OuterCancellationDuringFetchStillAbortsTheWholeProjection()
    {
        using var cancellation = new CancellationTokenSource();
        var began = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loading = AggregateFeeds.LoadAsync([Source("Waiting")], async (_, token) =>
        {
            began.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new ParsedFeed("Never reached", []);
        }, cancellation.Token, TimeSpan.FromSeconds(1));
        await began.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loading);
    }

    [Fact]
    public async Task ParallelDownloadsAreBoundedAndResultsIndependentOfCompletionOrder()
    {
        var sources = Enumerable.Range(0, 20).Select(index => Source(index.ToString(), "/" + index)).ToArray();
        var active = 0;
        var maximum = 0;
        var result = await AggregateFeeds.LoadAsync(sources, async (url, token) =>
        {
            var current = Interlocked.Increment(ref active);
            int snapshot;
            do { snapshot = maximum; } while (snapshot < current && Interlocked.CompareExchange(ref maximum, current, snapshot) != snapshot);
            await Task.Delay(5, token);
            Interlocked.Decrement(ref active);
            return new ParsedFeed(url.AbsoluteUri, []);
        });
        Assert.InRange(maximum, 2, 4);
        Assert.Equal(sources, result.Loaded.Select(result => result.Source));
        Assert.Empty(result.Failed);
    }

    [Fact]
    public void AggregateNamesAreTitleThenSourceThenDateEvenWhenSingleFeedDatesAreHidden()
    {
        var source = Source("tn.cz");
        var item = Row(source, "Titulek", 1).Item with { PublishedText = "12. 9. 2026", DurationText = "30 minut" };
        var article = new FeedItemView(item, showDate: false, source: source, unknownDate: "Datum neuvedeno");
        var episode = new PodcastEpisodeView(item, showDate: false, source: source, unknownDate: "Datum neuvedeno");
        Assert.Equal("Titulek, tn.cz, 12. 9. 2026", article.AccessibleName);
        Assert.Equal("Titulek, tn.cz, 12. 9. 2026, 30 minut", episode.AccessibleName);
        Assert.Equal(article.AccessibleName, article.ToString());
        Assert.Equal(episode.AccessibleName, episode.ToString());
        Assert.Equal("Titulek", new FeedItemView(item, showDate: false).AccessibleName);
        Assert.Equal("Titulek, 30 minut", new PodcastEpisodeView(item, showDate: false).AccessibleName);
    }

    [Fact]
    public void MissingDateHasExplicitAccessibleMarker()
    {
        var source = Source("Podcast");
        var item = Row(source, "Episode", null).Item;
        Assert.Equal("Episode, Podcast, Date unavailable", new PodcastEpisodeView(item, source: source, unknownDate: "Date unavailable").AccessibleName);
        Assert.Equal("Episode, Podcast, Date unavailable", new FeedItemView(item, source: source, unknownDate: "Date unavailable").AccessibleName);
    }

    [Fact]
    public void IndependentSortPreferencesNormalizeWithoutChangingVoiceSettings()
    {
        var original = new AppSettings(RssAggregateSort: "source", PodcastAggregateSort: "invalid", RssVoiceCheckIntervalMinutes: 5);
        var normalized = original.NormalizeCheckIntervals();
        Assert.Equal("source", normalized.RssAggregateSort);
        Assert.Equal("date", normalized.PodcastAggregateSort);
        Assert.Equal(5, normalized.RssVoiceCheckIntervalMinutes);
        Assert.Equal("date", new AppSettings().RssAggregateSort);
        Assert.Equal("date", new AppSettings().PodcastAggregateSort);
    }

    [Fact]
    public void AggregatePreferencesPersistIndependently()
    {
        var directory = Path.Combine(Path.GetTempPath(), "arss-aggregate-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AppSettingsStore(directory);
            store.Update(settings => settings with { DefaultFeedsInitialized = true, RssAggregateSort = "source" });
            var reopened = new AppSettingsStore(directory);
            Assert.Equal("source", reopened.Load().RssAggregateSort);
            Assert.Equal("date", reopened.Load().PodcastAggregateSort);
            reopened.Update(settings => settings with { PodcastAggregateSort = "source" });
            Assert.Equal("source", store.Load().RssAggregateSort);
            Assert.Equal("source", store.Load().PodcastAggregateSort);
            Assert.True(store.Load().DefaultFeedsInitialized);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    private static FeedSubscription Source(string title, string path = "/feed", SubscriptionKind kind = SubscriptionKind.Rss) =>
        FeedSubscription.Create(title, "https://example.test" + path, kind);

    private static AggregateFeedItem Row(FeedSubscription source, string title, long? date) =>
        new(source, new FeedItem(title, new Uri("https://example.test/item/" + Uri.EscapeDataString(title)), null, null, date, null, null, null), 0);
}
