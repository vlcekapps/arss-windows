using System.Globalization;
using System.Text;

namespace ARSS.Core.Directories;

public static class DirectorySearch
{
    public const int MaximumResults = 60;

    public static string Normalize(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var decomposed = value.Normalize(NormalizationForm.FormKD);
        var normalized = new StringBuilder(decomposed.Length);
        var pendingSpace = false;
        foreach (var rune in decomposed.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.NonSpacingMark or
                UnicodeCategory.SpacingCombiningMark or
                UnicodeCategory.EnclosingMark)
            {
                continue;
            }

            if (!IsLetterOrNumber(category))
            {
                pendingSpace = normalized.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                normalized.Append(' ');
                pendingSpace = false;
            }

            AppendCaseFolded(normalized, rune);
        }

        return normalized.ToString();
    }

    public static bool Matches(string query, params string[] searchableValues)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(searchableValues);

        var normalizedQuery = Normalize(query);
        if (normalizedQuery.Length == 0)
        {
            return true;
        }

        var searchable = Normalize(string.Join(' ', searchableValues));
        if (searchable.Contains(normalizedQuery, StringComparison.Ordinal))
        {
            return true;
        }

        var words = searchable.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return normalizedQuery
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(term => words.Any(word => word.StartsWith(term, StringComparison.Ordinal)));
    }

    public static IReadOnlyList<DirectoryEntry> SearchRss(
        string query,
        IEnumerable<DirectoryEntry> entries,
        int maximumResults = MaximumResults)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(entries);
        if (maximumResults <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumResults),
                maximumResults,
                "The maximum result count must be positive.");
        }

        if (Normalize(query).Length == 0)
        {
            return Array.Empty<DirectoryEntry>();
        }

        var results = new List<DirectoryEntry>();
        var knownUrls = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!Matches(query, entry.Title, entry.Url.AbsoluteUri) ||
                !knownUrls.Add(entry.Url.AbsoluteUri))
            {
                continue;
            }

            results.Add(entry);
            if (results.Count == maximumResults)
            {
                break;
            }
        }

        return results;
    }

    private static bool IsLetterOrNumber(UnicodeCategory category) => category is
        UnicodeCategory.UppercaseLetter or
        UnicodeCategory.LowercaseLetter or
        UnicodeCategory.TitlecaseLetter or
        UnicodeCategory.ModifierLetter or
        UnicodeCategory.OtherLetter or
        UnicodeCategory.DecimalDigitNumber or
        UnicodeCategory.LetterNumber or
        UnicodeCategory.OtherNumber;

    private static void AppendCaseFolded(StringBuilder target, Rune rune)
    {
        // NFKD handles compatibility ligatures. These remaining expansions and
        // equivalences are the common multi-character/default case-fold cases
        // which invariant lower-casing alone cannot represent.
        switch (rune.Value)
        {
            case 0x00DF: // LATIN SMALL LETTER SHARP S
            case 0x1E9E: // LATIN CAPITAL LETTER SHARP S
                target.Append("ss");
                return;
            case 0x03C2: // GREEK SMALL LETTER FINAL SIGMA
                target.Append('\u03C3');
                return;
            default:
                target.Append(Rune.ToLowerInvariant(rune).ToString());
                return;
        }
    }
}
