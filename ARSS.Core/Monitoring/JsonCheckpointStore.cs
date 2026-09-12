using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace ARSS.Core.Monitoring;

public sealed class JsonCheckpointStore : ICheckpointStore
{
    public const string FileName = "checkpoints.json";
    public const string LockFileName = ".checkpoints.lock";
    public const int MaximumFileBytes = 2 * 1024 * 1024;
    public const int MaximumStoredIdentityCodePoints = 1024;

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

    public JsonCheckpointStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _directory = Path.GetFullPath(dataDirectory);
        FilePath = Path.Combine(_directory, FileName);
        _lockPath = Path.Combine(_directory, LockFileName);
        _gate = PathGates.GetOrAdd(FilePath, _ => new SemaphoreSlim(1, 1));
    }

    public string FilePath { get; }

    public async Task<CheckpointState?> LoadAsync(
        MonitorKind kind,
        Uri feedUrl,
        CancellationToken cancellationToken = default)
    {
        var key = CheckpointKeys.Create(kind, feedUrl);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var fileLock = await AcquireFileLockAsync(cancellationToken)
                .ConfigureAwait(false);
            var states = await ReadStatesAsync(cancellationToken).ConfigureAwait(false);
            return states.GetValueOrDefault(key);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CheckpointResult> RecordSuccessfulFetchAsync(
        MonitorKind kind,
        Uri feedUrl,
        IEnumerable<string> currentIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(currentIds);
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = currentIds.ToArray();
        EnsureBoundedIdentities(snapshot);
        var key = CheckpointKeys.Create(kind, feedUrl);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var fileLock = await AcquireFileLockAsync(cancellationToken)
                .ConfigureAwait(false);
            var states = await ReadStatesAsync(cancellationToken).ConfigureAwait(false);
            states.TryGetValue(key, out var previous);
            var decision = CheckpointPolicy.Evaluate(previous, snapshot);
            states[key] = decision.State;
            await WriteStatesAsync(states, cancellationToken).ConfigureAwait(false);
            return new CheckpointResult(previous is null, decision.NewIds);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CheckpointPreparation> PrepareSuccessfulFetchAsync(
        MonitorKind kind,
        Uri feedUrl,
        IEnumerable<string> currentIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(currentIds);
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = currentIds.ToArray();
        EnsureBoundedIdentities(snapshot);
        var key = CheckpointKeys.Create(kind, feedUrl);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var fileLock = await AcquireFileLockAsync(cancellationToken)
                .ConfigureAwait(false);
            var states = await ReadStatesAsync(cancellationToken).ConfigureAwait(false);
            states.TryGetValue(key, out var previous);
            var decision = CheckpointPolicy.Evaluate(previous, snapshot);
            if (previous is null || decision.NewIds.Count == 0)
            {
                states[key] = decision.State;
                await WriteStatesAsync(states, cancellationToken).ConfigureAwait(false);
                return new CheckpointPreparation(
                    previous is null,
                    decision.NewIds,
                    pendingCheckpoint: null);
            }

            return new CheckpointPreparation(
                isBaseline: false,
                decision.NewIds,
                new PendingCheckpointSnapshot(kind, feedUrl, previous, decision.State));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task AcknowledgeAsync(
        PendingCheckpointSnapshot pendingCheckpoint,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pendingCheckpoint);
        cancellationToken.ThrowIfCancellationRequested();
        EnsureBoundedIdentities(pendingCheckpoint.ExpectedState.Ids);
        EnsureBoundedIdentities(pendingCheckpoint.State.Ids);
        var key = CheckpointKeys.Create(
            pendingCheckpoint.Kind,
            pendingCheckpoint.FeedUrl);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var fileLock = await AcquireFileLockAsync(cancellationToken)
                .ConfigureAwait(false);
            var states = await ReadStatesAsync(cancellationToken).ConfigureAwait(false);
            states.TryGetValue(key, out var current);
            if (!CheckpointStates.Equivalent(current, pendingCheckpoint.ExpectedState))
            {
                return;
            }

            states[key] = pendingCheckpoint.State;
            await WriteStatesAsync(states, cancellationToken).ConfigureAwait(false);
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

        throw new IOException("The checkpoint store is busy.");
    }

    private async Task<Dictionary<string, CheckpointState>> ReadStatesAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            var info = new FileInfo(FilePath);
            if (!info.Exists || info.Length > MaximumFileBytes)
            {
                return new Dictionary<string, CheckpointState>(StringComparer.Ordinal);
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
                    return new Dictionary<string, CheckpointState>(StringComparer.Ordinal);
                }
            }

            var document = JsonSerializer.Deserialize<CheckpointDocument>(
                output.ToArray(),
                SerializerOptions);
            if (document?.Version != DocumentVersion || document.Feeds is null)
            {
                return new Dictionary<string, CheckpointState>(StringComparer.Ordinal);
            }

            var result = new Dictionary<string, CheckpointState>(StringComparer.Ordinal);
            foreach (var (key, stored) in document.Feeds)
            {
                if (IsCheckpointKey(key) && TryRestore(stored, out var state))
                {
                    result[key] = state;
                }
            }

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or JsonException)
        {
            // Checkpoints are transient notification state. Treating a damaged or
            // unreadable file as absent creates a silent baseline instead of a storm.
            return new Dictionary<string, CheckpointState>(StringComparer.Ordinal);
        }
    }

    private async Task WriteStatesAsync(
        IReadOnlyDictionary<string, CheckpointState> states,
        CancellationToken cancellationToken)
    {
        var stored = states
            .OrderBy(value => value.Key, StringComparer.Ordinal)
            .ToDictionary(
                value => value.Key,
                value => new StoredCheckpoint(
                    value.Value.Ids.ToArray(),
                    value.Value.Edge.ToString().ToLowerInvariant(),
                    value.Value.Complete),
                StringComparer.Ordinal);
        var payload = JsonSerializer.SerializeToUtf8Bytes(
            new CheckpointDocument(DocumentVersion, stored),
            SerializerOptions);
        if (payload.Length > MaximumFileBytes)
        {
            throw new InvalidDataException("Checkpoint file exceeds its byte limit.");
        }

        Directory.CreateDirectory(_directory);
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

    private static bool TryRestore(
        StoredCheckpoint? stored,
        out CheckpointState state)
    {
        state = null!;
        if (stored?.Ids is null ||
            stored.Ids.Length > CheckpointState.MaximumIdsPerFeed ||
            !Enum.TryParse<CheckpointEdge>(stored.Edge, ignoreCase: true, out var edge) ||
            !Enum.IsDefined(edge))
        {
            return false;
        }

        try
        {
            EnsureBoundedIdentities(stored.Ids);
            state = new CheckpointState(stored.Ids, edge, stored.Complete ?? true);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static void EnsureBoundedIdentities(IEnumerable<string> identities)
    {
        foreach (var identity in identities)
        {
            if (identity is null ||
                (!string.IsNullOrWhiteSpace(identity) &&
                 ExceedsCodePointLimit(identity, MaximumStoredIdentityCodePoints)))
            {
                throw new InvalidDataException("A checkpoint identity is invalid or too long.");
            }
        }
    }

    private static bool ExceedsCodePointLimit(string value, int maximum)
    {
        var count = 0;
        foreach (var _ in value.EnumerateRunes())
        {
            count++;
            if (count > maximum)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsCheckpointKey(string key)
    {
        var separator = key.IndexOf(':');
        if (separator < 0 || key.Length - separator - 1 != 64)
        {
            return false;
        }
        var family = key[..separator];
        if (family != "rss" && family != "podcast")
        {
            return false;
        }

        return key[(separator + 1)..].All(value =>
            value is >= '0' and <= '9' or >= 'a' and <= 'f');
    }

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

    private sealed record CheckpointDocument(
        int Version,
        Dictionary<string, StoredCheckpoint>? Feeds);

    private sealed record StoredCheckpoint(
        string[]? Ids,
        string? Edge,
        bool? Complete);
}
