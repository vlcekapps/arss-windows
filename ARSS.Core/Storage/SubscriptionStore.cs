using System.Text.Json;
using ARSS.Core.Feeds;

namespace ARSS.Core.Storage;

public sealed class SubscriptionStore
{
    public const string RssFileName = "readFeeds.opml";
    public const string PodcastFileName = "podcasts.opml";
    public const string LegacyFileName = "subscriptions.json";
    public const string MigratedLegacyFileName = "subscriptions.json.migrated";

    private const int MaximumLegacyJsonBytes = 2 * OpmlCodec.MaximumOpmlBytes;
    private const int MaximumLegacySubscriptions = 2 * OpmlCodec.MaximumOutlines;

    private static readonly JsonSerializerOptions LegacyJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };
    private static readonly SemaphoreSlim StoreGate = new(1, 1);

    private readonly string _directory;
    private readonly string _rssPath;
    private readonly string _podcastPath;
    private readonly string _legacyPath;
    private readonly string _migratedLegacyPath;

    public SubscriptionStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(_directory);
        _rssPath = Path.Combine(_directory, RssFileName);
        _podcastPath = Path.Combine(_directory, PodcastFileName);
        _legacyPath = Path.Combine(_directory, LegacyFileName);
        _migratedLegacyPath = Path.Combine(_directory, MigratedLegacyFileName);
    }

    public async Task<IReadOnlyList<FeedSubscription>> LoadAsync(CancellationToken cancellationToken = default)
    {
        await StoreGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MigrateLegacyAsync(cancellationToken).ConfigureAwait(false);
            var rss = await LoadFamilyAsync(_rssPath, SubscriptionKind.Rss, cancellationToken).ConfigureAwait(false);
            var podcasts = await LoadFamilyAsync(_podcastPath, SubscriptionKind.Podcast, cancellationToken).ConfigureAwait(false);
            return rss.Concat(podcasts).ToArray();
        }
        finally
        {
            StoreGate.Release();
        }
    }

    public async Task SaveAsync(
        IEnumerable<FeedSubscription> subscriptions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = subscriptions.ToArray();
        if (snapshot.Any(value => value is null || !Enum.IsDefined(value.Kind)))
        {
            throw new OpmlValidationException("Subscription kind is unsupported.");
        }

        // Validate and serialize both complete families before replacing either store.
        var rssPayload = OpmlCodec.Serialize(
            snapshot.Where(value => value.Kind == SubscriptionKind.Rss),
            SubscriptionKind.Rss);
        var podcastPayload = OpmlCodec.Serialize(
            snapshot.Where(value => value.Kind == SubscriptionKind.Podcast),
            SubscriptionKind.Podcast);

        await StoreGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await AtomicWriteFamiliesAsync(rssPayload, podcastPayload, cancellationToken).ConfigureAwait(false);
            TryArchiveLegacy();
        }
        finally
        {
            StoreGate.Release();
        }
    }

    private async Task MigrateLegacyAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_legacyPath))
        {
            return;
        }

        var legacy = await LoadLegacyAsync(cancellationToken).ConfigureAwait(false);
        var rss = await LoadFamilyAsync(_rssPath, SubscriptionKind.Rss, cancellationToken).ConfigureAwait(false);
        var podcasts = await LoadFamilyAsync(_podcastPath, SubscriptionKind.Podcast, cancellationToken).ConfigureAwait(false);
        var mergedRss = MergeExact(rss, legacy.Where(value => value.Kind == SubscriptionKind.Rss));
        var mergedPodcasts = MergeExact(podcasts, legacy.Where(value => value.Kind == SubscriptionKind.Podcast));

        // Serialize both families before touching either file. If a process stops between
        // the two atomic replacements, the retained JSON makes the next migration retry
        // idempotent and fills the missing family without duplicating completed entries.
        var rssPayload = OpmlCodec.Serialize(mergedRss, SubscriptionKind.Rss);
        var podcastPayload = OpmlCodec.Serialize(mergedPodcasts, SubscriptionKind.Podcast);
        await AtomicWriteFamiliesAsync(rssPayload, podcastPayload, cancellationToken).ConfigureAwait(false);
        TryArchiveLegacy();
    }

    private static FeedSubscription[] MergeExact(
        IReadOnlyList<FeedSubscription> existing,
        IEnumerable<FeedSubscription> migrated)
    {
        var result = existing.ToList();
        var known = existing.ToHashSet();
        foreach (var value in migrated)
        {
            if (known.Add(value))
            {
                result.Add(value);
            }
        }

        return result.ToArray();
    }

    private static async Task<IReadOnlyList<FeedSubscription>> LoadFamilyAsync(
        string path,
        SubscriptionKind kind,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return Array.Empty<FeedSubscription>();
        }

        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            cancellationToken.ThrowIfCancellationRequested();
            return OpmlCodec.Read(stream, kind);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (OpmlException error)
        {
            throw new InvalidDataException($"Saved subscriptions in {Path.GetFileName(path)} are damaged.", error);
        }
        catch (IOException error)
        {
            throw new InvalidDataException($"Saved subscriptions in {Path.GetFileName(path)} could not be read.", error);
        }
    }

    private async Task<IReadOnlyList<FeedSubscription>> LoadLegacyAsync(CancellationToken cancellationToken)
    {
        try
        {
            var info = new FileInfo(_legacyPath);
            if (info.Length > MaximumLegacyJsonBytes)
            {
                throw new InvalidDataException("Legacy subscriptions exceed the migration byte limit.");
            }

            var payload = await ReadLegacyBytesAsync(cancellationToken).ConfigureAwait(false);
            var values = JsonSerializer.Deserialize<List<StoredSubscription>>(
                payload,
                LegacyJsonOptions) ?? [];
            if (values.Count > MaximumLegacySubscriptions)
            {
                throw new InvalidDataException("Legacy subscriptions contain too many entries.");
            }

            var result = values.Select(ToModel).ToArray();
            if (result.Count(value => value.Kind == SubscriptionKind.Rss) > OpmlCodec.MaximumOutlines ||
                result.Count(value => value.Kind == SubscriptionKind.Podcast) > OpmlCodec.MaximumOutlines)
            {
                throw new InvalidDataException("Legacy subscriptions cannot fit into the bounded OPML stores.");
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException("Saved legacy subscriptions are damaged or unreadable.", error);
        }
    }

    private async Task<byte[]> ReadLegacyBytesAsync(CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            _legacyPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var remaining = MaximumLegacyJsonBytes + 1 - checked((int)output.Length);
            var read = await stream.ReadAsync(
                buffer.AsMemory(0, Math.Min(buffer.Length, remaining)),
                cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return output.ToArray();
            }

            output.Write(buffer, 0, read);
            if (output.Length > MaximumLegacyJsonBytes)
            {
                throw new InvalidDataException("Legacy subscriptions exceed the migration byte limit.");
            }
        }
    }

    private static FeedSubscription ToModel(StoredSubscription value)
    {
        if (!Guid.TryParse(value.Id, out var id) ||
            string.IsNullOrWhiteSpace(value.Title) ||
            CodePointCount(value.Title) > OpmlCodec.MaximumTitleCodePoints ||
            string.IsNullOrWhiteSpace(value.Url) ||
            CodePointCount(value.Url) > OpmlCodec.MaximumUrlCodePoints ||
            !Uri.TryCreate(value.Url, UriKind.Absolute, out var url) ||
            (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(url.Host) ||
            !string.IsNullOrEmpty(url.UserInfo) ||
            !Enum.TryParse<SubscriptionKind>(value.Kind, ignoreCase: true, out var kind) ||
            !Enum.IsDefined(kind))
        {
            throw new InvalidDataException("A saved legacy subscription is invalid.");
        }

        return new FeedSubscription(id, value.Title.Trim(), url, kind);
    }

    private static int CodePointCount(string value)
    {
        var count = 0;
        for (var index = 0; index < value.Length; index++, count++)
        {
            if (char.IsHighSurrogate(value[index]) &&
                index + 1 < value.Length &&
                char.IsLowSurrogate(value[index + 1]))
            {
                index++;
            }
        }

        return count;
    }

    private async Task AtomicWriteFamiliesAsync(
        byte[] rssPayload,
        byte[] podcastPayload,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_directory);
        var rssTemporary = TemporaryPath(_rssPath);
        var podcastTemporary = TemporaryPath(_podcastPath);
        try
        {
            await StageWriteAsync(rssTemporary, rssPayload, cancellationToken).ConfigureAwait(false);
            await StageWriteAsync(podcastTemporary, podcastPayload, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            CommitStagedFile(rssTemporary, _rssPath);
            CommitStagedFile(podcastTemporary, _podcastPath);
        }
        finally
        {
            DeleteTemporary(rssTemporary);
            DeleteTemporary(podcastTemporary);
        }
    }

    private static async Task StageWriteAsync(
        string temporary,
        byte[] payload,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            temporary,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.WriteThrough);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        stream.Flush(flushToDisk: true);
    }

    private static void CommitStagedFile(string temporary, string destination)
    {
        if (File.Exists(destination))
        {
            File.Replace(temporary, destination, destinationBackupFileName: null, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(temporary, destination);
        }
    }

    private string TemporaryPath(string destination) =>
        Path.Combine(_directory, $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");

    private static void DeleteTemporary(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private void TryArchiveLegacy()
    {
        if (!File.Exists(_legacyPath))
        {
            return;
        }

        try
        {
            if (File.Exists(_migratedLegacyPath))
            {
                File.Delete(_legacyPath);
            }
            else
            {
                File.Move(_legacyPath, _migratedLegacyPath);
            }
        }
        catch (IOException)
        {
            // Both OPML stores are already durable. Keeping the source JSON is safe:
            // the next load repeats the exact merge and retries the archive operation.
        }
        catch (UnauthorizedAccessException)
        {
            // See the IOException case above.
        }
    }

    private sealed record StoredSubscription(string Id, string Title, string Url, string Kind);
}
