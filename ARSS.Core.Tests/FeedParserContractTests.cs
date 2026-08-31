using ARSS.Core.Feeds;

namespace ARSS.Core.Tests;

public sealed class FeedParserContractTests
{
    [Fact]
    public void AllFeedFixturesMatchContractGoldens()
    {
        foreach (var name in new[] { "rss2", "atom1", "tn_nova_atom" })
        {
            using var golden = ContractTestData.Golden("feeds", $"{name}.json");
            var expected = golden.RootElement;
            var sourceUrl = new Uri(expected.GetProperty("sourceUrl").GetString()!, UriKind.Absolute);
            var actual = new FeedParser().Parse(ContractTestData.Fixture("feeds", $"{name}.xml"), sourceUrl);

            Assert.Equal(expected.GetProperty("title").GetString(), actual.Title);
            var expectedItems = expected.GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(expectedItems.Length, actual.Items.Count);
            for (var index = 0; index < expectedItems.Length; index++)
            {
                var item = expectedItems[index];
                var parsed = actual.Items[index];
                Assert.Equal(item.GetProperty("title").GetString(), parsed.Title);
                Assert.Equal(item.GetProperty("url").GetString(), parsed.Url.AbsoluteUri);
                Assert.Equal(ContractTestData.NullableText(item, "sourceId"), parsed.SourceId);
                Assert.Equal(ContractTestData.NullableText(item, "publishedText"), parsed.PublishedText);
                Assert.Equal(ContractTestData.NullableLong(item, "publishedAtMillis"), parsed.PublishedAtMillis);
                Assert.Equal(ContractTestData.NullableText(item, "mediaUrl"), parsed.MediaUrl?.AbsoluteUri);
                Assert.Equal(ContractTestData.NullableText(item, "mediaType"), parsed.MediaType);
                Assert.Equal(ContractTestData.NullableText(item, "durationText"), parsed.DurationText);
            }
        }
    }

    [Fact]
    public void XmlWithDocumentTypeIsRejected()
    {
        const string unsafeFeed = "<!DOCTYPE rss [<!ENTITY x SYSTEM 'file:///windows/win.ini'>]><rss version='2.0'><channel><title>&x;</title></channel></rss>";
        Assert.Throws<InvalidDataException>(() => new FeedParser().Parse(
            System.Text.Encoding.UTF8.GetBytes(unsafeFeed),
            new Uri("https://example.test/feed.xml")));
    }

    [Fact]
    public void AtomAudioLinkEnclosureIsDetectedAfterImageEnclosure()
    {
        const string feed = """
            <feed xmlns="http://www.w3.org/2005/Atom">
              <title>Podcast</title>
              <entry>
                <title>Episode</title>
                <id>episode-1</id>
                <updated>2026-07-22T13:14:00+02:00</updated>
                <link href="https://example.test/episodes/1" />
                <link rel="enclosure" href="https://example.test/cover.jpg" type="image/jpeg" />
                <link rel="enclosure" href="https://cdn.example.test/episode.mp3" type="audio/mpeg" />
              </entry>
            </feed>
            """;

        var parsed = new FeedParser().Parse(
            System.Text.Encoding.UTF8.GetBytes(feed),
            new Uri("https://example.test/podcast.atom"));

        Assert.Equal("https://cdn.example.test/episode.mp3", Assert.Single(parsed.Items).MediaUrl?.AbsoluteUri);
    }

    [Fact]
    public void SubscriptionRejectsCredentialsInUrl()
    {
        Assert.Throws<ArgumentException>(() => FeedSubscription.Create(
            "Unsafe",
            "https://user:password@example.test/feed.xml",
            SubscriptionKind.Rss));
    }
}
