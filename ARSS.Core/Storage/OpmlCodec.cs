using System.Security.Cryptography;
using System.Text;
using System.Xml;
using ARSS.Core.Feeds;

namespace ARSS.Core.Storage;

public class OpmlException : IOException
{
    public OpmlException(string message)
        : base(message)
    {
    }

    public OpmlException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class OpmlLimitException : OpmlException
{
    public OpmlLimitException(string message)
        : base(message)
    {
    }
}

public sealed class OpmlValidationException : OpmlException
{
    public OpmlValidationException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Reads and writes the flat ARSS subscription subset of OPML 2.0.
/// Folder outlines are accepted and flattened, matching the Android and Linux ports.
/// </summary>
public static class OpmlCodec
{
    public const int MaximumOpmlBytes = 8 * 1024 * 1024;
    public const int MaximumOutlines = 1_000;
    public const int MaximumTitleCodePoints = 512;
    public const int MaximumUrlCodePoints = 4_096;
    public const int MaximumXmlDepth = 256;

    private const string PersistentIdAttribute = "arssId";

    public static IReadOnlyList<FeedSubscription> Read(Stream input, SubscriptionKind kind)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        var payload = ReadLimited(input);
        var settings = new XmlReaderSettings
        {
            CheckCharacters = true,
            CloseInput = false,
            DtdProcessing = DtdProcessing.Prohibit,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersFromEntities = 0,
            MaxCharactersInDocument = MaximumOpmlBytes,
            XmlResolver = null,
        };

        try
        {
            using var source = new MemoryStream(payload, writable: false);
            using var reader = XmlReader.Create(source, settings);
            var result = new List<FeedSubscription>();
            var outlineCount = 0;
            var rootSeen = false;
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                if (reader.Depth + 1 > MaximumXmlDepth)
                {
                    throw new OpmlLimitException("OPML nesting is too deep.");
                }

                if (reader.Depth == 0)
                {
                    rootSeen = true;
                    if (!reader.LocalName.Equals("opml", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new OpmlException("The document root is not OPML.");
                    }
                }

                if (!reader.LocalName.Equals("outline", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                outlineCount++;
                if (outlineCount > MaximumOutlines)
                {
                    throw new OpmlLimitException("OPML contains too many outline elements.");
                }

                var rawUrl = Attribute(reader, "xmlUrl") ?? Attribute(reader, "url");
                if (rawUrl is null)
                {
                    continue;
                }

                RequireCodePointLimit(rawUrl, MaximumUrlCodePoints, "Subscription URL is too long.");
                if (!TryWebUri(rawUrl.Trim(), out var url))
                {
                    continue;
                }

                var title = Attribute(reader, "title");
                if (string.IsNullOrWhiteSpace(title))
                {
                    title = Attribute(reader, "text");
                }

                title = string.IsNullOrWhiteSpace(title) ? FallbackTitle(url) : title.Trim();
                RequireCodePointLimit(title, MaximumTitleCodePoints, "Subscription title is too long.");

                var rawId = Attribute(reader, PersistentIdAttribute);
                var id = Guid.TryParse(rawId, out var persistedId)
                    ? persistedId
                    : DeterministicId(kind, url.AbsoluteUri);
                result.Add(new FeedSubscription(id, title, url, kind));
            }

            if (!rootSeen)
            {
                throw new OpmlException("The OPML document is empty.");
            }

            return result;
        }
        catch (OpmlException)
        {
            throw;
        }
        catch (XmlException error)
        {
            throw new OpmlException("The OPML document is not valid secure XML.", error);
        }
    }

    public static void Write(
        Stream output,
        IEnumerable<FeedSubscription> subscriptions,
        SubscriptionKind kind)
    {
        ArgumentNullException.ThrowIfNull(output);
        var payload = Serialize(subscriptions, kind);
        output.Write(payload);
    }

    internal static byte[] Serialize(
        IEnumerable<FeedSubscription> subscriptions,
        SubscriptionKind kind)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        var snapshot = subscriptions.ToArray();
        if (snapshot.Length > MaximumOutlines)
        {
            throw new OpmlLimitException("OPML contains too many subscriptions.");
        }

        using var output = new MemoryStream();
        var settings = new XmlWriterSettings
        {
            CheckCharacters = false,
            CloseOutput = false,
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = true,
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.Replace,
            OmitXmlDeclaration = false,
        };
        using (var writer = XmlWriter.Create(output, settings))
        {
            writer.WriteStartDocument();
            writer.WriteStartElement("opml");
            writer.WriteAttributeString("version", "2.0");
            writer.WriteStartElement("head");
            writer.WriteElementString("title", "ARSS");
            writer.WriteEndElement();
            writer.WriteStartElement("body");
            foreach (var subscription in snapshot)
            {
                ValidateForExport(subscription, kind);
                var title = SanitizeXml10(subscription.Title);
                var url = SanitizeXml10(subscription.Url.AbsoluteUri);
                writer.WriteStartElement("outline");
                writer.WriteAttributeString("type", "rss");
                writer.WriteAttributeString("text", title);
                writer.WriteAttributeString("title", title);
                writer.WriteAttributeString("xmlUrl", url);
                writer.WriteAttributeString(PersistentIdAttribute, subscription.Id.ToString("D"));
                writer.WriteEndElement();
            }

            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteEndDocument();
        }

        if (output.Length > MaximumOpmlBytes)
        {
            throw new OpmlLimitException("OPML exceeds the configured byte limit.");
        }

        return output.ToArray();
    }

    private static byte[] ReadLimited(Stream input)
    {
        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var remaining = MaximumOpmlBytes + 1 - checked((int)output.Length);
            var read = input.Read(buffer, 0, Math.Min(buffer.Length, remaining));
            if (read == 0)
            {
                return output.ToArray();
            }

            output.Write(buffer, 0, read);
            if (output.Length > MaximumOpmlBytes)
            {
                throw new OpmlLimitException("OPML exceeds the configured byte limit.");
            }
        }
    }

    private static void ValidateForExport(FeedSubscription subscription, SubscriptionKind kind)
    {
        if (subscription.Kind != kind)
        {
            throw new OpmlValidationException("A subscription was written to the wrong OPML store.");
        }

        if (string.IsNullOrWhiteSpace(subscription.Title))
        {
            throw new OpmlValidationException("Subscription title must not be blank.");
        }

        RequireCodePointLimit(subscription.Title, MaximumTitleCodePoints, "Subscription title is too long.");
        RequireCodePointLimit(subscription.Url.AbsoluteUri, MaximumUrlCodePoints, "Subscription URL is too long.");
        if (!TryWebUri(subscription.Url.AbsoluteUri, out _))
        {
            throw new OpmlValidationException("Subscription URL must be HTTP or HTTPS without credentials.");
        }
    }

    private static string? Attribute(XmlReader reader, string wantedName)
    {
        if (!reader.HasAttributes)
        {
            return null;
        }

        for (var index = 0; index < reader.AttributeCount; index++)
        {
            reader.MoveToAttribute(index);
            if (reader.LocalName.Equals(wantedName, StringComparison.OrdinalIgnoreCase))
            {
                var result = reader.Value;
                reader.MoveToElement();
                return result;
            }
        }

        reader.MoveToElement();
        return null;
    }

    private static bool TryWebUri(string value, out Uri url)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var candidate) &&
            (candidate.Scheme == Uri.UriSchemeHttp || candidate.Scheme == Uri.UriSchemeHttps) &&
            !string.IsNullOrWhiteSpace(candidate.Host) &&
            string.IsNullOrEmpty(candidate.UserInfo))
        {
            url = candidate;
            return true;
        }

        url = null!;
        return false;
    }

    private static string FallbackTitle(Uri url) =>
        string.IsNullOrWhiteSpace(url.Host) ? url.AbsoluteUri : url.Host;

    private static void RequireCodePointLimit(string value, int maximum, string message)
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

        if (count > maximum)
        {
            throw new OpmlLimitException(message);
        }
    }

    private static string SanitizeXml10(string value)
    {
        var result = new StringBuilder(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            int codePoint;
            if (char.IsHighSurrogate(character) &&
                index + 1 < value.Length &&
                char.IsLowSurrogate(value[index + 1]))
            {
                codePoint = char.ConvertToUtf32(character, value[++index]);
            }
            else if (char.IsSurrogate(character))
            {
                codePoint = 0xfffd;
            }
            else
            {
                codePoint = character;
            }

            if (!IsXml10CodePoint(codePoint))
            {
                codePoint = 0xfffd;
            }

            result.Append(char.ConvertFromUtf32(codePoint));
        }

        return result.ToString();
    }

    private static bool IsXml10CodePoint(int value) =>
        value is 0x9 or 0xa or 0xd ||
        value is >= 0x20 and <= 0xd7ff ||
        value is >= 0xe000 and <= 0xfffd ||
        value is >= 0x10000 and <= 0x10ffff;

    private static Guid DeterministicId(SubscriptionKind kind, string url)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{kind}\n{url}"));
        Span<byte> value = stackalloc byte[16];
        hash.AsSpan(0, value.Length).CopyTo(value);
        value[7] = (byte)((value[7] & 0x0f) | 0x50);
        value[8] = (byte)((value[8] & 0x3f) | 0x80);
        return new Guid(value);
    }
}
