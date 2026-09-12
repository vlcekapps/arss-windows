using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using ARSS.Core.Guide;
using ARSS.Core.Infrastructure;

namespace ARSS.Core.Storage;

public sealed record AppSettings(
    string Language = "system",
    string GuideMedium = "television",
    string TelevisionStationId = "tv.ct1",
    string RadioStationId = "radio.radiozurnal",
    bool DefaultFeedsInitialized = false,
    int RssCheckIntervalMinutes = 0,
    int PodcastCheckIntervalMinutes = 0,
    bool BackgroundChecksEnabled = false,
    bool ShowArticleDates = true,
    bool ShowEpisodeDates = true,
    bool FilterBeforeList = true,
    string? DefaultRssFeedUrl = null,
    double PodcastPlaybackRate = 1.0,
    string RssNotificationSound = "system",
    string PodcastNotificationSound = "system",
    int RssVoiceCheckIntervalMinutes = 0,
    int PodcastVoiceCheckIntervalMinutes = 0,
    bool VoiceBackgroundChecksEnabled = false,
    string RssVoiceGeneration = "",
    string PodcastVoiceGeneration = "",
    string RssAggregateSort = "date",
    string PodcastAggregateSort = "date")
{
    public const int CheckManually = 0;

    public static IReadOnlyList<int> SupportedCheckIntervalMinutes { get; } =
        Array.AsReadOnly<int>([CheckManually, 1, 5, 10, 15, 30, 45, 60, 180, 360, 720]);

    public static int NormalizeCheckInterval(int intervalMinutes) =>
        SupportedCheckIntervalMinutes.Contains(intervalMinutes) ? intervalMinutes : CheckManually;

    public static IReadOnlyList<string> NotificationSounds { get; } =
        Array.AsReadOnly<string>(["system", "silent", "im", "mail", "reminder", "sms"]);

    public static string NormalizeSound(string? sound) =>
        sound is not null && NotificationSounds.Contains(sound) ? sound : "system";

    public static string NormalizeLanguage(string? language) => language is "cs" or "en" ? language : "system";

    public static string NormalizeVoiceGeneration(string? generation) =>
        Guid.TryParse(generation, out var parsed) && parsed != Guid.Empty ? parsed.ToString("N") : string.Empty;

    public AppSettings NormalizeCheckIntervals() => this with
    {
        RssCheckIntervalMinutes = NormalizeCheckInterval(RssCheckIntervalMinutes),
        PodcastCheckIntervalMinutes = NormalizeCheckInterval(PodcastCheckIntervalMinutes),
        RssVoiceCheckIntervalMinutes = NormalizeCheckInterval(RssVoiceCheckIntervalMinutes),
        PodcastVoiceCheckIntervalMinutes = NormalizeCheckInterval(PodcastVoiceCheckIntervalMinutes),
        RssVoiceGeneration = NormalizeVoiceGeneration(RssVoiceGeneration),
        PodcastVoiceGeneration = NormalizeVoiceGeneration(PodcastVoiceGeneration),
        Language = NormalizeLanguage(Language),
        TelevisionStationId = string.IsNullOrWhiteSpace(TelevisionStationId) ? "tv.ct1" : TelevisionStationId,
        RadioStationId = string.IsNullOrWhiteSpace(RadioStationId) ? "radio.radiozurnal" : RadioStationId,
        GuideMedium = GuideMedium == "radio" ? "radio" : "television",
        PodcastPlaybackRate = double.IsFinite(PodcastPlaybackRate) ? Math.Clamp(PodcastPlaybackRate, 0.5, 2.0) : 1.0,
        RssNotificationSound = NormalizeSound(RssNotificationSound),
        PodcastNotificationSound = NormalizeSound(PodcastNotificationSound),
        RssAggregateSort = Feeds.AggregateFeeds.NormalizeSort(RssAggregateSort),
        PodcastAggregateSort = Feeds.AggregateFeeds.NormalizeSort(PodcastAggregateSort),
        DefaultRssFeedUrl = Uri.TryCreate(DefaultRssFeedUrl, UriKind.Absolute, out var uri) &&
            uri.Scheme is "http" or "https" && string.IsNullOrEmpty(uri.UserInfo) ? uri.AbsoluteUri : null,
    };
}

public sealed class AppSettingsStore
{
    private static readonly ConcurrentDictionary<string, object> PathGates =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly object _gate;
    private readonly string _path;

    public AppSettingsStore(string directory)
    {
        Directory.CreateDirectory(directory);
        _path = Path.GetFullPath(Path.Combine(directory, "settings.json"));
        _gate = PathGates.GetOrAdd(_path, static _ => new object());
    }

    public AppSettings Load()
    {
        lock (_gate)
        {
            return LoadLocked();
        }
    }

    public AppSettings LoadAndMigrate(ContractCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        lock (_gate)
        {
            var settings = LoadLocked();
            var televisionId = CanonicalStationId(settings.TelevisionStationId, GuideMedium.Television, catalog);
            var radioId = CanonicalStationId(settings.RadioStationId, GuideMedium.Radio, catalog);
            if (televisionId == settings.TelevisionStationId && radioId == settings.RadioStationId)
            {
                return settings;
            }

            var migrated = settings with
            {
                TelevisionStationId = televisionId,
                RadioStationId = radioId,
            };
            return SaveLocked(migrated, settings);
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            SaveLocked(settings);
        }
    }

    public AppSettings Update(Func<AppSettings, AppSettings> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        lock (_gate)
        {
            var previous = LoadLocked();
            var updated = update(previous)
                ?? throw new InvalidOperationException("The settings update returned null.");
            return SaveLocked(updated, previous);
        }
    }

    private AppSettings LoadLocked()
    {
        if (!File.Exists(_path))
        {
            return new AppSettings();
        }

        try
        {
            var document = JsonNode.Parse(File.ReadAllText(_path)) as JsonObject;
            if (document is null)
            {
                return new AppSettings();
            }

            SanitizeCheckInterval(document, nameof(AppSettings.RssCheckIntervalMinutes));
            SanitizeCheckInterval(document, nameof(AppSettings.PodcastCheckIntervalMinutes));
            SanitizeCheckInterval(document, nameof(AppSettings.RssVoiceCheckIntervalMinutes));
            SanitizeCheckInterval(document, nameof(AppSettings.PodcastVoiceCheckIntervalMinutes));
            // One damaged preference must not reset subscriptions initialization or
            // otherwise valid preferences. Deserialize each field independently.
            var defaults = JsonSerializer.SerializeToNode(new AppSettings())!.AsObject();
            foreach (var property in typeof(AppSettings).GetProperties().Where(property => property.CanWrite))
            {
                if (!document.TryGetPropertyValue(property.Name, out var node)) continue;
                try
                {
                    if (node is null && property.PropertyType.IsValueType)
                        throw new JsonException();
                    if (node is not null) _ = node.Deserialize(property.PropertyType);
                }
                catch (Exception error) when (error is JsonException or FormatException or OverflowException)
                {
                    document[property.Name] = defaults[property.Name]?.DeepClone();
                }
            }
            return (document.Deserialize<AppSettings>() ?? new AppSettings()).NormalizeCheckIntervals();
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
    }

    private AppSettings SaveLocked(AppSettings settings, AppSettings? previous = null)
    {
        previous ??= LoadLocked();
        var normalized = settings.NormalizeCheckIntervals();
        // Each enable starts a fresh baseline. A normal preference or interval
        // change must not replay the feed or discard this session's checkpoint.
        normalized = normalized with
        {
            RssVoiceGeneration = NextVoiceGeneration(previous.RssVoiceCheckIntervalMinutes,
                previous.RssVoiceGeneration, normalized.RssVoiceCheckIntervalMinutes),
            PodcastVoiceGeneration = NextVoiceGeneration(previous.PodcastVoiceCheckIntervalMinutes,
                previous.PodcastVoiceGeneration, normalized.PodcastVoiceCheckIntervalMinutes),
        };
        var temporary = _path + $".tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(normalized, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, _path, overwrite: true);
            return normalized;
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static string NextVoiceGeneration(int previousInterval, string previousGeneration, int interval) =>
        interval == AppSettings.CheckManually ? string.Empty :
        previousInterval != AppSettings.CheckManually &&
        AppSettings.NormalizeVoiceGeneration(previousGeneration) is { Length: > 0 } existing
            ? existing : Guid.NewGuid().ToString("N");

    private static string CanonicalStationId(string value, GuideMedium medium, ContractCatalog catalog) =>
        catalog.Find(value) is { Medium: var foundMedium } station && foundMedium == medium
            ? station.Id
            : value;

    private static void SanitizeCheckInterval(JsonObject document, string propertyName)
    {
        var interval = document[propertyName] is JsonValue value && value.TryGetValue<int>(out var parsed)
            ? parsed
            : AppSettings.CheckManually;
        document[propertyName] = AppSettings.NormalizeCheckInterval(interval);
    }
}
