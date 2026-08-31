using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ARSS.Core.Infrastructure;

namespace ARSS.Core.Guide;

public static partial class GuideParsers
{
    private static readonly TimeZoneInfo PragueTimeZone = ResolvePragueTimeZone();

    public static IReadOnlyList<GuideStation> ParseCentrumStations(
        byte[] payload,
        ContractCatalog catalog)
    {
        using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 32 });
        RequireObject(document.RootElement, "Centrum station catalog");
        var result = new List<GuideStation>();
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object ||
                Text(property.Value, "id") is not { } id ||
                Text(property.Value, "name") is not { })
            {
                continue;
            }

            if (catalog.Find($"centrum:{id}") is { } station && known.Add(station.Id))
            {
                result.Add(station);
            }
        }

        return result;
    }

    public static IReadOnlyList<GuideStation> ParseRozhlasStations(
        byte[] payload,
        ContractCatalog catalog)
    {
        using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 32 });
        RequireObject(document.RootElement, "Czech Radio station catalog");
        if (!document.RootElement.TryGetProperty("data", out var values) || values.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Czech Radio station catalog has no data array.");
        }

        var result = new List<GuideStation>();
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.Object ||
                Text(value, "id") is not { } id ||
                Text(value, "name") is not { })
            {
                continue;
            }

            if (catalog.Find($"rozhlas:{id}") is { } station && known.Add(station.Id))
            {
                result.Add(station);
            }
        }

        return result;
    }

    public static IReadOnlyList<GuideProgram> ParseCentrumProgram(byte[] payload, string channelId)
    {
        using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 64 });
        RequireObject(document.RootElement, "Centrum schedule");
        if (!document.RootElement.TryGetProperty(channelId, out var values) || values.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<GuideProgram>();
        }

        var result = new List<GuideProgram>();
        foreach (var value in values.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.Object ||
                Text(value, "title") is not { } title ||
                ParseIsoMillis(Text(value, "start")) is not { } start)
            {
                continue;
            }

            var end = ParseIsoMillis(Text(value, "stop"));
            var sourceId = Text(value, "id");
            result.Add(new GuideProgram(
                sourceId is null ? StableId($"centrum:{channelId}", start, title) : $"centrum:{channelId}:{sourceId}",
                start,
                end >= start ? end : null,
                Clean(Text(value, "title")),
                Clean(Text(value, "description")),
                false,
                false,
                null,
                null));
        }

        return InferMissingEnds(result);
    }

    public static IReadOnlyList<GuideProgram> ParseRozhlasProgram(byte[] payload, string stationId)
    {
        using var document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 64 });
        RequireObject(document.RootElement, "Czech Radio schedule");
        if (!document.RootElement.TryGetProperty("data", out var values) || values.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Czech Radio schedule has no data array.");
        }

        var result = new List<GuideProgram>();
        foreach (var value in values.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.Object ||
                Text(value, "title") is not { } title ||
                ParseIsoMillis(Text(value, "since")) is not { } start)
            {
                continue;
            }

            var end = ParseIsoMillis(Text(value, "till"));
            var sourceId = NumberOrText(value, "id");
            var edition = value.TryGetProperty("edition", out var foundEdition) && foundEdition.ValueKind == JsonValueKind.Object
                ? foundEdition
                : default;
            result.Add(new GuideProgram(
                sourceId is null
                    ? StableId($"rozhlas:{stationId}", start, title)
                    : $"rozhlas:{stationId}:{sourceId}:{start}",
                start,
                end >= start ? end : null,
                Clean(title),
                Clean(Text(value, "description")),
                false,
                false,
                HttpsUri(OptionalText(edition, "profile")),
                HttpsUri(OptionalText(edition, "archive"))));
        }

        return InferMissingEnds(result);
    }

    public static IReadOnlyList<GuideProgram> ParseCtProgram(
        byte[] payload,
        DateOnly fallbackDate,
        string channel)
    {
        XDocument document;
        try
        {
            using var stream = new MemoryStream(payload, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 8 * 1024 * 1024,
            });
            document = XDocument.Load(reader);
        }
        catch (XmlException error)
        {
            throw new InvalidDataException("Czech Television schedule XML is invalid or unsafe.", error);
        }

        var errorText = document.Descendants().FirstOrDefault(item => item.Name.LocalName == "error")?.Value;
        if (!string.IsNullOrWhiteSpace(errorText))
        {
            throw new InvalidDataException($"Czech Television: {Clean(errorText)}");
        }

        var result = new List<GuideProgram>();
        foreach (var show in document.Descendants().Where(item => item.Name.LocalName == "porad"))
        {
            var names = show.Descendants().FirstOrDefault(item => item.Name.LocalName == "nazvy");
            var mainTitle = Clean(DescendantText(names, "nazev"));
            if (mainTitle.Length == 0)
            {
                continue;
            }

            var episode = Clean(DescendantText(names, "nazev_casti"));
            var part = Clean(DescendantText(show, "dil"));
            var title = mainTitle;
            if (part.Length > 0 && !mainTitle.Contains(part, StringComparison.Ordinal))
            {
                title += $" ({part})";
            }

            if (episode.Length > 0 && !mainTitle.Contains(episode, StringComparison.Ordinal))
            {
                title += $" – {episode}";
            }

            var date = DateOnly.TryParseExact(
                DescendantText(show, "datum"),
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsedDate)
                ? parsedDate
                : fallbackDate;
            if (ParseClock(DescendantText(show, "cas")) is not { } clock ||
                LocalMillis(date, clock.Hour, clock.Minute) is not { } start)
            {
                continue;
            }

            var duration = ParseCtDuration(DescendantText(show, "stopaz"));
            var links = show.Descendants().FirstOrDefault(item => item.Name.LocalName == "linky");
            var sourceId = Clean(show.Attribute("id")?.Value ?? DescendantText(show, "id"));
            var ad = Clean(DescendantText(show, "ad"));
            result.Add(new GuideProgram(
                sourceId.Length > 0 ? $"ct:{channel}:{sourceId}" : StableId($"ct:{channel}", start, title),
                start,
                duration is null ? null : start + duration,
                title,
                Clean(DescendantText(show, "noticka")),
                ad == "1",
                ad is "0" or "1",
                HttpsUri(DescendantText(links, "program")),
                HttpsUri(DescendantText(links, "ivysilani"))));
        }

        return InferMissingEnds(result);
    }

    public static IReadOnlyList<GuideProgram> ParseSmsProgram(
        byte[] payload,
        DateOnly date,
        string stationName)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var html = Encoding.GetEncoding(1250).GetString(payload);
        var startMatch = SmsProgramsStart().Match(html);
        if (!startMatch.Success)
        {
            return Array.Empty<GuideProgram>();
        }

        var programHtml = html[(startMatch.Index + startMatch.Length)..];
        var endMatch = SmsProgramsEnd().Match(programHtml);
        if (endMatch.Success)
        {
            programHtml = programHtml[..endMatch.Index];
        }

        var result = new List<GuideProgram>();
        var previousMinutes = -1;
        var dayOffset = 0;
        foreach (Match match in SmsAnchor().Matches(programHtml))
        {
            var beforeStart = Math.Max(0, match.Index - 1024);
            var before = programHtml[beforeStart..match.Index];
            var clocks = SmsTime().Matches(before);
            if (clocks.Count == 0)
            {
                continue;
            }

            var clock = clocks[clocks.Count - 1];
            var hour = int.Parse(clock.Groups[1].Value, CultureInfo.InvariantCulture);
            var minute = int.Parse(clock.Groups[2].Value, CultureInfo.InvariantCulture);
            if (hour is < 0 or > 23 || minute is < 0 or > 59)
            {
                continue;
            }

            var minutes = hour * 60 + minute;
            if (previousMinutes >= 0 && minutes < previousMinutes)
            {
                dayOffset++;
            }

            previousMinutes = minutes;
            if (LocalMillis(date.AddDays(dayOffset), hour, minute) is not { } start)
            {
                continue;
            }

            var attributes = match.Groups[1].Value;
            var body = match.Groups[2].Value;
            var href = SmsHref().Match(attributes);
            var programUrl = HttpsUri(href.Success ? href.Groups[2].Value : null, new Uri("https://m.tv.sms.cz/"));
            var titleMatch = SmsTitle().Match(body);
            var title = HtmlText(titleMatch.Success
                ? titleMatch.Groups[1].Value
                : body.Split(["class=\"detail\""], 2, StringSplitOptions.None)[0]);
            if (title.Length == 0)
            {
                continue;
            }

            var detailMatch = SmsDetail().Match(body);
            var description = HtmlText(detailMatch.Success ? detailMatch.Groups[1].Value : null);
            var numericMatches = programUrl is null ? null : SmsNumericId().Matches(programUrl.AbsoluteUri);
            var sourceId = numericMatches is null || numericMatches.Count == 0
                ? null
                : numericMatches[numericMatches.Count - 1].Groups[1].Value;
            result.Add(new GuideProgram(
                sourceId is null ? StableId("sms", stationName, start, title) : $"sms:{sourceId}",
                start,
                null,
                title,
                description,
                false,
                false,
                programUrl,
                null));
        }

        return InferMissingEnds(result);
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<GuideProgram>> ParseCtWebProgram(
        byte[] payload,
        DateOnly date)
    {
        var html = Encoding.UTF8.GetString(payload);
        var aliases = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["ct1"] = ["Channel1", "programmeBlockChannel1"],
            ["ct2"] = ["Channel2", "programmeBlockChannel2"],
            ["ct24"] = ["Channel24", "programmeBlockChannel24"],
            ["ct4"] = ["Channel4", "programmeBlockChannel4"],
            ["ct5"] = ["ChannelD", "programmeBlockChannelD"],
            ["ct6"] = ["ChannelArt", "programmeBlockChannelArt"],
        };
        var blocks = new List<(Match Match, string Channel)>();
        foreach (Match match in CtTagStart().Matches(html))
        {
            var classes = ClassTokens(match.Groups[1].Value);
            if (!classes.Contains("programmeBlock"))
            {
                continue;
            }

            var channel = aliases.FirstOrDefault(pair => pair.Value.Any(classes.Contains)).Key;
            if (channel is not null)
            {
                blocks.Add((match, channel));
            }
        }

        var raw = aliases.Keys.ToDictionary(key => key, _ => new List<string>(), StringComparer.Ordinal);
        for (var index = 0; index < blocks.Count; index++)
        {
            var start = blocks[index].Match.Index + blocks[index].Match.Length;
            var end = index + 1 < blocks.Count ? blocks[index + 1].Match.Index : html.Length;
            var body = html[start..end];
            foreach (Match item in CtListItem().Matches(body))
            {
                if (ClassTokens(item.Groups[1].Value).Contains("programme"))
                {
                    raw[blocks[index].Channel].Add(item.Groups[2].Value);
                }
            }
        }

        return raw.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<GuideProgram>)ParseCtWebChannel(pair.Value, pair.Key, date),
            StringComparer.Ordinal);
    }

    private static IReadOnlyList<GuideProgram> ParseCtWebChannel(
        IEnumerable<string> items,
        string channel,
        DateOnly date)
    {
        var result = new List<GuideProgram>();
        var previousMinutes = -1;
        var dayOffset = 0;
        foreach (var item in items)
        {
            var time = ElementByClass(item, CtSpan(), "progTime");
            if (ParseClock(HtmlText(time?.Body)) is not { } clock)
            {
                continue;
            }

            var minutes = clock.Hour * 60 + clock.Minute;
            if (previousMinutes >= 0 && minutes < previousMinutes)
            {
                dayOffset++;
            }

            previousMinutes = minutes;
            if (LocalMillis(date.AddDays(dayOffset), clock.Hour, clock.Minute) is not { } start)
            {
                continue;
            }

            var titleElement = ElementByClass(item, CtAnchor(), "progTitle");
            if (titleElement is null)
            {
                continue;
            }

            var episodeElement = ElementByClass(titleElement.Body, CtSpan(), "dil");
            var episode = HtmlText(episodeElement?.Body);
            var titleBody = titleElement.Body;
            if (episodeElement is not null)
            {
                titleBody = titleBody[..episodeElement.Start] + titleBody[episodeElement.End..];
            }

            var baseTitle = HtmlText(titleBody);
            if (baseTitle.Length == 0)
            {
                continue;
            }

            var partMatch = CtHeading5().Match(item);
            var part = HtmlText(partMatch.Success ? partMatch.Groups[1].Value : null);
            var title = CombineCtTitle(baseTitle, episode, part);
            var programUrl = HttpsUri(HtmlAttribute(titleElement.Attributes, "href"), new Uri("https://www.ceskatelevize.cz/"));
            var durationElement = ElementByClass(item, CtSpan(), "stopaz");
            var duration = ParseCtWebDuration(HtmlText(durationElement?.Body));
            var audioDescription = CtSpan().Matches(item).Any(marker =>
                HtmlAttribute(marker.Groups[1].Value, "title") == "Zvukový popis" &&
                HtmlText(marker.Groups[2].Value) == "AD");
            var paragraph = CtParagraph().Match(item);
            result.Add(new GuideProgram(
                StableId($"ct-web:{channel}", start, title, programUrl?.AbsoluteUri),
                start,
                duration is null ? null : start + duration,
                title,
                HtmlText(paragraph.Success ? paragraph.Groups[1].Value : null),
                audioDescription,
                true,
                programUrl,
                null));
        }

        var unique = result
            .GroupBy(item => (item.StartMillis, item.Title, Url: item.ProgramUrl?.AbsoluteUri))
            .Select(group => group.First());
        return InferMissingEnds(unique);
    }

    private static IReadOnlyList<GuideProgram> InferMissingEnds(IEnumerable<GuideProgram> entries)
    {
        var ordered = entries.OrderBy(item => item.StartMillis).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray();
        for (var index = 0; index + 1 < ordered.Length; index++)
        {
            if (ordered[index].EndMillis is null && ordered[index + 1].StartMillis >= ordered[index].StartMillis)
            {
                ordered[index] = ordered[index] with { EndMillis = ordered[index + 1].StartMillis };
            }
        }

        return ordered;
    }

    private static long? ParseIsoMillis(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var parsed) ||
            !Regex.IsMatch(value.Trim(), "(?:Z|[+-][0-9]{2}:[0-9]{2})$", RegexOptions.IgnoreCase))
        {
            return null;
        }

        return parsed.ToUnixTimeMilliseconds();
    }

    private static long? LocalMillis(DateOnly date, int hour, int minute)
    {
        if (hour is < 0 or > 23 || minute is < 0 or > 59)
        {
            return null;
        }

        var local = DateTime.SpecifyKind(date.ToDateTime(new TimeOnly(hour, minute)), DateTimeKind.Unspecified);
        if (PragueTimeZone.IsInvalidTime(local))
        {
            return null;
        }

        return new DateTimeOffset(local, PragueTimeZone.GetUtcOffset(local)).ToUnixTimeMilliseconds();
    }

    private static (int Hour, int Minute)? ParseClock(string? value)
    {
        var match = Clock().Match(value ?? string.Empty);
        if (!match.Success ||
            !int.TryParse(match.Groups[1].Value, out var hour) ||
            !int.TryParse(match.Groups[2].Value, out var minute) ||
            hour is < 0 or > 23 || minute is < 0 or > 59)
        {
            return null;
        }

        return (hour, minute);
    }

    private static long? ParseCtDuration(string? value)
    {
        var parts = (value ?? string.Empty).Trim().Split(':');
        return parts.Length == 2 &&
               int.TryParse(parts[0], out var minutes) && minutes >= 0 &&
               int.TryParse(parts[1], out var seconds) && seconds is >= 0 and < 60
            ? (minutes * 60L + seconds) * 1000L
            : null;
    }

    private static long? ParseCtWebDuration(string value)
    {
        var colon = CtColonDuration().Match(value);
        if (colon.Success)
        {
            var hours = string.IsNullOrEmpty(colon.Groups[1].Value) ? 0 : int.Parse(colon.Groups[1].Value, CultureInfo.InvariantCulture);
            var minutes = int.Parse(colon.Groups[2].Value, CultureInfo.InvariantCulture);
            var seconds = int.Parse(colon.Groups[3].Value, CultureInfo.InvariantCulture);
            if (minutes < 60 && seconds < 60)
            {
                return (hours * 3600L + minutes * 60L + seconds) * 1000L;
            }
        }

        var text = CtTextDuration().Match(value);
        if (!text.Success || string.IsNullOrWhiteSpace(text.Value))
        {
            return null;
        }

        var values = text.Groups.Cast<Group>().Skip(1)
            .Select(group => string.IsNullOrEmpty(group.Value) ? 0 : int.Parse(group.Value, CultureInfo.InvariantCulture))
            .ToArray();
        var total = values[0] * 3600L + values[1] * 60L + values[2];
        return total > 0 ? total * 1000L : null;
    }

    private static string CombineCtTitle(string baseTitle, string episode, string part)
    {
        var title = baseTitle;
        if (episode.Length > 0 && !baseTitle.Contains(episode, StringComparison.OrdinalIgnoreCase))
        {
            title += episode.StartsWith('(') ? $" {episode}" : $" ({episode})";
        }

        if (part.Length > 0 &&
            !baseTitle.Contains(part, StringComparison.OrdinalIgnoreCase) &&
            !episode.Contains(part, StringComparison.OrdinalIgnoreCase))
        {
            title += $" – {part}";
        }

        return title;
    }

    private static string StableId(string prefix, params object?[] parts)
    {
        var value = string.Join('\x1f', parts.Select(part => part switch
        {
            null => string.Empty,
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => part.ToString() ?? string.Empty,
        }));
        ulong hash = 0xcbf29ce484222325;
        foreach (var character in value)
        {
            hash ^= character;
            hash = unchecked(hash * 0x100000001b3);
        }

        return $"{prefix}:{hash:x}";
    }

    private static string Clean(string? value) => Whitespace().Replace((value ?? string.Empty).Replace('\u00a0', ' '), " ").Trim();

    private static string HtmlText(string? value) => Clean(WebUtility.HtmlDecode(HtmlTag().Replace(value ?? string.Empty, " ")));

    private static Uri? HttpsUri(string? value, Uri? baseUri = null)
    {
        value = WebUtility.HtmlDecode(value ?? string.Empty).Trim().Replace(" ", "%20", StringComparison.Ordinal);
        if (value.Length == 0 || !Uri.TryCreate(baseUri, value, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        return uri;
    }

    private static string? DescendantText(XElement? element, string localName) =>
        element?.DescendantsAndSelf().FirstOrDefault(item => item.Name.LocalName == localName)?.Value;

    private static string? Text(JsonElement value, string propertyName) =>
        value.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(property.GetString())
            ? property.GetString()!.Trim()
            : null;

    private static string? OptionalText(JsonElement value, string propertyName) =>
        value.ValueKind == JsonValueKind.Object ? Text(value, propertyName) : null;

    private static string? NumberOrText(JsonElement value, string propertyName)
    {
        if (!value.TryGetProperty(propertyName, out var property))
        {
            return null;
        }

        return property.ValueKind switch
        {
            JsonValueKind.Number when property.TryGetInt64(out var number) => number.ToString(CultureInfo.InvariantCulture),
            JsonValueKind.String => Clean(property.GetString()),
            _ => null,
        };
    }

    private static void RequireObject(JsonElement value, string source)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{source} root must be an object.");
        }
    }

    private static TimeZoneInfo ResolvePragueTimeZone()
    {
        foreach (var identifier in new[] { "Europe/Prague", "Central Europe Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(identifier);
            }
            catch (TimeZoneNotFoundException)
            {
                // Try the platform-specific alternative.
            }
        }

        throw new TimeZoneNotFoundException("Europe/Prague time zone is unavailable.");
    }

    private sealed record HtmlElement(string Attributes, string Body, int Start, int End);

    private static HtmlElement? ElementByClass(string html, Regex expression, string className)
    {
        foreach (Match match in expression.Matches(html))
        {
            if (ClassTokens(match.Groups[1].Value).Contains(className))
            {
                return new HtmlElement(match.Groups[1].Value, match.Groups[2].Value, match.Index, match.Index + match.Length);
            }
        }

        return null;
    }

    private static HashSet<string> ClassTokens(string attributes) =>
        new((HtmlAttribute(attributes, "class") ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

    private static string? HtmlAttribute(string attributes, string name)
    {
        var quoted = Regex.Match(
            attributes,
            $"(?:^|\\s){Regex.Escape(name)}\\s*=\\s*(['\\\"])(.*?)\\1",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (quoted.Success)
        {
            return WebUtility.HtmlDecode(quoted.Groups[2].Value).Trim();
        }

        var unquoted = Regex.Match(
            attributes,
            $"(?:^|\\s){Regex.Escape(name)}\\s*=\\s*([^\\s\\\"'=<>`]+)",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        return unquoted.Success ? WebUtility.HtmlDecode(unquoted.Groups[1].Value).Trim() : null;
    }

    [GeneratedRegex(@"^\s*(\d{1,2})[:.](\d{2})\s*$")]
    private static partial Regex Clock();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"<[^>]*>", RegexOptions.Singleline)]
    private static partial Regex HtmlTag();

    [GeneratedRegex("""<div\b[^>]*\bclass\s*=\s*['"][^'"]*\bporady\b[^'"]*['"][^>]*>""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SmsProgramsStart();

    [GeneratedRegex("""<div\b[^>]*\bclass\s*=\s*['"][^'"]*\bpredchozi_porady\b""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SmsProgramsEnd();

    [GeneratedRegex("""<a\b([^>]*\bclass\s*=\s*['"][^'"]*\bnazev\b[^'"]*['"][^>]*)>(.*?)</a>""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SmsAnchor();

    [GeneratedRegex("""\bhref\s*=\s*(['"])(.*?)\1""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SmsHref();

    [GeneratedRegex(@"<span\b[^>]*>\s*(\d{1,2})[.:](\d{2})\s*</span>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SmsTime();

    [GeneratedRegex("""<div\b(?![^>]*\bclass\s*=\s*['"][^'"]*\bdetail\b)[^>]*>(.*?)<div\b[^>]*\bclass\s*=\s*['"][^'"]*\bztr\b""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SmsTitle();

    [GeneratedRegex("""<div\b[^>]*\bclass\s*=\s*['"][^'"]*\bdetail\b[^'"]*['"][^>]*>(.*?)<div\b[^>]*\bclass\s*=\s*['"][^'"]*\bztr\b""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SmsDetail();

    [GeneratedRegex(@"/(\d{6,})(?=[-/]|$)")]
    private static partial Regex SmsNumericId();

    [GeneratedRegex(@"<(?:div|section)\b([^>]*)>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex CtTagStart();

    [GeneratedRegex(@"<li\b([^>]*)>(.*?)</li\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex CtListItem();

    [GeneratedRegex(@"<a\b([^>]*)>(.*?)</a\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex CtAnchor();

    [GeneratedRegex(@"<span\b([^>]*)>(.*?)</span\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex CtSpan();

    [GeneratedRegex(@"<h5\b[^>]*>(.*?)</h5\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex CtHeading5();

    [GeneratedRegex(@"<p\b[^>]*>(.*?)</p\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex CtParagraph();

    [GeneratedRegex(@"^\s*(?:(\d+):)?(\d{1,3}):(\d{2})\s*$")]
    private static partial Regex CtColonDuration();

    [GeneratedRegex(@"(?i)(?:(\d+)\s*(?:hod(?:in(?:a|y)?)?|h)\b)?\s*(?:(\d+)\s*(?:minut(?:a|y)?|min)\b)?\s*(?:(\d+)\s*(?:sekund(?:a|y)?|s)\b)?")]
    private static partial Regex CtTextDuration();
}
