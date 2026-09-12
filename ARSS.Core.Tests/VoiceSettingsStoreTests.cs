using ARSS.Core.Storage;

namespace ARSS.Core.Tests;

public sealed class VoiceSettingsStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"arss-voice-settings-{Guid.NewGuid():N}");

    [Fact]
    public void ExistingSettingsLoadWithVoiceOffWithoutWritingTheFile()
    {
        var store = new AppSettingsStore(_directory);
        const string json = """{"Language":"cs","DefaultFeedsInitialized":true,"RssCheckIntervalMinutes":5,"BackgroundChecksEnabled":true} """;
        var path = Path.Combine(_directory, "settings.json");
        File.WriteAllText(path, json);
        var settings = store.Load();
        Assert.Equal(0, settings.RssVoiceCheckIntervalMinutes);
        Assert.Equal(0, settings.PodcastVoiceCheckIntervalMinutes);
        Assert.False(settings.VoiceBackgroundChecksEnabled);
        Assert.Equal(string.Empty, settings.RssVoiceGeneration);
        Assert.Equal(json, File.ReadAllText(path));
    }

    [Fact]
    public void FirstEnableAndReenableStartFreshSeparateGenerations()
    {
        var store = new AppSettingsStore(_directory);
        store.Save(new AppSettings(Language: "cs", DefaultFeedsInitialized: true,
            RssCheckIntervalMinutes: 5, PodcastCheckIntervalMinutes: 720, BackgroundChecksEnabled: true));
        var first = store.Update(settings => settings with { RssVoiceCheckIntervalMinutes = 1 });
        Assert.True(Guid.TryParseExact(first.RssVoiceGeneration, "N", out _));
        Assert.Equal(string.Empty, first.PodcastVoiceGeneration);
        Assert.Equal(first, store.Load());
        var both = store.Update(settings => settings with { PodcastVoiceCheckIntervalMinutes = 10 });
        Assert.Equal(first.RssVoiceGeneration, both.RssVoiceGeneration);
        Assert.True(Guid.TryParseExact(both.PodcastVoiceGeneration, "N", out _));
        Assert.NotEqual(both.RssVoiceGeneration, both.PodcastVoiceGeneration);
        var changedInterval = store.Update(settings => settings with { RssVoiceCheckIntervalMinutes = 5 });
        Assert.Equal(first.RssVoiceGeneration, changedInterval.RssVoiceGeneration);
        var disabled = store.Update(settings => settings with { RssVoiceCheckIntervalMinutes = 0 });
        Assert.Equal(string.Empty, disabled.RssVoiceGeneration);
        var enabledAgain = store.Update(settings => settings with { RssVoiceCheckIntervalMinutes = 1 });
        Assert.NotEqual(first.RssVoiceGeneration, enabledAgain.RssVoiceGeneration);
        Assert.Equal(both.PodcastVoiceGeneration, enabledAgain.PodcastVoiceGeneration);
        Assert.Equal(5, enabledAgain.RssCheckIntervalMinutes);
        Assert.Equal(720, enabledAgain.PodcastCheckIntervalMinutes);
        Assert.True(enabledAgain.BackgroundChecksEnabled);
        Assert.Equal("cs", enabledAgain.Language);
        Assert.True(enabledAgain.DefaultFeedsInitialized);
    }

    [Fact]
    public void SaveAlsoOwnsGenerationsAndNormalUpdatesCannotResetThem()
    {
        var store = new AppSettingsStore(_directory);
        store.Save(new AppSettings(RssVoiceCheckIntervalMinutes: 1, RssVoiceGeneration: Guid.NewGuid().ToString("N")));
        var first = store.Load();
        Assert.True(Guid.TryParseExact(first.RssVoiceGeneration, "N", out _));
        store.Save(first with { Language = "en", RssVoiceGeneration = "malformed", PodcastVoiceCheckIntervalMinutes = 5 });
        var afterSave = store.Load();
        Assert.Equal(first.RssVoiceGeneration, afterSave.RssVoiceGeneration);
        Assert.True(Guid.TryParseExact(afterSave.PodcastVoiceGeneration, "N", out _));
        store.Save(afterSave with { RssVoiceCheckIntervalMinutes = 0 });
        store.Save(afterSave);
        Assert.NotEqual(first.RssVoiceGeneration, store.Load().RssVoiceGeneration);
        Assert.Equal(afterSave.PodcastVoiceGeneration, store.Load().PodcastVoiceGeneration);
        Assert.Empty(Directory.EnumerateFiles(_directory, "settings.json.tmp-*"));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("4")]
    [InlineData("\"../unsafe\"")]
    [InlineData("{}")]
    public void DamagedVoiceFieldsDoNotResetOtherPreferences(string generation)
    {
        var store = new AppSettingsStore(_directory);
        File.WriteAllText(Path.Combine(_directory, "settings.json"),
            "{\"Language\":\"cs\",\"DefaultFeedsInitialized\":true,\"RssCheckIntervalMinutes\":5," +
            "\"RssVoiceCheckIntervalMinutes\":\"one\",\"PodcastVoiceCheckIntervalMinutes\":1," +
            $"\"PodcastVoiceGeneration\":{generation},\"VoiceBackgroundChecksEnabled\":{{}}}}");
        var loaded = store.Load();
        Assert.Equal("cs", loaded.Language);
        Assert.True(loaded.DefaultFeedsInitialized);
        Assert.Equal(5, loaded.RssCheckIntervalMinutes);
        Assert.Equal(0, loaded.RssVoiceCheckIntervalMinutes);
        Assert.Equal(1, loaded.PodcastVoiceCheckIntervalMinutes);
        Assert.Equal(string.Empty, loaded.PodcastVoiceGeneration);
        Assert.False(loaded.VoiceBackgroundChecksEnabled);
        var repaired = store.Update(settings => settings);
        Assert.True(Guid.TryParseExact(repaired.PodcastVoiceGeneration, "N", out _));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
