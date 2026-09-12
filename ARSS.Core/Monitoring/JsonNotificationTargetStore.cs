using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace ARSS.Core.Monitoring;

public static class OpaqueNotificationToken
{
    public const int RandomByteCount = 32;
    public const int EncodedLength = 43;

    internal static string Create()
    {
        Span<byte> bytes = stackalloc byte[RandomByteCount];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static bool IsValid(string? value) =>
        value is { Length: EncodedLength } &&
        value.All(character =>
            character is >= 'A' and <= 'Z' or
                >= 'a' and <= 'z' or
                >= '0' and <= '9' or '-' or '_');
}

/// <summary>
/// Bounded, expiring local lookup from cryptographically random activation tokens
/// to validated feed destinations. The JSON file never leaves application data.
/// </summary>
public sealed class JsonNotificationTargetStore : INotificationTargetStore
{
    public const string FileName = "notification-targets.json";
    public const string LockFileName = ".notification-targets.lock";
    public const int MaximumFileBytes = 4 * 1024 * 1024;
    public const int MaximumEntries = 256;

    public static readonly TimeSpan DefaultTokenLifetime = TimeSpan.FromDays(7);
    public static readonly TimeSpan MaximumTokenLifetime = TimeSpan.FromDays(30);

    private const int DocumentVersion = 1;
    private const int LockAttempts = 80;
    private static readonly TimeSpan LockRetryDelay = TimeSpan.FromMilliseconds(25);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PathGates =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        MaxDepth = 16,
    };

    private readonly string _directory;
    private readonly string _lockPath;
    private readonly SemaphoreSlim _gate;
    private readonly TimeSpan _tokenLifetime;
    private readonly TimeProvider _timeProvider;
    private readonly int _entryLimit;

    public JsonNotificationTargetStore(
        string dataDirectory,
        TimeSpan? tokenLifetime = null,
        TimeProvider? timeProvider = null,
        int entryLimit = MaximumEntries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        var lifetime = tokenLifetime ?? DefaultTokenLifetime;
        if (lifetime <= TimeSpan.Zero || lifetime > MaximumTokenLifetime)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tokenLifetime),
                $"Token lifetime must be greater than zero and no more than {MaximumTokenLifetime.TotalDays} days.");
        }
        if (entryLimit is < 1 or > MaximumEntries)
        {
            throw new ArgumentOutOfRangeException(nameof(entryLimit));
        }

        _directory = Path.GetFullPath(dataDirectory);
        FilePath = Path.Combine(_directory, FileName);
        _lockPath = Path.Combine(_directory, LockFileName);
        _gate = PathGates.GetOrAdd(FilePath, _ => new SemaphoreSlim(1, 1));
        _tokenLifetime = lifetime;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _entryLimit = entryLimit;
    }

    public string FilePath { get; }

    public async Task<string> StoreAsync(
        NotificationTarget target,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        cancellationToken.ThrowIfCancellationRequested();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var fileLock = await AcquireFileLockAsync(cancellationToken)
                .ConfigureAwait(false);
            var now = _timeProvider.GetUtcNow();
            var entries = await ReadEntriesAsync(now, cancellationToken).ConfigureAwait(false);
            while (entries.Count >= _entryLimit)
            {
                var oldest = entries
                    .OrderBy(value => value.Value.CreatedAt)
                    .ThenBy(value => value.Key, StringComparer.Ordinal)
                    .First();
                entries.Remove(oldest.Key);
            }

            string token;
            do
            {
                token = OpaqueNotificationToken.Create();
            }
            while (entries.ContainsKey(token));

            entries[token] = new TargetEntry(target, now, now + _tokenLifetime);
            await WriteEntriesAsync(entries, cancellationToken).ConfigureAwait(false);
            return token;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<NotificationTarget?> ResolveAsync(
        string opaqueToken,
        CancellationToken cancellationToken = default)
    {
        if (!OpaqueNotificationToken.IsValid(opaqueToken))
        {
            return null;
        }
        cancellationToken.ThrowIfCancellationRequested();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(FilePath))
            {
                return null;
            }

            try
            {
                await using var fileLock = await AcquireFileLockAsync(cancellationToken)
                    .ConfigureAwait(false);
                var entries = await ReadEntriesAsync(
                    _timeProvider.GetUtcNow(),
                    cancellationToken).ConfigureAwait(false);
                return entries.TryGetValue(opaqueToken, out var entry)
                    ? entry.Target
                    : null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error) when (
                error is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<FileStream> AcquireFileLockAsync(
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_directory);
        for (var attempt = 0; attempt < LockAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(
                    _lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.Asynchronous);
            }
            catch (IOException) when (attempt + 1 < LockAttempts)
            {
                await Task.Delay(LockRetryDelay, cancellationToken).ConfigureAwait(false);
            }
        }

        throw new IOException("The notification target store is busy.");
    }

    private async Task<Dictionary<string, TargetEntry>> ReadEntriesAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        try
        {
            var info = new FileInfo(FilePath);
            if (!info.Exists || info.Length is <= 0 or > MaximumFileBytes)
            {
                return EmptyEntries();
            }

            await using var stream = new FileStream(
                FilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var output = new MemoryStream();
            var buffer = new byte[64 * 1024];
            while (true)
            {
                var remaining = MaximumFileBytes + 1L - output.Length;
                var read = await stream.ReadAsync(
                    buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)),
                    cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                output.Write(buffer, 0, read);
                if (output.Length > MaximumFileBytes)
                {
                    return EmptyEntries();
                }
            }

            var document = JsonSerializer.Deserialize<TargetDocument>(
                output.ToArray(),
                SerializerOptions);
            if (document?.Version != DocumentVersion ||
                document.Entries is null ||
                document.Entries.Count > _entryLimit)
            {
                return EmptyEntries();
            }

            var result = EmptyEntries();
            foreach (var (token, stored) in document.Entries)
            {
                if (OpaqueNotificationToken.IsValid(token) &&
                    TryRestore(stored, now, out var entry))
                {
                    result[token] = entry;
                }
            }

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (
            error is IOException or
                UnauthorizedAccessException or
                JsonException or
                NotSupportedException)
        {
            // Notification routing is transient. A damaged or unreadable file must
            // resolve to no target, never to an unvalidated destination.
            return EmptyEntries();
        }
    }

    private async Task WriteEntriesAsync(
        IReadOnlyDictionary<string, TargetEntry> entries,
        CancellationToken cancellationToken)
    {
        var stored = entries
            .OrderBy(value => value.Key, StringComparer.Ordinal)
            .ToDictionary(
                value => value.Key,
                value => Store(value.Value),
                StringComparer.Ordinal);
        var payload = JsonSerializer.SerializeToUtf8Bytes(
            new TargetDocument(DocumentVersion, stored),
            SerializerOptions);
        if (payload.Length > MaximumFileBytes)
        {
            throw new InvalidDataException(
                "Notification targets exceed the persistent byte limit.");
        }

        var temporary = Path.Combine(
            _directory,
            $".{FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(FilePath))
            {
                File.Replace(
                    temporary,
                    FilePath,
                    destinationBackupFileName: null,
                    ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temporary, FilePath);
            }
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private static StoredTarget Store(TargetEntry entry) => new(
        KindText(entry.Target.Kind),
        entry.Target.Kind is NotificationTargetKind.Rss or NotificationTargetKind.Podcast
            ? entry.Target.ItemUrl!.AbsoluteUri
            : null,
        entry.Target.SubscriptionId?.ToString("D"),
        entry.Target.MediaUrl?.AbsoluteUri,
        entry.CreatedAt.ToUnixTimeMilliseconds(),
        entry.ExpiresAt.ToUnixTimeMilliseconds());

    private static string KindText(NotificationTargetKind kind) => kind switch
    {
        NotificationTargetKind.Rss => "rss",
        NotificationTargetKind.Podcast => "podcast",
        NotificationTargetKind.RssOverview => "rss-overview",
        NotificationTargetKind.PodcastOverview => "podcast-overview",
        _ => throw new InvalidDataException("Notification target kind is invalid."),
    };

    private static bool TryRestore(
        StoredTarget? stored,
        DateTimeOffset now,
        out TargetEntry entry)
    {
        entry = null!;
        if (stored is null ||
            stored.CreatedAtUnixMilliseconds < 0 ||
            stored.ExpiresAtUnixMilliseconds <= stored.CreatedAtUnixMilliseconds)
        {
            return false;
        }

        try
        {
            var created = DateTimeOffset.FromUnixTimeMilliseconds(
                stored.CreatedAtUnixMilliseconds);
            var expires = DateTimeOffset.FromUnixTimeMilliseconds(
                stored.ExpiresAtUnixMilliseconds);
            if (expires <= now ||
                expires - created > MaximumTokenLifetime ||
                !NotificationTarget.TryRestore(
                    stored.Kind,
                    stored.ItemUrl,
                    stored.SubscriptionId,
                    stored.MediaUrl,
                    out var target))
            {
                return false;
            }

            entry = new TargetEntry(target, created, expires);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static Dictionary<string, TargetEntry> EmptyEntries() =>
        new(StringComparer.Ordinal);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed record TargetEntry(
        NotificationTarget Target,
        DateTimeOffset CreatedAt,
        DateTimeOffset ExpiresAt);

    private sealed record TargetDocument(
        int Version,
        Dictionary<string, StoredTarget>? Entries);

    private sealed record StoredTarget(
        string? Kind,
        string? ItemUrl,
        string? SubscriptionId,
        string? MediaUrl,
        long CreatedAtUnixMilliseconds,
        long ExpiresAtUnixMilliseconds);
}
