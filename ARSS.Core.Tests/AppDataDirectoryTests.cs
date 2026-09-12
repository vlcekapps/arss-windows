using ARSS.Core.Storage;

namespace ARSS.Core.Tests;

public sealed class AppDataDirectoryTests
{
    [Fact]
    public void NewInstallUsesStablePerUserDirectory()
    {
        using var profile = new TemporaryProfile();

        var directory = AppDataDirectory.PrepareUnpackaged(profile.Path);

        Assert.Equal(System.IO.Path.Combine(profile.Path, "vlcekapps", "ARSS"), directory);
        Assert.True(Directory.Exists(directory));
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory));
        Assert.Equal(directory, AppDataDirectory.PrepareUnpackaged(profile.Path));
        profile.AssertNoStaging();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("relative")]
    public void RelativeOrEmptyProfilePathIsRejected(string path)
    {
        Assert.Throws<ArgumentException>(() => AppDataDirectory.GetUnpackagedPath(path));
    }

    [Fact]
    public void MigrationPreservesEveryFileAndLeavesLegacyOriginalsUntouched()
    {
        using var profile = new TemporaryProfile();
        var legacy = profile.CreateLegacy();
        var nested = System.IO.Path.Combine(legacy, "future", "nested");
        Directory.CreateDirectory(nested);
        byte[] original = [0, 1, 128, 255, 33];
        File.WriteAllBytes(System.IO.Path.Combine(nested, "unknown.bin"), original);
        File.WriteAllText(System.IO.Path.Combine(legacy, "readFeeds.opml"), "RSS data");
        File.WriteAllText(System.IO.Path.Combine(legacy, "podcasts.opml"), "Podcast data");
        File.WriteAllText(System.IO.Path.Combine(legacy, "settings.json"), "Settings data");

        var destination = AppDataDirectory.PrepareUnpackaged(profile.Path);

        Assert.Equal("RSS data", File.ReadAllText(System.IO.Path.Combine(destination, "readFeeds.opml")));
        Assert.Equal("Podcast data", File.ReadAllText(System.IO.Path.Combine(destination, "podcasts.opml")));
        Assert.Equal("Settings data", File.ReadAllText(System.IO.Path.Combine(destination, "settings.json")));
        Assert.Equal(original, File.ReadAllBytes(System.IO.Path.Combine(destination, "future", "nested", "unknown.bin")));
        Assert.Equal("RSS data", File.ReadAllText(System.IO.Path.Combine(legacy, "readFeeds.opml")));
        Assert.Equal(original, File.ReadAllBytes(System.IO.Path.Combine(nested, "unknown.bin")));
        Assert.Equal(4, Directory.EnumerateFiles(legacy, "*", SearchOption.AllDirectories).Count());
        profile.AssertNoStaging();
    }

    [Fact]
    public void ExistingDestinationWinsWithoutOverwriteMergeOrResurrectingRemovedFeeds()
    {
        using var profile = new TemporaryProfile();
        var legacy = profile.CreateLegacy();
        File.WriteAllText(System.IO.Path.Combine(legacy, "readFeeds.opml"), "Old RSS");
        File.WriteAllText(System.IO.Path.Combine(legacy, "podcasts.opml"), "Old podcasts");
        var destination = profile.CreateDestination();
        File.WriteAllText(System.IO.Path.Combine(destination, "readFeeds.opml"), "Current RSS");

        Assert.Equal(destination, AppDataDirectory.PrepareUnpackaged(profile.Path));
        Assert.Equal("Current RSS", File.ReadAllText(System.IO.Path.Combine(destination, "readFeeds.opml")));
        Assert.False(File.Exists(System.IO.Path.Combine(destination, "podcasts.opml")));
        Assert.Equal("Old RSS", File.ReadAllText(System.IO.Path.Combine(legacy, "readFeeds.opml")));

        File.Delete(System.IO.Path.Combine(destination, "readFeeds.opml"));
        AppDataDirectory.PrepareUnpackaged(profile.Path);

        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        profile.AssertNoStaging();
    }

    [Fact]
    public void DifferentPublisherWithSamePackageNameIsNotMigrated()
    {
        using var profile = new TemporaryProfile();
        var other = System.IO.Path.Combine(
            profile.Path, "Packages", "74C3599B-D810-41BA-8B4C-F4B1F73DA9F4_otherpublisher", "LocalState");
        Directory.CreateDirectory(other);
        File.WriteAllText(System.IO.Path.Combine(other, "readFeeds.opml"), "Other installation");

        var destination = AppDataDirectory.PrepareUnpackaged(profile.Path);

        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        Assert.Equal("Other installation", File.ReadAllText(System.IO.Path.Combine(other, "readFeeds.opml")));
    }

    [Fact]
    public void ExactLegacyPackageIsNotMixedWithAnotherPublisher()
    {
        using var profile = new TemporaryProfile();
        var legacy = profile.CreateLegacy();
        File.WriteAllText(System.IO.Path.Combine(legacy, "settings.json"), "Original publisher");
        var other = System.IO.Path.Combine(
            profile.Path, "Packages", "74C3599B-D810-41BA-8B4C-F4B1F73DA9F4_otherpublisher", "LocalState");
        Directory.CreateDirectory(other);
        File.WriteAllText(System.IO.Path.Combine(other, "podcasts.opml"), "Other podcasts");

        var destination = AppDataDirectory.PrepareUnpackaged(profile.Path);

        Assert.Equal("Original publisher", File.ReadAllText(System.IO.Path.Combine(destination, "settings.json")));
        Assert.False(File.Exists(System.IO.Path.Combine(destination, "podcasts.opml")));
    }

    [Fact]
    public void CopyFailureDoesNotPublishPartialDataAndNextLaunchCanRetry()
    {
        using var profile = new TemporaryProfile();
        var legacy = profile.CreateLegacy();
        File.WriteAllText(System.IO.Path.Combine(legacy, "a-first.json"), "First copied file");
        var lockedFile = System.IO.Path.Combine(legacy, "z-locked.json");
        File.WriteAllText(lockedFile, "Second copied file");
        using (var locked = new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => AppDataDirectory.PrepareUnpackaged(profile.Path));
        }

        Assert.False(Directory.Exists(AppDataDirectory.GetUnpackagedPath(profile.Path)));
        Assert.Equal("First copied file", File.ReadAllText(System.IO.Path.Combine(legacy, "a-first.json")));
        Assert.Equal("Second copied file", File.ReadAllText(lockedFile));
        profile.AssertNoStaging();

        var destination = AppDataDirectory.PrepareUnpackaged(profile.Path);

        Assert.Equal("First copied file", File.ReadAllText(System.IO.Path.Combine(destination, "a-first.json")));
        Assert.Equal("Second copied file", File.ReadAllText(System.IO.Path.Combine(destination, "z-locked.json")));
        profile.AssertNoStaging();
    }

    [Fact]
    public void CrashedOlderStagingDirectoryIsNeverUsedAsUserDataOrDeleted()
    {
        using var profile = new TemporaryProfile();
        var legacy = profile.CreateLegacy();
        File.WriteAllText(System.IO.Path.Combine(legacy, "settings.json"), "Complete settings");
        var stale = System.IO.Path.Combine(profile.Path, "vlcekapps", ".ARSS-migration-old");
        Directory.CreateDirectory(stale);
        File.WriteAllText(System.IO.Path.Combine(stale, "settings.json"), "Partial settings");

        var destination = AppDataDirectory.PrepareUnpackaged(profile.Path);

        Assert.Equal("Complete settings", File.ReadAllText(System.IO.Path.Combine(destination, "settings.json")));
        Assert.Equal("Partial settings", File.ReadAllText(System.IO.Path.Combine(stale, "settings.json")));
        Assert.Single(Directory.EnumerateDirectories(System.IO.Path.GetDirectoryName(destination)!, ".ARSS-migration-*"));
    }

    [Fact]
    public async Task ConcurrentFirstLaunchesPublishOneCompleteCopy()
    {
        using var profile = new TemporaryProfile();
        var legacy = profile.CreateLegacy();
        File.WriteAllText(System.IO.Path.Combine(legacy, "settings.json"), "Whole settings");
        File.WriteAllText(System.IO.Path.Combine(legacy, "readFeeds.opml"), "Whole subscriptions");

        var paths = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => AppDataDirectory.PrepareUnpackaged(profile.Path))));

        Assert.Single(paths.Distinct());
        Assert.Equal("Whole settings", File.ReadAllText(System.IO.Path.Combine(paths[0], "settings.json")));
        Assert.Equal("Whole subscriptions", File.ReadAllText(System.IO.Path.Combine(paths[0], "readFeeds.opml")));
        profile.AssertNoStaging();
    }

    [Fact]
    public void FileAtDestinationStopsMigrationWithoutReplacingIt()
    {
        using var profile = new TemporaryProfile();
        var destination = AppDataDirectory.GetUnpackagedPath(profile.Path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination)!);
        File.WriteAllText(destination, "Keep this file");

        Assert.Throws<IOException>(() => AppDataDirectory.PrepareUnpackaged(profile.Path));

        Assert.Equal("Keep this file", File.ReadAllText(destination));
        profile.AssertNoStaging();
    }

    private sealed class TemporaryProfile : IDisposable
    {
        public TemporaryProfile()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"arss-data-directory-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string CreateLegacy()
        {
            var legacy = System.IO.Path.Combine(Path, "Packages", AppDataDirectory.LegacyPackageFamilyName, "LocalState");
            Directory.CreateDirectory(legacy);
            return legacy;
        }

        public string CreateDestination()
        {
            var destination = AppDataDirectory.GetUnpackagedPath(Path);
            Directory.CreateDirectory(destination);
            return destination;
        }

        public void AssertNoStaging()
        {
            var parent = System.IO.Path.Combine(Path, "vlcekapps");
            if (Directory.Exists(parent))
            {
                Assert.Empty(Directory.EnumerateDirectories(parent, ".ARSS-migration-*"));
            }
        }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
