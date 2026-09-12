using System.Security.Cryptography;
using System.Text.Json;

namespace ARSS.Core.Monitoring;

/// <summary>
/// Durable receipts for completed speech before the batch checkpoint is acknowledged.
/// The caller holds the voice monitoring transaction lease for the entire batch.
/// Only hashes are persisted; this file never contains feed addresses or spoken titles.
/// </summary>
public sealed class VoiceDeliveryJournal
{
    public const int MaximumReceipts = 65_536;
    private const long MaximumFileBytes = MaximumReceipts * 70L + 2;
    private readonly string _directory;
    private readonly string _path;
    private HashSet<string> _receipts;

    public VoiceDeliveryJournal(string directory)
    {
        _directory = Path.GetFullPath(directory);
        _path = Path.Combine(_directory, "receipts.json");
        _receipts = Load();
    }

    public void RetainPending(IEnumerable<NewFeedItem> pending)
    {
        ArgumentNullException.ThrowIfNull(pending);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in pending)
        {
            keys.Add(Key(item));
            if (keys.Count > MaximumReceipts)
                throw new InvalidDataException("The pending voice batch exceeds the receipt limit.");
        }
        var retained = new HashSet<string>(_receipts, StringComparer.Ordinal);
        retained.IntersectWith(keys);
        if (!_receipts.SetEquals(retained)) Save(retained);
    }

    public bool Contains(NewFeedItem item) => _receipts.Contains(Key(item));

    /// <summary>Call only after the speech engine has confirmed successful completion.</summary>
    public void Record(NewFeedItem item)
    {
        var key = Key(item);
        if (_receipts.Contains(key)) return;
        if (_receipts.Count >= MaximumReceipts)
            throw new InvalidDataException("The voice receipt limit has been reached.");
        var updated = new HashSet<string>(_receipts, StringComparer.Ordinal) { key };
        Save(updated);
    }

    /// <summary>Call only after the whole pending checkpoint was successfully acknowledged.</summary>
    public void Clear()
    {
        if (_receipts.Count > 0) Save(new HashSet<string>(StringComparer.Ordinal));
    }

    /// <summary>
    /// Forget only successfully checkpointed items when another feed failed to
    /// load. Receipts for that unavailable feed must survive until its retry.
    /// </summary>
    public void AcknowledgeDelivered(IEnumerable<NewFeedItem> delivered)
    {
        ArgumentNullException.ThrowIfNull(delivered);
        var remaining = new HashSet<string>(_receipts, StringComparer.Ordinal);
        foreach (var item in delivered) remaining.Remove(Key(item));
        if (!_receipts.SetEquals(remaining)) Save(remaining);
    }

    private HashSet<string> Load()
    {
        if (!File.Exists(_path)) return new HashSet<string>(StringComparer.Ordinal);
        using var stream = File.OpenRead(_path);
        if (stream.Length > MaximumFileBytes)
            throw new InvalidDataException("The voice receipt file exceeds its size limit.");
        try
        {
            var values = JsonSerializer.Deserialize<string[]>(stream);
            if (values is null || values.Length > MaximumReceipts || values.Any(value =>
                value is null || value.Length != 64 || value.Any(character => !char.IsAsciiHexDigit(character))))
                throw new InvalidDataException("The voice receipt file is invalid.");
            return values.Select(value => value.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
        }
        catch (JsonException error)
        {
            // Do not silently forget completed speech and repeat it after corruption.
            throw new InvalidDataException("The voice receipt file is invalid.", error);
        }
    }

    private void Save(HashSet<string> updated)
    {
        Directory.CreateDirectory(_directory);
        var temporary = _path + $".tmp-{Guid.NewGuid():N}";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, updated.Order(StringComparer.Ordinal).ToArray());
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, _path, overwrite: true);
            _receipts = updated;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static string Key(NewFeedItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new[]
        {
            BackgroundTaskPolicy.KindArgument(item.Kind), item.Subscription.Url.AbsoluteUri, item.StableId,
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
}
