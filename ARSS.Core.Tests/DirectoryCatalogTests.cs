using System.Text;
using ARSS.Core.Directories;

namespace ARSS.Core.Tests;

public sealed class DirectoryCatalogTests
{
    [Theory]
    [InlineData("Příliš žluťoučký kůň", "prilis zlutoucky kun")]
    [InlineData("ﬃ Straße", "ffi strasse")]
    [InlineData("  ČT—Sport\tHD!  ", "ct sport hd")]
    [InlineData("Σίσυφος ς", "σισυφοσ σ")]
    public void SearchNormalizationIsLocaleIndependent(string value, string expected)
    {
        Assert.Equal(expected, DirectorySearch.Normalize(value));
    }

    [Fact]
    public void SearchUsesPhraseOrEveryCandidateWordPrefix()
    {
        Assert.True(DirectorySearch.Matches("srdce nevi", "Srdce nevidomého dopraváka"));
        Assert.True(DirectorySearch.Matches("srdce nevidomeho", "Srdce nevidomého dopraváka"));
        Assert.True(DirectorySearch.Matches("oba", "foobar"));
        Assert.True(DirectorySearch.Matches("nevi dop", "Srdce nevidomého", "Dopraváka"));
        Assert.False(DirectorySearch.Matches("oba azq", "foobar bazqux"));
        Assert.False(DirectorySearch.Matches("vino radska", "Vinohradská"));
        Assert.True(DirectorySearch.Matches("   ", "anything"));
    }

    [Fact]
    public void VendoredRssDirectoryIsCompleteOfflineAndSearchable()
    {
        var directory = RssDirectory.LoadFromContract(ContractTestData.Root);

        Assert.Equal(118, directory.Entries.Count);
        Assert.All(directory.Entries, entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Title));
            Assert.True(entry.Url.Scheme is "http" or "https");
            Assert.Empty(entry.Url.UserInfo);
        });

        var results = directory.Search("android auth");
        Assert.NotEmpty(results);
        Assert.All(results, entry =>
            Assert.True(DirectorySearch.Matches("android auth", entry.Title, entry.Url.AbsoluteUri)));
        Assert.Contains(results, entry => entry.Title == "Android Authority");
        Assert.Empty(directory.Search("   "));
        Assert.True(directory.Search("rss").Count <= DirectorySearch.MaximumResults);
    }

    [Fact]
    public void OpmlParserSupportsNestedOutlinesFallbackTitlesAndSafeUrls()
    {
        const string opml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <opml version="2.0">
              <body>
                <outline text="Folder">
                  <outline title=" First feed " xmlUrl="https://example.test/one.xml"/>
                  <outline text="Text fallback" xmlUrl="http://example.test/two.xml"/>
                  <outline xmlUrl="https://fallback.test/feed"/>
                  <outline title="Credentials" xmlUrl="https://user:secret@example.test/private"/>
                  <outline title="Local" xmlUrl="file:///tmp/feed.xml"/>
                </outline>
              </body>
            </opml>
            """;

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(opml));
        var directory = RssDirectory.Load(stream);

        Assert.Collection(
            directory.Entries,
            entry => Assert.Equal(("First feed", "https://example.test/one.xml"),
                (entry.Title, entry.Url.AbsoluteUri)),
            entry => Assert.Equal(("Text fallback", "http://example.test/two.xml"),
                (entry.Title, entry.Url.AbsoluteUri)),
            entry => Assert.Equal(("fallback.test", "https://fallback.test/feed"),
                (entry.Title, entry.Url.AbsoluteUri)));
    }

    [Fact]
    public void SearchIsStableDeduplicatedAndBounded()
    {
        var first = new DirectoryEntry("News first", new Uri("https://example.test/feed"));
        var duplicate = new DirectoryEntry("News duplicate", new Uri("https://example.test/feed"));
        var second = new DirectoryEntry("News second", new Uri("https://example.test/other"));

        var results = DirectorySearch.SearchRss("news", [first, duplicate, second], maximumResults: 2);

        Assert.Equal([first, second], results);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            DirectorySearch.SearchRss("news", [first], maximumResults: 0));
    }

    [Fact]
    public void OpmlParserRejectsDtdAndNonOpmlDocuments()
    {
        const string withDtd = "<!DOCTYPE opml [<!ENTITY xxe SYSTEM 'file:///secret'>]>" +
                               "<opml><body><outline title='Bad' xmlUrl='https://example.test/&xxe;'/></body></opml>";
        using var dtdStream = new MemoryStream(Encoding.UTF8.GetBytes(withDtd));
        Assert.Throws<InvalidDataException>(() => RssDirectory.Load(dtdStream));

        using var wrongRoot = new MemoryStream(Encoding.UTF8.GetBytes("<rss/>"));
        Assert.Throws<InvalidDataException>(() => RssDirectory.Load(wrongRoot));
    }
}
