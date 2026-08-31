using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ARSS.Core.Feeds;

public sealed partial class FeedParser
{
    public const int DefaultMaximumBytes = 4 * 1024 * 1024;

    public ParsedFeed Parse(byte[] payload, Uri sourceUrl, int maximumBytes = DefaultMaximumBytes)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(sourceUrl);
        if (payload.Length > maximumBytes)
        {
            throw new InvalidDataException($"Feed exceeds the {maximumBytes}-byte limit.");
        }

        using var stream = new MemoryStream(payload, writable: false);
        return Parse(stream, sourceUrl, maximumBytes);
    }

    public ParsedFeed Parse(Stream stream, Uri sourceUrl, int maximumBytes = DefaultMaximumBytes)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(sourceUrl);
        if (!sourceUrl.IsAbsoluteUri || (sourceUrl.Scheme != Uri.UriSchemeHttp && sourceUrl.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Feed source URL must use HTTP or HTTPS.", nameof(sourceUrl));
        }

        using var bounded = new MemoryStream();
        var buffer = new byte[81920];
        var total = 0;
        while (true)
        {
            var read = stream.Read(buffer, 0, Math.Min(buffer.Length, maximumBytes + 1 - total));
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maximumBytes)
            {
                throw new InvalidDataException($"Feed exceeds the {maximumBytes}-byte limit.");
            }

            bounded.Write(buffer, 0, read);
        }

        bounded.Position = 0;
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = maximumBytes * 2L,
            CloseInput = false,
        };

        XDocument document;
        try
        {
            using var reader = XmlReader.Create(bounded, settings, sourceUrl.AbsoluteUri);
            document = XDocument.Load(reader, LoadOptions.SetBaseUri);
        }
        catch (XmlException error)
        {
            throw new InvalidDataException("Feed XML is invalid or unsafe.", error);
        }

        var root = document.Root ?? throw new InvalidDataException("Feed has no root element.");
        return root.Name.LocalName.ToLowerInvariant() switch
        {
            "rss" => ParseRss(root, sourceUrl),
            "feed" => ParseAtom(root, sourceUrl),
            _ => throw new InvalidDataException("Feed is neither RSS nor Atom."),
        };
    }

    private static ParsedFeed ParseRss(XElement root, Uri sourceUrl)
    {
        var channel = root.Elements().FirstOrDefault(element => element.Name.LocalName == "channel")
            ?? throw new InvalidDataException("RSS feed has no channel.");
        var title = CleanText(ChildText(channel, "title"));
        var parsed = new List<(FeedItem Item, int Index)>();
        var index = 0;
        foreach (var element in channel.Elements().Where(item => item.Name.LocalName == "item"))
        {
            var itemUrl = WebUri(ChildText(element, "link"), element, sourceUrl);
            var guidElement = Child(element, "guid");
            var guid = Trimmed(guidElement?.Value);
            if (itemUrl is null &&
                guidElement?.Attribute("isPermaLink")?.Value.Equals("false", StringComparison.OrdinalIgnoreCase) != true)
            {
                itemUrl = WebUri(guid, guidElement ?? element, sourceUrl);
            }

            if (itemUrl is null)
            {
                index++;
                continue;
            }

            var publishedText = Trimmed(ChildText(element, "pubDate") ?? ChildText(element, "date"));
            var (mediaUrl, mediaType) = AudioMedia(element, sourceUrl);
            var item = new FeedItem(
                CleanText(ChildText(element, "title")),
                itemUrl,
                guid,
                publishedText,
                ParseDateMillis(publishedText),
                mediaUrl,
                mediaType,
                Trimmed(element.Descendants().FirstOrDefault(value => value.Name.LocalName == "duration")?.Value));
            parsed.Add((item, index++));
        }

        return new ParsedFeed(title, SortItems(parsed));
    }

    private static ParsedFeed ParseAtom(XElement root, Uri sourceUrl)
    {
        var title = CleanText(ChildText(root, "title"));
        var parsed = new List<(FeedItem Item, int Index)>();
        var index = 0;
        foreach (var element in root.Elements().Where(entry => entry.Name.LocalName == "entry"))
        {
            var links = element.Elements().Where(link => link.Name.LocalName == "link").ToArray();
            var selected = links.FirstOrDefault(link =>
                    string.Equals(link.Attribute("rel")?.Value, "alternate", StringComparison.OrdinalIgnoreCase))
                ?? links.FirstOrDefault(link => string.IsNullOrWhiteSpace(link.Attribute("rel")?.Value));
            var itemUrl = WebUri(selected?.Attribute("href")?.Value ?? selected?.Value, selected ?? element, sourceUrl);
            if (itemUrl is null)
            {
                index++;
                continue;
            }

            var publishedText = Trimmed(ChildText(element, "updated") ?? ChildText(element, "published"));
            var (mediaUrl, mediaType) = AudioMedia(element, sourceUrl);
            var item = new FeedItem(
                CleanText(ChildText(element, "title")),
                itemUrl,
                Trimmed(ChildText(element, "id")),
                publishedText,
                ParseDateMillis(publishedText),
                mediaUrl,
                mediaType,
                Trimmed(element.Descendants().FirstOrDefault(value => value.Name.LocalName == "duration")?.Value));
            parsed.Add((item, index++));
        }

        return new ParsedFeed(title, SortItems(parsed));
    }

    private static IReadOnlyList<FeedItem> SortItems(IEnumerable<(FeedItem Item, int Index)> items) =>
        items.OrderByDescending(value => value.Item.PublishedAtMillis.HasValue)
            .ThenByDescending(value => value.Item.PublishedAtMillis)
            .ThenBy(value => value.Index)
            .Select(value => value.Item)
            .ToArray();

    private static (Uri? Url, string? Type) AudioMedia(XElement item, Uri sourceUrl)
    {
        foreach (var element in item.Descendants().Where(value =>
                     value.Name.LocalName is "enclosure" or "content" or "link"))
        {
            var relation = element.Attribute("rel")?.Value;
            if (element.Name.LocalName == "link" &&
                !string.Equals(relation, "enclosure", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (element.Name.LocalName != "link" && relation is not null &&
                !relation.Equals("enclosure", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var type = Trimmed(element.Attribute("type")?.Value);
            var rawUrl = element.Attribute("url")?.Value ?? element.Attribute("href")?.Value;
            var url = WebUri(rawUrl, element, sourceUrl);
            if (url is null || !IsAudio(url, type))
            {
                continue;
            }

            return (url, type);
        }

        return (null, null);
    }

    private static bool IsAudio(Uri url, string? mediaType)
    {
        if (mediaType?.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) == true)
        {
            return true;
        }

        var extension = Path.GetExtension(url.AbsolutePath);
        return extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".m4a", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".aac", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".ogg", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".oga", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".opus", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".wav", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".flac", StringComparison.OrdinalIgnoreCase);
    }

    private static long? ParseDateMillis(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !TimezoneSuffix().IsMatch(value.Trim()))
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces,
            out var parsed)
            ? parsed.ToUnixTimeMilliseconds()
            : null;
    }

    private static Uri? WebUri(string? value, XElement context, Uri sourceUrl)
    {
        value = Trimmed(value);
        if (value is null)
        {
            return null;
        }

        var baseUri = sourceUrl;
        var xmlBase = context.AncestorsAndSelf()
            .Select(element => element.Attribute(XNamespace.Xml + "base")?.Value)
            .FirstOrDefault(raw => !string.IsNullOrWhiteSpace(raw));
        if (xmlBase is not null && Uri.TryCreate(sourceUrl, xmlBase, out var resolvedBase))
        {
            baseUri = resolvedBase;
        }

        if (!Uri.TryCreate(baseUri, value, out var result) ||
            (result.Scheme != Uri.UriSchemeHttp && result.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        return result;
    }

    private static XElement? Child(XElement parent, string localName) =>
        parent.Elements().FirstOrDefault(element => element.Name.LocalName == localName);

    private static string? ChildText(XElement parent, string localName) => Child(parent, localName)?.Value;

    internal static string CleanText(string? value)
    {
        value = Trimmed(value);
        if (value is null)
        {
            return string.Empty;
        }

        for (var count = 0; count < 2; count++)
        {
            value = WebUtility.HtmlDecode(value);
        }

        value = HtmlTag().Replace(value, " ");
        value = WebUtility.HtmlDecode(value);
        return Whitespace().Replace(value, " ").Trim();
    }

    private static string? Trimmed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex("<[^>]*>", RegexOptions.Singleline)]
    private static partial Regex HtmlTag();

    [GeneratedRegex("\\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex("(?:[zZ]|[+-][0-9]{2}:?[0-9]{2}|(?:GMT|UTC))\\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TimezoneSuffix();
}
