using System.Text;
using System.Text.Json;
using ARSS.Core.Feeds;
using ARSS.Core.Storage;

namespace ARSS.Core.Tests;

public sealed class SubscriptionStorageTests
{
    [Fact]
    public void OpmlRoundTripPreservesUnicodeEscapingKindsAndPersistentIds()
    {
        var expected = new[]
        {
            new FeedSubscription(
                Guid.Parse("55ae45cb-11b6-4515-a431-dbc47bb814e6"),
                "Zprávy & <počasí> 😀",
                new Uri("https://example.test/rss?a=1&b=2"),
                SubscriptionKind.Rss),
        };
        using var output = new MemoryStream();

        OpmlCodec.Write(output, expected, SubscriptionKind.Rss);
        output.Position = 0;
        var actual = OpmlCodec.Read(output, SubscriptionKind.Rss);

        Assert.Equal(expected, actual);
        var text = Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains("xmlUrl=\"https://example.test/rss?a=1&amp;b=2\"", text, StringComparison.Ordinal);
        Assert.Contains("arssId=\"55ae45cb-11b6-4515-a431-dbc47bb814e6\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void OpmlReadFlattensFoldersUsesCaseInsensitiveAttributesAndSkipsUnsafeUrls()
    {
        const string document = """
            <?xml version="1.0" encoding="UTF-8"?>
            <opml version="2.0"><body>
              <outline text="Folder">
                <outline TITLE="TN.cz" XMLURL="https://tn.nova.cz/feed/atom/tnnova-2" />
                <outline text="Second" url="http://two.example/feed" />
                <outline text="Credentials" xmlUrl="https://user:secret@example.test/feed" />
                <outline text="Local" xmlUrl="file:///tmp/feed" />
              </outline>
              <outline xmlUrl="https://fallback.example/path" />
            </body></opml>
            """;

        var first = Read(document, SubscriptionKind.Rss);
        var second = Read(document, SubscriptionKind.Rss);

        Assert.Collection(
            first,
            item =>
            {
                Assert.Equal("TN.cz", item.Title);
                Assert.Equal("https://tn.nova.cz/feed/atom/tnnova-2", item.Url.AbsoluteUri);
            },
            item => Assert.Equal("Second", item.Title),
            item => Assert.Equal("fallback.example", item.Title));
        Assert.Equal(first.Select(value => value.Id), second.Select(value => value.Id));
        Assert.All(first, value => Assert.Equal(SubscriptionKind.Rss, value.Kind));
    }

    [Fact]
    public void OpmlReadRejectsDoctypeAndExternalEntityPayloads()
    {
        const string hostile = """
            <!DOCTYPE opml [<!ENTITY secret SYSTEM "file:///etc/passwd">]>
            <opml><body><outline text="&secret;" xmlUrl="https://example.test/feed" /></body></opml>
            """;

        Assert.Throws<OpmlException>(() => Read(hostile, SubscriptionKind.Rss));
    }

    [Fact]
    public void OpmlReadEnforcesByteOutlineDepthTitleAndUrlLimits()
    {
        using var oversized = new MemoryStream(new byte[OpmlCodec.MaximumOpmlBytes + 1]);
        Assert.Throws<OpmlLimitException>(() => OpmlCodec.Read(oversized, SubscriptionKind.Rss));

        var outlines = string.Concat(Enumerable.Range(0, OpmlCodec.MaximumOutlines + 1).Select(
            index => $"<outline text=\"Folder {index}\" />"));
        Assert.Throws<OpmlLimitException>(() => Read($"<opml><body>{outlines}</body></opml>", SubscriptionKind.Rss));

        var deep = $"<opml>{StringSequence("<x>", OpmlCodec.MaximumXmlDepth)}" +
            $"{StringSequence("</x>", OpmlCodec.MaximumXmlDepth)}</opml>";
        Assert.Throws<OpmlLimitException>(() => Read(deep, SubscriptionKind.Rss));

        var longTitle = new string('x', OpmlCodec.MaximumTitleCodePoints + 1);
        Assert.Throws<OpmlLimitException>(() => Read(
            $"<opml><outline text=\"{longTitle}\" xmlUrl=\"https://example.test/feed\" /></opml>",
            SubscriptionKind.Rss));

        var longUrl = "https://example.test/" + new string('x', OpmlCodec.MaximumUrlCodePoints);
        Assert.Throws<OpmlLimitException>(() => Read(
            $"<opml><outline text=\"Feed\" xmlUrl=\"{longUrl}\" /></opml>",
            SubscriptionKind.Rss));
    }

    [Fact]
    public void OpmlWriteSanitizesXml10CharactersAndValidatesFamilyAndLimits()
    {
        var brokenSurrogate = new string(['\ud800']);
        var item = new FeedSubscription(
            Guid.NewGuid(),
            $"Before\u0001after {brokenSurrogate} 😀",
            new Uri("https://example.test/feed"),
            SubscriptionKind.Rss);
        using var output = new MemoryStream();

        OpmlCodec.Write(output, [item], SubscriptionKind.Rss);
        output.Position = 0;
        var parsed = Assert.Single(OpmlCodec.Read(output, SubscriptionKind.Rss));

        Assert.Equal("Before�after � 😀", parsed.Title);
        using var wrongFamilyOutput = new MemoryStream();
        Assert.Throws<OpmlValidationException>(() =>
            OpmlCodec.Write(wrongFamilyOutput, [item], SubscriptionKind.Podcast));
        Assert.Equal(0, wrongFamilyOutput.Length);

        var tooMany = Enumerable.Range(0, OpmlCodec.MaximumOutlines + 1)
            .Select(index => FeedSubscription.Create(
                $"Feed {index}",
                $"https://example.test/{index}",
                SubscriptionKind.Rss));
        using var excessiveOutput = new MemoryStream();
        Assert.Throws<OpmlLimitException>(() =>
            OpmlCodec.Write(excessiveOutput, tooMany, SubscriptionKind.Rss));
    }

    [Fact]
    public async Task StoreUsesSeparateCompatibleOpmlFilesAndPreservesPublicApi()
    {
        using var directory = new TemporaryDirectory();
        var store = new SubscriptionStore(directory.Path);
        var expected = new[]
        {
            FeedSubscription.Create("RSS", "https://example.test/rss", SubscriptionKind.Rss),
            FeedSubscription.Create("Podcast", "https://example.test/podcast", SubscriptionKind.Podcast),
        };

        await store.SaveAsync(expected);
        await store.SaveAsync(expected);
        var actual = await store.LoadAsync();

        Assert.Equal(expected, actual);
        Assert.True(File.Exists(System.IO.Path.Combine(directory.Path, SubscriptionStore.RssFileName)));
        Assert.True(File.Exists(System.IO.Path.Combine(directory.Path, SubscriptionStore.PodcastFileName)));
        Assert.False(File.Exists(System.IO.Path.Combine(directory.Path, SubscriptionStore.LegacyFileName)));
        Assert.Empty(Directory.EnumerateFiles(directory.Path, "*.tmp"));
    }

    [Fact]
    public async Task LegacyJsonMigrationIsLosslessArchivedAndIdempotentAfterPartialProgress()
    {
        using var directory = new TemporaryDirectory();
        var rss = new FeedSubscription(
            Guid.Parse("504ff6e4-4f60-487a-af6b-a77110cd6f36"),
            "Původní RSS",
            new Uri("https://example.test/rss"),
            SubscriptionKind.Rss);
        var podcast = new FeedSubscription(
            Guid.Parse("94a27534-3143-44ce-9d87-fcfeb81456a2"),
            "Původní podcast",
            new Uri("https://example.test/podcast"),
            SubscriptionKind.Podcast);
        var rssPath = System.IO.Path.Combine(directory.Path, SubscriptionStore.RssFileName);
        await using (var partial = File.Create(rssPath))
        {
            OpmlCodec.Write(partial, [rss], SubscriptionKind.Rss);
        }

        var legacyBytes = LegacyJson(rss, podcast);
        var legacyPath = System.IO.Path.Combine(directory.Path, SubscriptionStore.LegacyFileName);
        await File.WriteAllBytesAsync(legacyPath, legacyBytes);

        var migrated = await new SubscriptionStore(directory.Path).LoadAsync();
        var loadedAgain = await new SubscriptionStore(directory.Path).LoadAsync();

        Assert.Equal(new[] { rss, podcast }, migrated);
        Assert.Equal(migrated, loadedAgain);
        Assert.False(File.Exists(legacyPath));
        var archivePath = System.IO.Path.Combine(directory.Path, SubscriptionStore.MigratedLegacyFileName);
        Assert.Equal(legacyBytes, await File.ReadAllBytesAsync(archivePath));
        Assert.Empty(Directory.EnumerateFiles(directory.Path, "*.tmp"));
    }

    [Fact]
    public async Task CorruptLegacyJsonAndOpmlAreNeverSilentlyReplaced()
    {
        using var legacyDirectory = new TemporaryDirectory();
        var legacyPath = System.IO.Path.Combine(legacyDirectory.Path, SubscriptionStore.LegacyFileName);
        var corruptJson = Encoding.UTF8.GetBytes("[{not-json]");
        await File.WriteAllBytesAsync(legacyPath, corruptJson);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new SubscriptionStore(legacyDirectory.Path).LoadAsync());
        Assert.Equal(corruptJson, await File.ReadAllBytesAsync(legacyPath));
        Assert.False(File.Exists(System.IO.Path.Combine(legacyDirectory.Path, SubscriptionStore.RssFileName)));

        using var opmlDirectory = new TemporaryDirectory();
        var opmlPath = System.IO.Path.Combine(opmlDirectory.Path, SubscriptionStore.PodcastFileName);
        var corruptOpml = Encoding.UTF8.GetBytes("<opml><broken>");
        await File.WriteAllBytesAsync(opmlPath, corruptOpml);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new SubscriptionStore(opmlDirectory.Path).LoadAsync());
        Assert.Equal(corruptOpml, await File.ReadAllBytesAsync(opmlPath));
    }

    [Fact]
    public async Task LegacyMigrationRejectsUnsupportedKindsAndCredentialUrlsWithoutDataLoss()
    {
        using var directory = new TemporaryDirectory();
        var legacyPath = System.IO.Path.Combine(directory.Path, SubscriptionStore.LegacyFileName);
        var invalid = Encoding.UTF8.GetBytes(
            """
            [
              {
                "id": "3bad250c-10f7-4624-9510-1a995f21648f",
                "title": "Unsafe",
                "url": "https://user:secret@example.test/feed",
                "kind": "99"
              }
            ]
            """);
        await File.WriteAllBytesAsync(legacyPath, invalid);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new SubscriptionStore(directory.Path).LoadAsync());

        Assert.Equal(invalid, await File.ReadAllBytesAsync(legacyPath));
        Assert.False(File.Exists(System.IO.Path.Combine(directory.Path, SubscriptionStore.RssFileName)));
        Assert.False(File.Exists(System.IO.Path.Combine(directory.Path, SubscriptionStore.PodcastFileName)));
    }

    [Fact]
    public async Task LegacyMigrationEnforcesTheCombinedStoreByteLimitBeforeParsing()
    {
        using var directory = new TemporaryDirectory();
        var legacyPath = System.IO.Path.Combine(directory.Path, SubscriptionStore.LegacyFileName);
        await using (var oversized = new FileStream(legacyPath, FileMode.CreateNew, FileAccess.Write))
        {
            oversized.SetLength((2L * OpmlCodec.MaximumOpmlBytes) + 1);
        }

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new SubscriptionStore(directory.Path).LoadAsync());

        Assert.Equal((2L * OpmlCodec.MaximumOpmlBytes) + 1, new FileInfo(legacyPath).Length);
        Assert.False(File.Exists(System.IO.Path.Combine(directory.Path, SubscriptionStore.RssFileName)));
        Assert.False(File.Exists(System.IO.Path.Combine(directory.Path, SubscriptionStore.PodcastFileName)));
    }

    [Fact]
    public async Task ValidationFailureLeavesBothExistingStoresUnchanged()
    {
        using var directory = new TemporaryDirectory();
        var store = new SubscriptionStore(directory.Path);
        await store.SaveAsync(
        [
            FeedSubscription.Create("RSS", "https://example.test/rss", SubscriptionKind.Rss),
            FeedSubscription.Create("Podcast", "https://example.test/podcast", SubscriptionKind.Podcast),
        ]);
        var rssPath = System.IO.Path.Combine(directory.Path, SubscriptionStore.RssFileName);
        var podcastPath = System.IO.Path.Combine(directory.Path, SubscriptionStore.PodcastFileName);
        var originalRss = await File.ReadAllBytesAsync(rssPath);
        var originalPodcasts = await File.ReadAllBytesAsync(podcastPath);
        var invalidReplacement = Enumerable.Range(0, OpmlCodec.MaximumOutlines + 1)
            .Select(index => FeedSubscription.Create(
                $"RSS {index}",
                $"https://example.test/rss/{index}",
                SubscriptionKind.Rss));

        await Assert.ThrowsAsync<OpmlLimitException>(() => store.SaveAsync(invalidReplacement));

        Assert.Equal(originalRss, await File.ReadAllBytesAsync(rssPath));
        Assert.Equal(originalPodcasts, await File.ReadAllBytesAsync(podcastPath));
        Assert.Empty(Directory.EnumerateFiles(directory.Path, "*.tmp"));
    }

    private static IReadOnlyList<FeedSubscription> Read(string value, SubscriptionKind kind)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(value));
        return OpmlCodec.Read(input, kind);
    }

    private static string StringSequence(string value, int count) =>
        string.Concat(Enumerable.Repeat(value, count));

    private static byte[] LegacyJson(params FeedSubscription[] subscriptions) =>
        JsonSerializer.SerializeToUtf8Bytes(
            subscriptions.Select(value => new
            {
                id = value.Id.ToString("D"),
                title = value.Title,
                url = value.Url.AbsoluteUri,
                kind = value.Kind.ToString(),
            }));

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"arss-storage-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
