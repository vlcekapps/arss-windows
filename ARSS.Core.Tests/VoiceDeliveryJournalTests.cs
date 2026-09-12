using System.Text.Json;
using ARSS.Core.Feeds;
using ARSS.Core.Monitoring;

namespace ARSS.Core.Tests;

public sealed class VoiceDeliveryJournalTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"arss-voice-receipts-{Guid.NewGuid():N}");

    [Fact]
    public void OnlyCompletedItemsArePersistedAndPendingSpeechResumesAfterFailure()
    {
        var first = Item("one");
        var second = Item("two");
        var journal = new VoiceDeliveryJournal(_directory);
        journal.RetainPending([first, second]);
        Assert.False(journal.Contains(first));
        journal.Record(first);
        var afterRestart = new VoiceDeliveryJournal(_directory);
        afterRestart.RetainPending([first, second]);
        Assert.True(afterRestart.Contains(first));
        Assert.False(afterRestart.Contains(second));
        afterRestart.Record(second);
        Assert.True(new VoiceDeliveryJournal(_directory).Contains(second));
        afterRestart.Clear();
        Assert.False(new VoiceDeliveryJournal(_directory).Contains(first));
        Assert.False(new VoiceDeliveryJournal(_directory).Contains(second));
    }

    [Fact]
    public void StaleReceiptsArePrunedWithoutDiscardingStillPendingItems()
    {
        var first = Item("one");
        var second = Item("two");
        var journal = new VoiceDeliveryJournal(_directory);
        journal.Record(first);
        journal.Record(second);
        journal.RetainPending([second]);
        var loaded = new VoiceDeliveryJournal(_directory);
        Assert.False(loaded.Contains(first));
        Assert.True(loaded.Contains(second));
        loaded.RetainPending([]);
        Assert.False(new VoiceDeliveryJournal(_directory).Contains(second));
    }

    [Fact]
    public void PartialCheckpointAcknowledgementPreservesReceiptsForUnavailableFeeds()
    {
        var unavailableFeedItem = Item("previously-spoken");
        var availableFeedItem = Item("also-spoken") with
        {
            Subscription = FeedSubscription.Create("Other feed", "https://other.example.test/feed", SubscriptionKind.Rss),
        };
        var journal = new VoiceDeliveryJournal(_directory);
        journal.Record(unavailableFeedItem);
        journal.Record(availableFeedItem);
        // The next fetch contains only the second feed. Its checkpoint can be
        // acknowledged without making the first feed's delivered title repeat.
        journal.AcknowledgeDelivered([availableFeedItem]);
        var afterRestart = new VoiceDeliveryJournal(_directory);
        Assert.True(afterRestart.Contains(unavailableFeedItem));
        Assert.False(afterRestart.Contains(availableFeedItem));
        // The unavailable feed recovers: retain its receipt, skip speaking it,
        // then clear only after its checkpoint was successfully acknowledged.
        afterRestart.RetainPending([unavailableFeedItem]);
        Assert.True(afterRestart.Contains(unavailableFeedItem));
        afterRestart.Clear();
        Assert.False(new VoiceDeliveryJournal(_directory).Contains(unavailableFeedItem));
    }

    [Fact]
    public void FileContainsOnlyBoundedHashesAndIdentityIgnoresPresentationChanges()
    {
        var item = Item("secret-identifier");
        var journal = new VoiceDeliveryJournal(_directory);
        journal.Record(item);
        journal.Record(item);
        var path = Path.Combine(_directory, "receipts.json");
        var content = File.ReadAllText(path);
        var hashes = JsonSerializer.Deserialize<string[]>(content)!;
        Assert.Single(hashes);
        Assert.Equal(64, hashes[0].Length);
        Assert.All(hashes[0], character => Assert.True(char.IsAsciiHexDigit(character)));
        Assert.DoesNotContain(item.Subscription.Url.AbsoluteUri, content);
        Assert.DoesNotContain(item.Subscription.Title, content);
        Assert.DoesNotContain(item.Item.Title, content);
        Assert.DoesNotContain(item.StableId, content);
        Assert.True(journal.Contains(item with
        {
            Subscription = item.Subscription with { Id = Guid.NewGuid(), Title = "Renamed" },
            Item = item.Item with { Title = "Updated title" },
        }));
        Assert.Empty(Directory.EnumerateFiles(_directory, "receipts.json.tmp-*"));
    }

    [Fact]
    public void IdentitySeparatesFeedsKindsAndStableIds()
    {
        var item = Item("one");
        var journal = new VoiceDeliveryJournal(_directory);
        journal.Record(item);
        Assert.False(journal.Contains(item with { Kind = MonitorKind.Podcast }));
        Assert.False(journal.Contains(item with { Subscription = item.Subscription with { Url = new Uri("https://different.example/feed") } }));
        Assert.False(journal.Contains(item with { StableId = "two" }));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("[\"private title\"]")]
    [InlineData("[\"not a hash\"")]
    public void CorruptReceiptFileFailsClosedInsteadOfRepeatingAllSpeech(string content)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "receipts.json"), content);
        Assert.Throws<InvalidDataException>(() => new VoiceDeliveryJournal(_directory));
    }

    [Fact]
    public void FailedDurableWriteDoesNotMarkAnItemAsSpokenInMemory()
    {
        var item = Item("one");
        var journal = new VoiceDeliveryJournal(_directory);
        Directory.CreateDirectory(Path.Combine(_directory, "receipts.json"));
        var failure = Record.Exception(() => journal.Record(item));
        Assert.True(failure is IOException or UnauthorizedAccessException);
        Assert.False(journal.Contains(item));
        Assert.Empty(Directory.EnumerateFiles(_directory, "receipts.json.tmp-*"));
    }

    [Fact]
    public void OversizedReceiptCollectionIsRejectedBeforeItCanGrowWithoutBound()
    {
        Directory.CreateDirectory(_directory);
        var values = Enumerable.Repeat(new string('A', 64), VoiceDeliveryJournal.MaximumReceipts + 1).ToArray();
        File.WriteAllBytes(Path.Combine(_directory, "receipts.json"), JsonSerializer.SerializeToUtf8Bytes(values));
        Assert.Throws<InvalidDataException>(() => new VoiceDeliveryJournal(_directory));
    }

    private static NewFeedItem Item(string stableId) => new(MonitorKind.Rss,
        FeedSubscription.Create("Private feed", "https://example.test/private/feed", SubscriptionKind.Rss),
        new FeedItem("Private headline", new Uri("https://example.test/article"), stableId, null, null, null, null, null), stableId);

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
