using System.Text.Json;
using ARSS.Core.Storage;

namespace ARSS.Core.Tests;

public sealed class AppSettingsStoreTests
{
    [Fact]
    public void CheckIntervalsHaveTheCompleteIndependentDefaultContract()
    {
        Assert.Equal(
            [0, 1, 5, 10, 15, 30, 45, 60, 180, 360, 720],
            AppSettings.SupportedCheckIntervalMinutes);

        var settings = new AppSettings();
        Assert.Equal(AppSettings.CheckManually, settings.RssCheckIntervalMinutes);
        Assert.Equal(AppSettings.CheckManually, settings.PodcastCheckIntervalMinutes);
    }

    [Fact]
    public void CheckIntervalsRoundTripWithoutChangingExistingSettings()
    {
        WithTemporaryStore((directory, store) =>
        {
            var expected = new AppSettings(
                Language: "cs",
                GuideMedium: "radio",
                TelevisionStationId: "tv.ct2",
                RadioStationId: "radio.d-dur",
                DefaultFeedsInitialized: true,
                RssCheckIntervalMinutes: 5,
                PodcastCheckIntervalMinutes: 180);

            store.Save(expected);

            Assert.Equal(expected, store.Load());
            Assert.Empty(Directory.EnumerateFiles(directory, "settings.json.tmp-*"));
        });
    }

    [Fact]
    public void UnsupportedIntervalsLoadAsManualWithoutLosingExistingSettings()
    {
        WithTemporaryStore((directory, store) =>
        {
            File.WriteAllText(
                Path.Combine(directory, "settings.json"),
                """
                {
                  "Language": "cs",
                  "GuideMedium": "radio",
                  "TelevisionStationId": "tv.ct2",
                  "RadioStationId": "radio.d-dur",
                  "DefaultFeedsInitialized": true,
                  "RssCheckIntervalMinutes": 2,
                  "PodcastCheckIntervalMinutes": 1440
                }
                """);

            var settings = store.Load();

            Assert.Equal("cs", settings.Language);
            Assert.Equal("radio", settings.GuideMedium);
            Assert.Equal("tv.ct2", settings.TelevisionStationId);
            Assert.Equal("radio.d-dur", settings.RadioStationId);
            Assert.True(settings.DefaultFeedsInitialized);
            Assert.Equal(AppSettings.CheckManually, settings.RssCheckIntervalMinutes);
            Assert.Equal(AppSettings.CheckManually, settings.PodcastCheckIntervalMinutes);
        });
    }

    [Fact]
    public void DamagedIntervalValuesLoadAsManualWithoutLosingExistingSettings()
    {
        WithTemporaryStore((directory, store) =>
        {
            File.WriteAllText(
                Path.Combine(directory, "settings.json"),
                """
                {
                  "Language": "en",
                  "GuideMedium": "television",
                  "TelevisionStationId": "tv.ct1",
                  "RadioStationId": "radio.radiozurnal",
                  "DefaultFeedsInitialized": true,
                  "RssCheckIntervalMinutes": "five",
                  "PodcastCheckIntervalMinutes": { "minutes": 30 }
                }
                """);

            var settings = store.Load();

            Assert.Equal("en", settings.Language);
            Assert.True(settings.DefaultFeedsInitialized);
            Assert.Equal(AppSettings.CheckManually, settings.RssCheckIntervalMinutes);
            Assert.Equal(AppSettings.CheckManually, settings.PodcastCheckIntervalMinutes);
        });
    }

    [Fact]
    public void SaveNormalizesUnsupportedIntervalsBeforeAtomicReplacement()
    {
        WithTemporaryStore((directory, store) =>
        {
            store.Save(new AppSettings(
                Language: "cs",
                RssCheckIntervalMinutes: -1,
                PodcastCheckIntervalMinutes: int.MaxValue));

            var settings = store.Load();
            Assert.Equal("cs", settings.Language);
            Assert.Equal(AppSettings.CheckManually, settings.RssCheckIntervalMinutes);
            Assert.Equal(AppSettings.CheckManually, settings.PodcastCheckIntervalMinutes);

            using var document = JsonDocument.Parse(
                File.ReadAllBytes(Path.Combine(directory, "settings.json")));
            Assert.Equal(
                AppSettings.CheckManually,
                document.RootElement.GetProperty("RssCheckIntervalMinutes").GetInt32());
            Assert.Equal(
                AppSettings.CheckManually,
                document.RootElement.GetProperty("PodcastCheckIntervalMinutes").GetInt32());
            Assert.Empty(Directory.EnumerateFiles(directory, "settings.json.tmp-*"));
        });
    }

    [Fact]
    public void UpdateMergesIndependentChangesFromTheLatestPersistedSettings()
    {
        WithTemporaryStore((directory, firstStore) =>
        {
            var secondStore = new AppSettingsStore(directory);
            firstStore.Save(new AppSettings(
                Language: "cs",
                GuideMedium: "radio",
                TelevisionStationId: "tv.ct2",
                RadioStationId: "radio.d-dur",
                DefaultFeedsInitialized: true));

            var firstUpdate = firstStore.Update(settings => settings with
            {
                RssCheckIntervalMinutes = 5,
            });
            var secondUpdate = secondStore.Update(settings => settings with
            {
                PodcastCheckIntervalMinutes = 180,
            });

            Assert.Equal(5, firstUpdate.RssCheckIntervalMinutes);
            Assert.Equal(5, secondUpdate.RssCheckIntervalMinutes);
            Assert.Equal(180, secondUpdate.PodcastCheckIntervalMinutes);
            Assert.Equal("cs", secondUpdate.Language);
            Assert.Equal("radio", secondUpdate.GuideMedium);
            Assert.Equal("tv.ct2", secondUpdate.TelevisionStationId);
            Assert.Equal("radio.d-dur", secondUpdate.RadioStationId);
            Assert.True(secondUpdate.DefaultFeedsInitialized);
            Assert.Equal(secondUpdate, firstStore.Load());
        });
    }

    [Fact]
    public void UpdateDelegateFailureLeavesThePreviousAtomicFileUntouched()
    {
        WithTemporaryStore((_, store) =>
        {
            var expected = new AppSettings(
                Language: "en",
                RssCheckIntervalMinutes: 10,
                PodcastCheckIntervalMinutes: 60);
            store.Save(expected);

            Assert.Throws<InvalidOperationException>(() => store.Update(_ =>
                throw new InvalidOperationException("Expected test failure.")));

            Assert.Equal(expected, store.Load());
        });
    }

    [Fact]
    public void UpdateSerializesConcurrentWritersAcrossStoreInstancesForTheSamePath()
    {
        WithTemporaryStore((directory, firstStore) =>
        {
            var secondStore = new AppSettingsStore(directory);
            firstStore.Save(new AppSettings());
            using var firstUpdateEntered = new ManualResetEventSlim();
            using var releaseFirstUpdate = new ManualResetEventSlim();
            using var secondUpdateStarted = new ManualResetEventSlim();
            using var secondUpdateEntered = new ManualResetEventSlim();

            var first = Task.Factory.StartNew(
                () => firstStore.Update(settings =>
                {
                    firstUpdateEntered.Set();
                    Assert.True(releaseFirstUpdate.Wait(TimeSpan.FromSeconds(5)));
                    return settings with { RssCheckIntervalMinutes = 5 };
                }),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            Assert.True(firstUpdateEntered.Wait(TimeSpan.FromSeconds(5)));

            var second = Task.Factory.StartNew(
                () =>
                {
                    secondUpdateStarted.Set();
                    return secondStore.Update(settings =>
                    {
                        secondUpdateEntered.Set();
                        return settings with { PodcastCheckIntervalMinutes = 180 };
                    });
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            Assert.True(secondUpdateStarted.Wait(TimeSpan.FromSeconds(5)));
            try
            {
                Assert.False(secondUpdateEntered.Wait(TimeSpan.FromMilliseconds(250)));
            }
            finally
            {
                releaseFirstUpdate.Set();
            }

            Assert.True(Task.WaitAll([first, second], TimeSpan.FromSeconds(5)));
            Assert.True(secondUpdateEntered.IsSet);
            var saved = firstStore.Load();
            Assert.Equal(5, saved.RssCheckIntervalMinutes);
            Assert.Equal(180, saved.PodcastCheckIntervalMinutes);
        });
    }

    private static void WithTemporaryStore(Action<string, AppSettingsStore> test)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"arss-settings-test-{Guid.NewGuid():N}");
        try
        {
            test(directory, new AppSettingsStore(directory));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
