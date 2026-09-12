using System.Globalization;
using System.Text;
using ARSS.Core.Monitoring;
using ARSS.Core.Storage;

namespace ARSS.Core.Tests;

public sealed class VoiceNotificationPolicyTests
{
    [Fact]
    public void VoiceDefaultsOffAndNeverInheritsOrdinaryChecks()
    {
        var settings = new AppSettings(RssCheckIntervalMinutes: 1, PodcastCheckIntervalMinutes: 5,
            BackgroundChecksEnabled: true);
        Assert.Equal(0, VoiceNotificationPolicy.Interval(settings, MonitorKind.Rss));
        Assert.Equal(0, VoiceNotificationPolicy.Interval(settings, MonitorKind.Podcast));
        Assert.False(settings.VoiceBackgroundChecksEnabled);
        Assert.Equal(string.Empty, VoiceNotificationPolicy.Generation(settings, MonitorKind.Rss));
        var mapped = VoiceNotificationPolicy.ToMonitoringSettings(settings);
        Assert.Equal(0, mapped.RssCheckIntervalMinutes);
        Assert.Equal(0, mapped.PodcastCheckIntervalMinutes);
        Assert.False(mapped.BackgroundChecksEnabled);
        Assert.Equal(1, settings.RssCheckIntervalMinutes);
    }

    [Theory]
    [InlineData(1)] [InlineData(5)] [InlineData(10)] [InlineData(15)] [InlineData(30)]
    [InlineData(45)] [InlineData(60)] [InlineData(180)] [InlineData(360)] [InlineData(720)]
    public void VoiceUsesOwnIndependentIntervals(int minutes)
    {
        var settings = new AppSettings(RssVoiceCheckIntervalMinutes: minutes,
            PodcastVoiceCheckIntervalMinutes: 720, VoiceBackgroundChecksEnabled: true);
        var mapped = VoiceNotificationPolicy.ToMonitoringSettings(settings);
        Assert.Equal(minutes, mapped.RssCheckIntervalMinutes);
        Assert.Equal(720, mapped.PodcastCheckIntervalMinutes);
        Assert.True(mapped.BackgroundChecksEnabled);
        Assert.Equal(0, settings.RssCheckIntervalMinutes);
        Assert.False(settings.BackgroundChecksEnabled);
    }

    [Theory]
    [InlineData(MonitorKind.Rss, "tn.cz", "Titulek článku", "cs", "tn.cz informuje. Titulek článku")]
    [InlineData(MonitorKind.Podcast, "Srdce", "Nová epizoda", "cs-CZ", "Srdce vydává. Nová epizoda")]
    [InlineData(MonitorKind.Rss, "BBC", "News headline", "en", "BBC reports. News headline")]
    [InlineData(MonitorKind.Podcast, "My podcast", "New episode", "en-US", "My podcast releases. New episode")]
    public void AnnouncementContainsOnlyFeedAndHeadline(MonitorKind kind, string feed, string title, string language, string expected) =>
        Assert.Equal(expected, VoiceNotificationPolicy.Format(kind, feed, title, language));

    [Fact]
    public void FormattingDecodesHtmlAndRemovesControlAndBidiFormatting()
    {
        var text = VoiceNotificationPolicy.Format(MonitorKind.Rss, " <b>tn.cz</b> ",
            "&lt;b&gt;Titulek&lt;/b&gt; &amp; zpráva\n\t\u202etext\u0000", "cs");
        Assert.Equal("tn.cz informuje. Titulek & zpráva text", text);
        Assert.DoesNotContain(text.EnumerateRunes(), rune => Rune.GetUnicodeCategory(rune) is
            UnicodeCategory.Control or UnicodeCategory.Format);
    }

    [Fact]
    public void FormattingPreservesLiteralComparisonsAndNeverSplitsUnicodePair()
    {
        Assert.Equal("Feed reports. 2 < 3", VoiceNotificationPolicy.Format(MonitorKind.Rss, "Feed", "2 < 3", "en"));
        var longTitle = string.Concat(Enumerable.Repeat("😀", 10_000));
        var text = VoiceNotificationPolicy.Format(MonitorKind.Podcast, new string('a', 20_000), longTitle, "en");
        Assert.True(text.Length <= VoiceNotificationPolicy.MaximumFeedTitleLength + VoiceNotificationPolicy.MaximumItemTitleLength + " releases. ".Length);
        Assert.DoesNotContain('\ufffd', text);
        Assert.Equal(text, Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text)));
    }

    [Theory]
    [InlineData(MonitorKind.Rss, "cs", "RSS kanál informuje. Nový článek")]
    [InlineData(MonitorKind.Podcast, "en", "Podcast releases. New episode")]
    public void MissingTitlesHaveLocalizedPlainTextFallbacks(MonitorKind kind, string language, string expected) =>
        Assert.Equal(expected, VoiceNotificationPolicy.Format(kind, null, "<br>", language));

    [Fact]
    public void UnsupportedIntervalsAndInvalidGenerationCannotReachStoragePaths()
    {
        var settings = new AppSettings(RssVoiceCheckIntervalMinutes: 2, RssVoiceGeneration: "../old");
        Assert.Equal(0, VoiceNotificationPolicy.Interval(settings, MonitorKind.Rss));
        Assert.Equal(string.Empty, VoiceNotificationPolicy.Generation(settings, MonitorKind.Rss));
        Assert.Equal("b0428c835cae45e483bde8f8eeb9aa6e", AppSettings.NormalizeVoiceGeneration("{B0428C83-5CAE-45E4-83BD-E8F8EEB9AA6E}"));
        Assert.Equal(string.Empty, AppSettings.NormalizeVoiceGeneration(Guid.Empty.ToString()));
    }
}
