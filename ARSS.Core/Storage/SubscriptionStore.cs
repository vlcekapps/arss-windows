using System.Text.Json;
using ARSS.Core.Feeds;

namespace ARSS.Core.Storage;

public sealed class SubscriptionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SubscriptionStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "subscriptions.json");
    }

    public async Task<IReadOnlyList<FeedSubscription>> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_path))
            {
                return Array.Empty<FeedSubscription>();
            }

            await using var stream = new FileStream(
                _path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var values = await JsonSerializer.DeserializeAsync<List<StoredSubscription>>(
                stream,
                JsonOptions,
                cancellationToken).ConfigureAwait(false) ?? [];
            return values.Select(ToModel).ToArray();
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Saved subscriptions are damaged.", error);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(
        IEnumerable<FeedSubscription> subscriptions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        var values = subscriptions.Select(FromModel).ToArray();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var temporary = _path + $".tmp-{Environment.ProcessId}-{Guid.NewGuid():N}";
        try
        {
            await using (var stream = new FileStream(
                             temporary,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             4096,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, values, JsonOptions, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            _gate.Release();
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static FeedSubscription ToModel(StoredSubscription value)
    {
        if (!Guid.TryParse(value.Id, out var id) ||
            string.IsNullOrWhiteSpace(value.Title) ||
            !Uri.TryCreate(value.Url, UriKind.Absolute, out var url) ||
            (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps) ||
            !Enum.TryParse<SubscriptionKind>(value.Kind, ignoreCase: true, out var kind))
        {
            throw new InvalidDataException("A saved subscription is invalid.");
        }

        return new FeedSubscription(id, value.Title.Trim(), url, kind);
    }

    private static StoredSubscription FromModel(FeedSubscription value) => new(
        value.Id.ToString("D"),
        value.Title,
        value.Url.AbsoluteUri,
        value.Kind.ToString());

    private sealed record StoredSubscription(string Id, string Title, string Url, string Kind);
}
