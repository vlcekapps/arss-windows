using System.Globalization;
using System.Net;
using System.Text;
using ARSS.Core.Storage;

namespace ARSS.Core.Monitoring;

/// <summary>Voice-only preferences and plain text; no notification permission or UI dependency.</summary>
public static class VoiceNotificationPolicy
{
    public const int MaximumFeedTitleLength = 160;
    public const int MaximumItemTitleLength = 512;
    private const int MaximumInputLength = 16 * 1024;

    public static int Interval(AppSettings settings, MonitorKind kind) =>
        AppSettings.NormalizeCheckInterval(kind switch
        {
            MonitorKind.Rss => settings.RssVoiceCheckIntervalMinutes,
            MonitorKind.Podcast => settings.PodcastVoiceCheckIntervalMinutes,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        });

    public static string Generation(AppSettings settings, MonitorKind kind) =>
        AppSettings.NormalizeVoiceGeneration(kind switch
        {
            MonitorKind.Rss => settings.RssVoiceGeneration,
            MonitorKind.Podcast => settings.PodcastVoiceGeneration,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        });

    /// <summary>Adapt the existing scheduler without changing the persisted ordinary preferences.</summary>
    public static AppSettings ToMonitoringSettings(AppSettings settings) => settings with
    {
        RssCheckIntervalMinutes = Interval(settings, MonitorKind.Rss),
        PodcastCheckIntervalMinutes = Interval(settings, MonitorKind.Podcast),
        BackgroundChecksEnabled = settings.VoiceBackgroundChecksEnabled,
    };

    public static string Format(MonitorKind kind, string? feedTitle, string? itemTitle, string? language)
    {
        var czech = string.Equals(language, "cs", StringComparison.OrdinalIgnoreCase) ||
            (language?.StartsWith("cs-", StringComparison.OrdinalIgnoreCase) ?? false);
        var verb = kind switch
        {
            MonitorKind.Rss => czech ? "informuje" : "reports",
            MonitorKind.Podcast => czech ? "vydává" : "releases",
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        var feed = PlainTitle(feedTitle, MaximumFeedTitleLength);
        var title = PlainTitle(itemTitle, MaximumItemTitleLength);
        if (feed.Length == 0) feed = kind == MonitorKind.Podcast ? "Podcast" : czech ? "RSS kanál" : "RSS feed";
        if (title.Length == 0) title = kind == MonitorKind.Podcast
            ? czech ? "Nová epizoda" : "New episode"
            : czech ? "Nový článek" : "New article";
        return $"{feed} {verb}. {title}";
    }

    private static string PlainTitle(string? value, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        value = value[..Math.Min(value.Length, MaximumInputLength)];
        for (var pass = 0; pass < 2; pass++) value = WebUtility.HtmlDecode(value);

        var text = new StringBuilder();
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] == '<' && index + 1 < value.Length &&
                (char.IsLetter(value[index + 1]) || value[index + 1] is '/' or '!' or '?'))
            {
                var end = value.IndexOf('>', index + 1);
                if (end >= 0)
                {
                    text.Append(' ');
                    index = end;
                    continue;
                }
            }
            text.Append(value[index]);
        }

        var result = new StringBuilder();
        var pendingSpace = false;
        foreach (var rune in text.ToString().EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || Rune.GetUnicodeCategory(rune) is
                UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate)
            {
                pendingSpace = result.Length > 0;
                continue;
            }
            var required = rune.Utf16SequenceLength + (pendingSpace ? 1 : 0);
            if (result.Length + required > maximumLength)
            {
                if (result.Length < maximumLength) result.Append('…');
                break;
            }
            if (pendingSpace) result.Append(' ');
            result.Append(rune);
            pendingSpace = false;
        }
        return result.ToString();
    }
}
