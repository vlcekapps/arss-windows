using ARSS.Core.Storage;

namespace ARSS.Core.Tests;

public sealed class PreferencesTests
{
    [Fact]
    public void NewPreferencesHaveSafeOptInDefaults()
    {
        var settings = new AppSettings();
        Assert.False(settings.BackgroundChecksEnabled);
        Assert.True(settings.ShowArticleDates);
        Assert.True(settings.ShowEpisodeDates);
        Assert.True(settings.FilterBeforeList);
        Assert.Null(settings.DefaultRssFeedUrl);
        Assert.Equal(1.0, settings.PodcastPlaybackRate);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///c:/secret")]
    [InlineData("https://user:password@example.org/feed")]
    public void RejectsUnsafeDefaultFeedUrls(string value) =>
        Assert.Null(new AppSettings(DefaultRssFeedUrl: value).NormalizeCheckIntervals().DefaultRssFeedUrl);

    [Fact]
    public void NormalizesUnknownPreferencesIndependently()
    {
        var normalized = new AppSettings(Language: "xx", PodcastPlaybackRate: double.NaN,
            RssNotificationSound: "invalid", PodcastNotificationSound: "silent",
            RssCheckIntervalMinutes: 5).NormalizeCheckIntervals();
        Assert.Equal("system", normalized.Language);
        Assert.Equal(1.0, normalized.PodcastPlaybackRate);
        Assert.Equal("system", normalized.RssNotificationSound);
        Assert.Equal("silent", normalized.PodcastNotificationSound);
        Assert.Equal(5, normalized.RssCheckIntervalMinutes);
    }

    [Fact]
    public void RequiredStationIdsCannotRemainNull()
    {
        var settings = new AppSettings(TelevisionStationId: null!, RadioStationId: null!, GuideMedium: null!).NormalizeCheckIntervals();
        Assert.Equal("tv.ct1", settings.TelevisionStationId);
        Assert.Equal("radio.radiozurnal", settings.RadioStationId);
        Assert.Equal("television", settings.GuideMedium);
        Assert.Null(settings.DefaultRssFeedUrl);
    }

    [Fact]
    public void CorruptPreferenceDoesNotResetValidSettings()
    {
        var directory = Path.Combine(Path.GetTempPath(), "arss-preferences-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AppSettingsStore(directory);
            File.WriteAllText(Path.Combine(directory, "settings.json"), """
                {"Language":"cs","DefaultFeedsInitialized":true,"BackgroundChecksEnabled":"yes",
                 "ShowArticleDates":false,"ShowEpisodeDates":null,"PodcastPlaybackRate":{},
                 "RssNotificationSound":[],"PodcastNotificationSound":"mail","RssCheckIntervalMinutes":5}
                """);
            var loaded = store.Load();
            Assert.Equal("cs", loaded.Language);
            Assert.True(loaded.DefaultFeedsInitialized);
            Assert.False(loaded.BackgroundChecksEnabled);
            Assert.False(loaded.ShowArticleDates);
            Assert.True(loaded.ShowEpisodeDates);
            Assert.Equal(1.0, loaded.PodcastPlaybackRate);
            Assert.Equal("system", loaded.RssNotificationSound);
            Assert.Equal("mail", loaded.PodcastNotificationSound);
            Assert.Equal(5, loaded.RssCheckIntervalMinutes);
            store.Update(settings => settings with { FilterBeforeList = false });
            Assert.False(store.Load().FilterBeforeList);
            Assert.True(store.Load().DefaultFeedsInitialized);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
