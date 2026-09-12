using System.Xml;
using ARSS.Core.Infrastructure;

namespace ARSS.Core.Directories;

public sealed class RssDirectory
{
    private const long MaximumCatalogCharacters = 1024 * 1024;

    private RssDirectory(IReadOnlyList<DirectoryEntry> entries, int maximumResults)
    {
        Entries = entries;
        MaximumResults = maximumResults;
    }

    public IReadOnlyList<DirectoryEntry> Entries { get; }

    public int MaximumResults { get; }

    public static RssDirectory LoadFromContract(
        string? contractRoot = null,
        bool verifyIntegrity = true,
        int maximumResults = DirectorySearch.MaximumResults)
    {
        contractRoot ??= ContractIntegrity.DefaultRoot;
        if (verifyIntegrity)
        {
            ContractIntegrity.VerifyPinnedSnapshot(contractRoot);
        }

        var path = Path.Combine(contractRoot, "catalogs", "rss_directory.opml");
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.SequentialScan);
        return Load(stream, maximumResults);
    }

    public static RssDirectory Load(
        Stream stream,
        int maximumResults = DirectorySearch.MaximumResults)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead)
        {
            throw new ArgumentException("The RSS directory stream must be readable.", nameof(stream));
        }

        if (maximumResults <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumResults),
                maximumResults,
                "The maximum result count must be positive.");
        }

        try
        {
            return new RssDirectory(ReadEntries(stream), maximumResults);
        }
        catch (XmlException error)
        {
            throw new InvalidDataException("The RSS directory OPML is invalid.", error);
        }
    }

    public IReadOnlyList<DirectoryEntry> Search(string query) =>
        DirectorySearch.SearchRss(query, Entries, MaximumResults);

    private static IReadOnlyList<DirectoryEntry> ReadEntries(Stream stream)
    {
        var settings = new XmlReaderSettings
        {
            Async = false,
            CloseInput = false,
            DtdProcessing = DtdProcessing.Prohibit,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersFromEntities = 0,
            MaxCharactersInDocument = MaximumCatalogCharacters,
            XmlResolver = null,
        };

        using var reader = XmlReader.Create(stream, settings);
        if (reader.MoveToContent() != XmlNodeType.Element ||
            !reader.LocalName.Equals("opml", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The RSS directory root element must be OPML.");
        }

        var entries = new List<DirectoryEntry>();
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element ||
                !reader.LocalName.Equals("outline", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var rawUrl = reader.GetAttribute("xmlUrl")?.Trim();
            if (!TryCreateWebUri(rawUrl, out var url))
            {
                continue;
            }

            var title = FirstNonBlank(
                reader.GetAttribute("title"),
                reader.GetAttribute("text"),
                url.Host,
                url.AbsoluteUri);
            entries.Add(new DirectoryEntry(title, url));
        }

        return entries.AsReadOnly();
    }

    private static bool TryCreateWebUri(string? value, out Uri url)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var candidate) &&
            (candidate.Scheme == Uri.UriSchemeHttp || candidate.Scheme == Uri.UriSchemeHttps) &&
            !string.IsNullOrEmpty(candidate.Host) &&
            string.IsNullOrEmpty(candidate.UserInfo))
        {
            url = candidate;
            return true;
        }

        url = null!;
        return false;
    }

    private static string FirstNonBlank(params string?[] values) =>
        values.First(value => !string.IsNullOrWhiteSpace(value))!.Trim();
}
