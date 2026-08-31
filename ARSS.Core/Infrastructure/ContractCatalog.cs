using System.Collections.ObjectModel;
using System.Text.Json;
using ARSS.Core.Feeds;
using ARSS.Core.Guide;

namespace ARSS.Core.Infrastructure;

public sealed class ContractCatalog
{
    private readonly IReadOnlyDictionary<string, GuideStation> _byId;
    private readonly IReadOnlyDictionary<string, string> _legacyIds;

    private ContractCatalog(
        string version,
        IReadOnlyList<GuideStation> stations,
        IReadOnlyDictionary<string, IReadOnlyList<FeedSubscription>> defaultFeeds,
        IReadOnlyDictionary<string, string> legacyIds)
    {
        Version = version;
        Stations = stations;
        DefaultFeeds = defaultFeeds;
        _byId = new ReadOnlyDictionary<string, GuideStation>(
            stations.ToDictionary(station => station.Id, StringComparer.Ordinal));
        _legacyIds = legacyIds;
    }

    public string Version { get; }

    public IReadOnlyList<GuideStation> Stations { get; }

    public IReadOnlyDictionary<string, IReadOnlyList<FeedSubscription>> DefaultFeeds { get; }

    public static ContractCatalog Load(string? root = null, bool verifyIntegrity = true)
    {
        root ??= ContractIntegrity.DefaultRoot;
        ContractLock? contractLock = null;
        if (verifyIntegrity)
        {
            contractLock = ContractIntegrity.VerifyPinnedSnapshot(root);
        }

        var version = ReadVersion(Path.Combine(root, "version.json"));
        if (contractLock is not null && version != contractLock.ContractVersion)
        {
            throw new InvalidDataException("The ARSS Contract catalog version does not match its lock.");
        }

        var stations = ReadStations(Path.Combine(root, "catalogs", "guide_stations.json"), out var legacy);
        var feeds = ReadDefaultFeeds(Path.Combine(root, "catalogs", "default_feeds.json"));
        return new ContractCatalog(version, stations, feeds, legacy);
    }

    public IReadOnlyList<GuideStation> ForMedium(GuideMedium medium) =>
        Stations.Where(station => station.Medium == medium).OrderBy(station => station.SortOrder).ToArray();

    public GuideStation? Find(string idOrLegacyId)
    {
        if (_byId.TryGetValue(idOrLegacyId, out var station))
        {
            return station;
        }

        return _legacyIds.TryGetValue(idOrLegacyId, out var stableId) &&
               _byId.TryGetValue(stableId, out station)
            ? station
            : null;
    }

    private static string ReadVersion(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        return document.RootElement.GetProperty("contractVersion").GetString()
            ?? throw new InvalidDataException("Contract version is missing.");
    }

    private static IReadOnlyList<GuideStation> ReadStations(
        string path,
        out IReadOnlyDictionary<string, string> legacyIds)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var result = new List<GuideStation>();
        var legacy = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var value in document.RootElement.GetProperty("stations").EnumerateArray())
        {
            var id = RequiredText(value, "id");
            var medium = RequiredText(value, "medium") switch
            {
                "television" => GuideMedium.Television,
                "radio" => GuideMedium.Radio,
                _ => throw new InvalidDataException($"Unknown guide medium for {id}."),
            };
            var providers = new Dictionary<string, GuideProvider>(StringComparer.Ordinal);
            foreach (var property in value.GetProperty("providers").EnumerateObject())
            {
                var provider = property.Value;
                providers.Add(property.Name, new GuideProvider(
                    OptionalText(provider, "id"),
                    OptionalText(provider, "name"),
                    OptionalText(provider, "channel"),
                    OptionalText(provider, "slug")));
            }

            var station = new GuideStation(
                id,
                medium,
                RequiredText(value, "displayName"),
                value.GetProperty("sortOrder").GetInt32(),
                RequiredText(value, "family"),
                value.GetProperty("aliases").EnumerateArray().Select(alias => alias.GetString() ?? string.Empty).ToArray(),
                new ReadOnlyDictionary<string, GuideProvider>(providers));
            result.Add(station);

            AddLegacy(providers, "centrum", "centrum", item => item.Id, station.Id, legacy);
            AddLegacy(providers, "rozhlas", "rozhlas", item => item.Id, station.Id, legacy);
            AddLegacy(providers, "sms", "sms", item => item.Name, station.Id, legacy);
        }

        legacyIds = new ReadOnlyDictionary<string, string>(legacy);
        return result;
    }

    private static void AddLegacy(
        IReadOnlyDictionary<string, GuideProvider> providers,
        string providerName,
        string prefix,
        Func<GuideProvider, string?> selector,
        string stableId,
        IDictionary<string, string> legacy)
    {
        if (!providers.TryGetValue(providerName, out var provider) || selector(provider) is not { Length: > 0 } value)
        {
            return;
        }

        var key = $"{prefix}:{value}";
        if (!legacy.TryAdd(key, stableId))
        {
            throw new InvalidDataException($"Legacy guide ID collision: {key}");
        }
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<FeedSubscription>> ReadDefaultFeeds(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var result = new Dictionary<string, IReadOnlyList<FeedSubscription>>(StringComparer.OrdinalIgnoreCase);
        foreach (var locale in document.RootElement.GetProperty("locales").EnumerateObject())
        {
            var feeds = locale.Value.EnumerateArray().Select(item => new FeedSubscription(
                DeterministicGuid(RequiredText(item, "id")),
                RequiredText(item, "title"),
                new Uri(RequiredText(item, "url"), UriKind.Absolute),
                SubscriptionKind.Rss)).ToArray();
            result.Add(locale.Name, feeds);
        }

        return new ReadOnlyDictionary<string, IReadOnlyList<FeedSubscription>>(result);
    }

    private static Guid DeterministicGuid(string value)
    {
        var hash = System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(value));
        return new Guid(hash);
    }

    private static string RequiredText(JsonElement value, string name) =>
        value.GetProperty(name).GetString() is { Length: > 0 } text
            ? text
            : throw new InvalidDataException($"Required contract field is blank: {name}");

    private static string? OptionalText(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) ? property.GetString() : null;
}
