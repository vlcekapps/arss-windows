using System.Collections.ObjectModel;
using System.Text.Json;
using ARSS.Core.Feeds;
using ARSS.Core.Guide;

namespace ARSS.Core.Infrastructure;

public sealed class ContractCatalog
{
    private readonly IReadOnlyDictionary<string, GuideStation> _byId;
    private readonly IReadOnlyDictionary<string, GuideSource> _guideSourcesById;
    private readonly IReadOnlyDictionary<string, string> _legacyIds;

    private ContractCatalog(
        string version,
        IReadOnlyList<GuideStation> stations,
        IReadOnlyList<GuideSource> guideSources,
        IReadOnlyDictionary<string, IReadOnlyList<FeedSubscription>> defaultFeeds,
        IReadOnlyDictionary<string, string> legacyIds)
    {
        Version = version;
        Stations = stations;
        GuideSources = guideSources;
        DefaultFeeds = defaultFeeds;
        _byId = new ReadOnlyDictionary<string, GuideStation>(
            stations.ToDictionary(station => station.Id, StringComparer.Ordinal));
        _guideSourcesById = new ReadOnlyDictionary<string, GuideSource>(
            guideSources.ToDictionary(source => source.Id, StringComparer.Ordinal));
        _legacyIds = legacyIds;
    }

    public string Version { get; }

    public IReadOnlyList<GuideStation> Stations { get; }

    public IReadOnlyList<GuideSource> GuideSources { get; }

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
        var guideSources = ReadGuideSources(Path.Combine(root, "catalogs", "guide_sources.json"), root);
        var feeds = ReadDefaultFeeds(Path.Combine(root, "catalogs", "default_feeds.json"));
        return new ContractCatalog(version, stations, guideSources, feeds, legacy);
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

    public GuideSource? FindGuideSource(string id) =>
        _guideSourcesById.GetValueOrDefault(id);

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

    private static IReadOnlyList<GuideSource> ReadGuideSources(string path, string root)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var catalog = document.RootElement;
        RequireExactProperties(catalog, "$schema", "schemaVersion", "sources");
        ValidateSchemaReference(catalog, path, root);
        if (RequiredTrimmedText(catalog, "schemaVersion") != "1.0.0")
        {
            throw new InvalidDataException("Unexpected guide source schemaVersion.");
        }

        var sourcesElement = catalog.GetProperty("sources");
        if (sourcesElement.ValueKind != JsonValueKind.Array || sourcesElement.GetArrayLength() == 0)
        {
            throw new InvalidDataException("Guide sources must not be empty.");
        }

        var result = new List<GuideSource>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var roles = new HashSet<(GuideMedium Medium, GuideSourceRole Role)>();
        foreach (var value in sourcesElement.EnumerateArray())
        {
            RequireExactProperties(value, "id", "medium", "role", "baseUrl", "format", "priority", "enabled");
            var id = RequiredTrimmedText(value, "id");
            if (!IsGuideSourceId(id) || !ids.Add(id))
            {
                throw new InvalidDataException($"Invalid or duplicate guide source ID: {id}");
            }

            var medium = RequiredTrimmedText(value, "medium") switch
            {
                "television" => GuideMedium.Television,
                "radio" => GuideMedium.Radio,
                _ => throw new InvalidDataException($"Invalid guide source medium: {id}"),
            };
            var role = RequiredTrimmedText(value, "role") switch
            {
                "discovery" => GuideSourceRole.Discovery,
                "schedule" => GuideSourceRole.Schedule,
                _ => throw new InvalidDataException($"Invalid guide source role: {id}"),
            };
            var format = RequiredTrimmedText(value, "format") switch
            {
                "json" => GuideSourceFormat.Json,
                "xml" => GuideSourceFormat.Xml,
                "html" => GuideSourceFormat.Html,
                _ => throw new InvalidDataException($"Invalid guide source format: {id}"),
            };
            var baseUrlText = RequiredTrimmedText(value, "baseUrl");
            if (!Uri.TryCreate(baseUrlText, UriKind.Absolute, out var baseUrl) ||
                !string.Equals(baseUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrEmpty(baseUrl.Host) ||
                baseUrl.UserInfo.Length > 0)
            {
                throw new InvalidDataException($"Guide source baseUrl must be an absolute HTTPS URL without credentials: {id}");
            }

            var priorityElement = value.GetProperty("priority");
            if (priorityElement.ValueKind != JsonValueKind.Number ||
                !priorityElement.TryGetInt32(out var priority) ||
                priority is < 0 or > 100)
            {
                throw new InvalidDataException($"Invalid guide source priority: {id}");
            }

            var enabledElement = value.GetProperty("enabled");
            if (enabledElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new InvalidDataException($"Invalid enabled value for guide source: {id}");
            }

            result.Add(new GuideSource(id, medium, role, baseUrl, format, priority, enabledElement.GetBoolean()));
            roles.Add((medium, role));
        }

        var requiredRoles = new HashSet<(GuideMedium Medium, GuideSourceRole Role)>
        {
            (GuideMedium.Television, GuideSourceRole.Discovery),
            (GuideMedium.Television, GuideSourceRole.Schedule),
            (GuideMedium.Radio, GuideSourceRole.Discovery),
            (GuideMedium.Radio, GuideSourceRole.Schedule),
        };
        if (!roles.SetEquals(requiredRoles))
        {
            throw new InvalidDataException("Each guide medium requires discovery and schedule sources.");
        }

        return result;
    }

    private static void ValidateSchemaReference(JsonElement catalog, string path, string root)
    {
        var schemaReference = RequiredTrimmedText(catalog, "$schema");
        var rootPath = Path.GetFullPath(root);
        var schemaPath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, schemaReference));
        var relativePath = Path.GetRelativePath(rootPath, schemaPath);
        if (Path.IsPathRooted(relativePath) ||
            relativePath.Equals("..", StringComparison.Ordinal) ||
            relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
            !File.Exists(schemaPath))
        {
            throw new InvalidDataException($"Invalid or missing guide source schema reference: {schemaReference}");
        }
    }

    private static bool IsGuideSourceId(string value)
    {
        var previousWasSeparator = true;
        foreach (var character in value)
        {
            if (character is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                previousWasSeparator = false;
                continue;
            }

            if (character is not ('.' or '-') || previousWasSeparator)
            {
                return false;
            }

            previousWasSeparator = true;
        }

        return value.Length > 0 && !previousWasSeparator;
    }

    private static void RequireExactProperties(JsonElement value, params string[] expected)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Guide source catalog entries must be objects.");
        }

        var expectedNames = new HashSet<string>(expected, StringComparer.Ordinal);
        var actualNames = value.EnumerateObject().Select(property => property.Name).ToArray();
        if (actualNames.Length != expectedNames.Count || !expectedNames.SetEquals(actualNames))
        {
            throw new InvalidDataException("Unexpected fields in the guide source catalog.");
        }
    }

    private static string RequiredTrimmedText(JsonElement value, string name)
    {
        var property = value.GetProperty(name);
        if (property.ValueKind != JsonValueKind.String ||
            property.GetString() is not { Length: > 0 } text ||
            text != text.Trim())
        {
            throw new InvalidDataException($"Required contract field is missing, blank, or untrimmed: {name}");
        }

        return text;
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
