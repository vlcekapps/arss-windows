using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.ExceptionServices;
using System.Text.Json;

namespace ARSS.Core.Directories;

public interface IPodcastDirectorySource
{
    Task<IReadOnlyList<DirectoryEntry>> SearchAsync(
        Uri url,
        CancellationToken cancellationToken = default);
}

public sealed class HttpPodcastDirectorySource : IPodcastDirectorySource, IDisposable
{
    public const int DefaultMaximumResponseBytes = 2 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly int _maximumResponseBytes;

    public HttpPodcastDirectorySource(
        HttpMessageHandler? handler = null,
        int maximumResponseBytes = DefaultMaximumResponseBytes)
    {
        if (maximumResponseBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumResponseBytes));
        }

        handler ??= new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
        };
        _http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(25),
        };
        _maximumResponseBytes = maximumResponseBytes;
    }

    public async Task<IReadOnlyList<DirectoryEntry>> SearchAsync(
        Uri url,
        CancellationToken cancellationToken = default)
    {
        RequireWebUrl(url);
        var current = url;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var redirect = 0; redirect <= 5; redirect++)
        {
            RequireWebUrl(current);
            if (!visited.Add(current.AbsoluteUri))
            {
                throw new HttpRequestException("Podcast directory redirect loop detected.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.ParseAdd("ARSS-Windows/1.7");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await _http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            if (IsRedirect(response.StatusCode))
            {
                if (redirect == 5 || response.Headers.Location is null)
                {
                    throw new HttpRequestException(
                        "Podcast directory redirect limit exceeded.",
                        null,
                        response.StatusCode);
                }

                var next = response.Headers.Location.IsAbsoluteUri
                    ? response.Headers.Location
                    : new Uri(current, response.Headers.Location);
                RequireWebUrl(next);
                if (current.Scheme == Uri.UriSchemeHttps &&
                    next.Scheme != Uri.UriSchemeHttps)
                {
                    throw new HttpRequestException(
                        "Podcast directory HTTPS downgrade redirect rejected.");
                }

                current = next;
                continue;
            }

            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long declaredLength &&
                declaredLength > _maximumResponseBytes)
            {
                throw new InvalidDataException(
                    "Podcast directory response exceeds the size limit.");
            }

            var payload = await ReadLimitedAsync(
                response.Content,
                _maximumResponseBytes,
                cancellationToken).ConfigureAwait(false);
            return ParseResponse(payload);
        }

        throw new HttpRequestException("Podcast directory redirect limit exceeded.");
    }

    public static IReadOnlyList<DirectoryEntry> ParseResponse(ReadOnlyMemory<byte> payload)
    {
        try
        {
            var jsonPayload = payload;
            if (jsonPayload.Length >= 3 &&
                jsonPayload.Span[0] == 0xEF &&
                jsonPayload.Span[1] == 0xBB &&
                jsonPayload.Span[2] == 0xBF)
            {
                jsonPayload = jsonPayload[3..];
            }

            using var document = JsonDocument.Parse(jsonPayload);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("Podcast directory response is invalid.");
            }

            var root = document.RootElement;
            JsonElement results;
            bool podcastIndex;
            if (root.TryGetProperty("results", out var appleResults) &&
                appleResults.ValueKind == JsonValueKind.Array)
            {
                results = appleResults;
                podcastIndex = false;
            }
            else if (root.TryGetProperty("feeds", out var podcastIndexResults) &&
                     podcastIndexResults.ValueKind == JsonValueKind.Array)
            {
                results = podcastIndexResults;
                podcastIndex = true;
            }
            else
            {
                return Array.Empty<DirectoryEntry>();
            }

            var entries = new List<DirectoryEntry>();
            var known = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in results.EnumerateArray().Take(200))
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var rawUrl = Text(item, podcastIndex ? "url" : "feedUrl");
                if (!TryCreateWebUri(rawUrl, out var feedUrl))
                {
                    continue;
                }

                var key = FeedKey(feedUrl);
                if (!known.Add(key))
                {
                    continue;
                }

                var title = podcastIndex
                    ? Text(item, "title")
                    : Text(item, "collectionName", "trackName");
                var detail = podcastIndex
                    ? Text(item, "author", "ownerName")
                    : Text(item, "artistName");
                entries.Add(new DirectoryEntry(
                    string.IsNullOrWhiteSpace(title) ? feedUrl.Host : title,
                    feedUrl,
                    detail));
            }

            return entries;
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Podcast directory response is invalid.", error);
        }
    }

    private static async Task<byte[]> ReadLimitedAsync(
        HttpContent content,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        while (true)
        {
            var remaining = (long)maximumBytes + 1L - output.Length;
            var read = await stream.ReadAsync(
                buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)),
                cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return output.ToArray();
            }

            output.Write(buffer, 0, read);
            if (output.Length > maximumBytes)
            {
                throw new InvalidDataException(
                    "Podcast directory response exceeds the size limit.");
            }
        }
    }

    private static string Text(JsonElement item, params string[] names)
    {
        foreach (var name in names)
        {
            if (item.TryGetProperty(name, out var value) &&
                value.ValueKind == JsonValueKind.String &&
                value.GetString() is { } text &&
                !string.IsNullOrWhiteSpace(text))
            {
                return text.Trim();
            }
        }

        return string.Empty;
    }

    private static bool TryCreateWebUri(string value, out Uri result)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var candidate) &&
            (candidate.Scheme == Uri.UriSchemeHttp ||
             candidate.Scheme == Uri.UriSchemeHttps) &&
            !string.IsNullOrEmpty(candidate.Host) &&
            string.IsNullOrEmpty(candidate.UserInfo))
        {
            result = candidate;
            return true;
        }

        result = null!;
        return false;
    }

    private static void RequireWebUrl(Uri url)
    {
        if (!url.IsAbsoluteUri ||
            (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrEmpty(url.Host) ||
            !string.IsNullOrEmpty(url.UserInfo))
        {
            throw new ArgumentException(
                "Podcast directory URL must be absolute HTTP(S) without credentials.",
                nameof(url));
        }
    }

    private static string FeedKey(Uri url)
    {
        var host = url.IdnHost.ToLowerInvariant();
        if (url.HostNameType == UriHostNameType.IPv6 &&
            !host.StartsWith("[", StringComparison.Ordinal))
        {
            host = $"[{host}]";
        }

        var port = url.IsDefaultPort
            ? string.Empty
            : $":{url.Port.ToString(CultureInfo.InvariantCulture)}";
        var path = url.AbsolutePath.TrimEnd('/');
        return $"{host}{port}{path}{url.Query}";
    }

    private static bool IsRedirect(HttpStatusCode code) =>
        (int)code is 301 or 302 or 303 or 307 or 308;

    public void Dispose() => _http.Dispose();
}

public sealed class PodcastDirectoryClient : IDisposable
{
    private const int AllQueryTermsMatchScore = 10_000;

    public static readonly Uri PodcastIndexSearch =
        new("https://api.podcastindex.org/search");
    public static readonly Uri AppleSearch =
        new("https://itunes.apple.com/search");

    private readonly IPodcastDirectorySource _source;
    private readonly bool _ownsSource;

    public PodcastDirectoryClient(IPodcastDirectorySource? source = null)
    {
        _source = source ?? new HttpPodcastDirectorySource();
        _ownsSource = source is null;
    }

    public async Task<IReadOnlyList<DirectoryEntry>> SearchAsync(
        string query,
        CultureInfo? culture = null,
        CancellationToken cancellationToken = default)
    {
        var canonical = string.Join(
            ' ',
            query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (canonical.Length == 0)
        {
            throw new ArgumentException("Search query must not be blank.", nameof(query));
        }

        var collected = new Dictionary<string, (DirectoryEntry Entry, int Order)>(
            StringComparer.Ordinal);
        var failures = new List<Exception>();
        var order = 0;

        async Task<bool> CollectAsync(Uri url)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                foreach (var entry in await _source.SearchAsync(url, cancellationToken)
                             .ConfigureAwait(false))
                {
                    var key = FeedKey(entry.Url);
                    var candidateScore = RelevanceScore(entry, canonical);
                    if (!collected.TryGetValue(key, out var existing))
                    {
                        collected.Add(key, (entry, order++));
                    }
                    else if (candidateScore > RelevanceScore(existing.Entry, canonical) ||
                             candidateScore == RelevanceScore(existing.Entry, canonical) &&
                             entry.Url.Scheme == Uri.UriSchemeHttps &&
                             existing.Entry.Url.Scheme != Uri.UriSchemeHttps)
                    {
                        collected[key] = (entry, existing.Order);
                    }
                }

                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error)
            {
                failures.Add(error);
                return false;
            }
        }

        await CollectAsync(BuildUri(
            PodcastIndexSearch,
            ("term", canonical))).ConfigureAwait(false);
        Exception? appleFailure = null;
        foreach (var variant in SearchVariants(canonical))
        {
            if (!await CollectAsync(BuildUri(
                AppleSearch,
                ("media", "podcast"),
                ("entity", "podcast"),
                ("country", StorefrontCountry(culture ?? CultureInfo.CurrentUICulture)),
                ("limit", "200"),
                ("term", variant))).ConfigureAwait(false))
            {
                appleFailure = failures[^1];
                break;
            }
        }

        if (appleFailure is not null &&
            !collected.Values.Any(item =>
                RelevanceScore(item.Entry, canonical) >= AllQueryTermsMatchScore))
        {
            ExceptionDispatchInfo.Capture(appleFailure).Throw();
        }

        if (collected.Count == 0 && failures.Count > 0)
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }

        return collected.Values
            .OrderByDescending(item => RelevanceScore(item.Entry, canonical))
            .ThenBy(item => item.Order)
            .Select(item => item.Entry)
            .Take(DirectorySearch.MaximumResults)
            .ToArray();
    }

    public static IReadOnlyList<string> SearchVariants(string query)
    {
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var variants = new List<string>(4);

        void Add(string value)
        {
            if (value.Length > 0 &&
                variants.Count < 4 &&
                !variants.Contains(value, StringComparer.Ordinal))
            {
                variants.Add(value);
            }
        }

        Add(string.Join(' ', words));
        if (words.Length > 1)
        {
            Add(string.Join(' ', words[..^1]));
            Add(words[0]);
            foreach (var word in words.OrderByDescending(value => DirectorySearch.Normalize(value).Length))
            {
                Add(word);
            }
        }

        return variants;
    }

    public static int RelevanceScore(DirectoryEntry entry, string query)
    {
        var normalizedQuery = DirectorySearch.Normalize(query);
        if (normalizedQuery.Length == 0)
        {
            return 0;
        }

        var title = DirectorySearch.Normalize(entry.Title);
        var searchable = DirectorySearch.Normalize($"{entry.Title} {entry.Detail}");
        var terms = normalizedQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var score = terms.Count(term => searchable.Contains(term, StringComparison.Ordinal)) * 100;
        if (terms.All(term => searchable.Contains(term, StringComparison.Ordinal)))
        {
            score += 10_000;
        }
        if (terms.All(term => title.Contains(term, StringComparison.Ordinal)))
        {
            score += 20_000;
        }
        if (title.Contains(normalizedQuery, StringComparison.Ordinal))
        {
            score += 30_000;
        }
        if (title.StartsWith(normalizedQuery, StringComparison.Ordinal))
        {
            score += 40_000;
        }
        if (title.Equals(normalizedQuery, StringComparison.Ordinal))
        {
            score += 50_000;
        }
        return score;
    }

    private static Uri BuildUri(Uri endpoint, params (string Key, string Value)[] values)
    {
        var query = string.Join(
            '&',
            values.Select(value =>
                $"{Uri.EscapeDataString(value.Key)}={Uri.EscapeDataString(value.Value)}"));
        return new UriBuilder(endpoint) { Query = query }.Uri;
    }

    private static string StorefrontCountry(CultureInfo culture)
    {
        try
        {
            return new RegionInfo(culture.Name).TwoLetterISORegionName.ToUpperInvariant();
        }
        catch (ArgumentException)
        {
            return culture.TwoLetterISOLanguageName.ToLowerInvariant() switch
            {
                "cs" => "CZ",
                "sk" => "SK",
                _ => "US",
            };
        }
    }

    private static string FeedKey(Uri url)
    {
        var host = url.IdnHost.ToLowerInvariant();
        if (url.HostNameType == UriHostNameType.IPv6 &&
            !host.StartsWith("[", StringComparison.Ordinal))
        {
            host = $"[{host}]";
        }

        var port = url.IsDefaultPort
            ? string.Empty
            : $":{url.Port.ToString(CultureInfo.InvariantCulture)}";
        var path = url.AbsolutePath.TrimEnd('/');
        return $"{host}{port}{path}{url.Query}";
    }

    public void Dispose()
    {
        if (_ownsSource && _source is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
