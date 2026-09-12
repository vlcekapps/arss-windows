using System.Text.Json;
using ARSS.Core.Monitoring;

namespace ARSS.Core.Tests;

public sealed class JsonCheckpointStoreTests
{
    [Fact]
    public async Task StorePersistsAtomicBoundedBaselinesAndSeparatesKinds()
    {
        using var directory = new TemporaryDirectory();
        var url = new Uri("https://example.test/feed");
        var first = new JsonCheckpointStore(directory.Path);

        var rssBaseline = await first.RecordSuccessfulFetchAsync(
            MonitorKind.Rss,
            url,
            ["old"]);
        var podcastBaseline = await first.RecordSuccessfulFetchAsync(
            MonitorKind.Podcast,
            url,
            ["old"]);
        var reopened = new JsonCheckpointStore(directory.Path);
        var rssNext = await reopened.RecordSuccessfulFetchAsync(
            MonitorKind.Rss,
            url,
            ["new", "old"]);

        Assert.True(rssBaseline.IsBaseline);
        Assert.True(podcastBaseline.IsBaseline);
        Assert.False(rssNext.IsBaseline);
        Assert.Equal(["new"], rssNext.NewIds);
        Assert.Equal(["new", "old"], (await reopened.LoadAsync(MonitorKind.Rss, url))!.Ids);
        Assert.Equal(["old"], (await reopened.LoadAsync(MonitorKind.Podcast, url))!.Ids);
        Assert.True(File.Exists(first.FilePath));
        Assert.InRange(new FileInfo(first.FilePath).Length, 1, JsonCheckpointStore.MaximumFileBytes);
        Assert.Empty(Directory.EnumerateFiles(directory.Path, "*.tmp"));

        var json = await File.ReadAllTextAsync(first.FilePath);
        Assert.DoesNotContain(url.AbsoluteUri, json, StringComparison.Ordinal);
        using var parsed = JsonDocument.Parse(json);
        Assert.Equal(1, parsed.RootElement.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task ConcurrentStoreInstancesDoNotLoseEachOthersCheckpoint()
    {
        using var directory = new TemporaryDirectory();
        var first = new JsonCheckpointStore(directory.Path);
        var second = new JsonCheckpointStore(directory.Path);
        var rssUrl = new Uri("https://example.test/rss");
        var podcastUrl = new Uri("https://example.test/podcast");

        await Task.WhenAll(
            first.RecordSuccessfulFetchAsync(MonitorKind.Rss, rssUrl, ["rss-old"]),
            second.RecordSuccessfulFetchAsync(MonitorKind.Podcast, podcastUrl, ["podcast-old"]));

        Assert.Equal(
            ["rss-old"],
            (await second.LoadAsync(MonitorKind.Rss, rssUrl))!.Ids);
        Assert.Equal(
            ["podcast-old"],
            (await first.LoadAsync(MonitorKind.Podcast, podcastUrl))!.Ids);
    }

    [Fact]
    public async Task CorruptAndOversizedFilesBecomeSilentBaselinesInsteadOfNotificationStorms()
    {
        using var directory = new TemporaryDirectory();
        var store = new JsonCheckpointStore(directory.Path);
        Directory.CreateDirectory(directory.Path);
        await File.WriteAllTextAsync(store.FilePath, "{not-json");

        var afterCorruption = await store.RecordSuccessfulFetchAsync(
            MonitorKind.Rss,
            new Uri("https://example.test/corrupt"),
            ["already-present"]);

        Assert.True(afterCorruption.IsBaseline);
        Assert.Empty(afterCorruption.NewIds);
        using (JsonDocument.Parse(await File.ReadAllBytesAsync(store.FilePath)))
        {
        }

        await using (var oversized = new FileStream(
            store.FilePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None))
        {
            oversized.SetLength(JsonCheckpointStore.MaximumFileBytes + 1L);
        }
        var afterOversize = await store.RecordSuccessfulFetchAsync(
            MonitorKind.Podcast,
            new Uri("https://example.test/oversized"),
            ["already-present"]);

        Assert.True(afterOversize.IsBaseline);
        Assert.Empty(afterOversize.NewIds);
        Assert.InRange(
            new FileInfo(store.FilePath).Length,
            1,
            JsonCheckpointStore.MaximumFileBytes);
    }

    [Fact]
    public async Task CancellationLeavesExistingFileUntouchedAndNoTemporaryFile()
    {
        using var directory = new TemporaryDirectory();
        var store = new JsonCheckpointStore(directory.Path);
        var url = new Uri("https://example.test/feed");
        await store.RecordSuccessfulFetchAsync(MonitorKind.Rss, url, ["old"]);
        var original = await File.ReadAllBytesAsync(store.FilePath);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.RecordSuccessfulFetchAsync(
                MonitorKind.Rss,
                url,
                ["new", "old"],
                cancellation.Token));

        Assert.Equal(original, await File.ReadAllBytesAsync(store.FilePath));
        Assert.Empty(Directory.EnumerateFiles(directory.Path, "*.tmp"));
    }

    [Fact]
    public async Task StoreRejectsUnsafeFeedUrlsAndUnboundedIdentitiesBeforeWriting()
    {
        using var directory = new TemporaryDirectory();
        var store = new JsonCheckpointStore(directory.Path);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.RecordSuccessfulFetchAsync(
                MonitorKind.Rss,
                new Uri("https://user:secret@example.test/feed"),
                ["item"]));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            store.RecordSuccessfulFetchAsync(
                MonitorKind.Rss,
                new Uri("https://example.test/feed"),
                [new string('x', JsonCheckpointStore.MaximumStoredIdentityCodePoints + 1)]));

        Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public async Task DurableStoreKeepsLongFeedStateAtTwoHundredFiftySixIds()
    {
        using var directory = new TemporaryDirectory();
        var store = new JsonCheckpointStore(directory.Path);
        var url = new Uri("https://example.test/long-feed");
        var initial = Enumerable.Range(0, 400).Select(index => $"item-{index}").ToArray();

        await store.RecordSuccessfulFetchAsync(MonitorKind.Rss, url, initial);
        var result = await store.RecordSuccessfulFetchAsync(
            MonitorKind.Rss,
            url,
            ["new", .. initial]);
        var state = await store.LoadAsync(MonitorKind.Rss, url);

        Assert.Equal(["new"], result.NewIds);
        Assert.NotNull(state);
        Assert.Equal(CheckpointState.MaximumIdsPerFeed, state!.Ids.Count);
        Assert.Equal(CheckpointEdge.Start, state.Edge);
        Assert.False(state.Complete);
    }

    [Fact]
    public async Task PendingCheckpointBecomesDurableOnlyAfterAcknowledgement()
    {
        using var directory = new TemporaryDirectory();
        var url = new Uri("https://example.test/two-phase");
        var first = new JsonCheckpointStore(directory.Path);
        await first.RecordSuccessfulFetchAsync(MonitorKind.Rss, url, ["old"]);

        var preparation = await first.PrepareSuccessfulFetchAsync(
            MonitorKind.Rss,
            url,
            ["new", "old"]);
        var pending = Assert.IsType<PendingCheckpointSnapshot>(
            preparation.PendingCheckpoint);
        var reopened = new JsonCheckpointStore(directory.Path);

        Assert.Equal(["new"], preparation.NewIds);
        Assert.Equal(["old"], (await reopened.LoadAsync(MonitorKind.Rss, url))!.Ids);

        await reopened.AcknowledgeAsync(pending);

        Assert.Equal(
            ["new", "old"],
            (await first.LoadAsync(MonitorKind.Rss, url))!.Ids);
        Assert.Empty(Directory.EnumerateFiles(directory.Path, "*.tmp"));
    }

    [Fact]
    public async Task StaleAcknowledgementCannotOverwriteNewerCheckpoint()
    {
        using var directory = new TemporaryDirectory();
        var url = new Uri("https://example.test/stale-ack");
        var store = new JsonCheckpointStore(directory.Path);
        await store.RecordSuccessfulFetchAsync(MonitorKind.Rss, url, ["old"]);
        var pending = Assert.IsType<PendingCheckpointSnapshot>(
            (await store.PrepareSuccessfulFetchAsync(
                MonitorKind.Rss,
                url,
                ["new", "old"])).PendingCheckpoint);
        await store.RecordSuccessfulFetchAsync(
            MonitorKind.Rss,
            url,
            ["manual", "new", "old"]);

        await store.AcknowledgeAsync(pending);

        Assert.Equal(
            ["manual", "new", "old"],
            (await store.LoadAsync(MonitorKind.Rss, url))!.Ids);
    }

    [Fact]
    public async Task CrossProcessLockWaitIsCancellableAndLeavesFileUntouched()
    {
        using var directory = new TemporaryDirectory();
        var store = new JsonCheckpointStore(directory.Path);
        var url = new Uri("https://example.test/file-lock");
        await store.RecordSuccessfulFetchAsync(MonitorKind.Rss, url, ["old"]);
        var original = await File.ReadAllBytesAsync(store.FilePath);
        await using var externalLock = new FileStream(
            Path.Combine(directory.Path, JsonCheckpointStore.LockFileName),
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None,
            bufferSize: 1,
            FileOptions.Asynchronous);
        using var cancellation = new CancellationTokenSource();

        var blockedWrite = store.RecordSuccessfulFetchAsync(
            MonitorKind.Rss,
            url,
            ["new", "old"],
            cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blockedWrite);
        Assert.Equal(original, await File.ReadAllBytesAsync(store.FilePath));
        Assert.Empty(Directory.EnumerateFiles(directory.Path, "*.tmp"));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"arss-checkpoints-{Guid.NewGuid():N}");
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
