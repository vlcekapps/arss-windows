using ARSS.Core.Feeds;
using ARSS.Core.Guide;
using ARSS.Core.Infrastructure;
using ARSS.Core.Storage;

namespace ARSS.Core.Tests;

public sealed class IntegrityStorageAndRoutingTests
{
    [Fact]
    public void VendoredContractHasExactPublishedLockAndValidChecksums()
    {
        var contractLock = ContractIntegrity.VerifyPinnedSnapshot(ContractTestData.Root);
        Assert.Equal("1.0.1", contractLock.ContractVersion);
        Assert.Equal("v1.0.1", contractLock.SourceTag);
        Assert.Equal("029638197d24cda4de48d212d4fe1471d677cea2", contractLock.SourceCommit);
        Assert.Equal("https://github.com/vlcekapps/arss-contract", contractLock.SourceRepository);
    }

    [Fact]
    public void EmptyManifestCannotBypassRuntimeContractPin()
    {
        var directory = CopyContractToTemporaryDirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory, "manifest.sha256"), string.Empty);

            Assert.Throws<InvalidDataException>(() => ContractCatalog.Load(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void UncoveredContractFileIsRejectedAtRuntime()
    {
        var directory = CopyContractToTemporaryDirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory, "unexpected.json"), "{}");

            Assert.Throws<InvalidDataException>(() => ContractCatalog.Load(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ContractLockMustPinTheManifestHash()
    {
        var directory = CopyContractToTemporaryDirectory();
        try
        {
            var lockPath = Path.Combine(directory, "Contract.lock.json");
            var text = File.ReadAllText(lockPath).Replace(
                ContractIntegrity.ExpectedManifestSha256,
                new string('0', 64),
                StringComparison.Ordinal);
            File.WriteAllText(lockPath, text);

            Assert.Throws<InvalidDataException>(() => ContractCatalog.Load(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SubscriptionStoreRoundTripsRssAndPodcast()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"arss-windows-test-{Guid.NewGuid():N}");
        try
        {
            var store = new SubscriptionStore(directory);
            var values = new[]
            {
                FeedSubscription.Create("Zprávy", "https://example.test/rss.xml", SubscriptionKind.Rss),
                FeedSubscription.Create("Podcast", "https://example.test/podcast.xml", SubscriptionKind.Podcast),
            };
            await store.SaveAsync(values);
            var loaded = await store.LoadAsync();
            Assert.Equal(values, loaded);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void LegacyGuidePreferencesAreMigratedAndPersisted()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"arss-windows-test-{Guid.NewGuid():N}");
        try
        {
            var catalog = ContractCatalog.Load(ContractTestData.Root);
            var store = new AppSettingsStore(directory);
            store.Save(new AppSettings(
                TelevisionStationId: "centrum:559",
                RadioStationId: "rozhlas:radiozurnal"));

            var migrated = store.LoadAndMigrate(catalog);

            Assert.Equal("tv.nova-krimi", migrated.TelevisionStationId);
            Assert.Equal("radio.radiozurnal", migrated.RadioStationId);
            Assert.Equal(migrated, store.Load());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RepositoryUsesCtXmlFirstAndKeepsStableStationId()
    {
        var catalog = ContractCatalog.Load(ContractTestData.Root);
        var source = new CtXmlFixtureGuideSource();
        using var repository = new GuideRepository(catalog, source);
        var station = Assert.IsType<GuideStation>(catalog.Find("tv.ct1"));

        var result = await repository.LoadProgramAsync(station, new DateOnly(2026, 7, 22));

        Assert.Equal(2, result.Count);
        Assert.True(result[0].AudioDescription);
        Assert.Single(source.Requests);
        Assert.EndsWith("/services-old/programme/xml/schedule.php", source.Requests[0].AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RepositoryFallsBackFromCtXmlToCtWeb()
    {
        var catalog = ContractCatalog.Load(ContractTestData.Root);
        var source = new CtFallbackFixtureGuideSource();
        using var repository = new GuideRepository(catalog, source);
        var station = Assert.IsType<GuideStation>(catalog.Find("tv.ct1"));

        var result = await repository.LoadProgramAsync(station, new DateOnly(2026, 7, 22));

        Assert.Equal(3, result.Count);
        Assert.Collection(
            source.Requests,
            request => Assert.EndsWith("/services-old/programme/xml/schedule.php", request.AbsolutePath, StringComparison.Ordinal),
            request => Assert.Contains("/tv-program/22.07.2026/", request.AbsolutePath, StringComparison.Ordinal));
    }

    private sealed class CtXmlFixtureGuideSource : IGuideDataSource
    {
        public List<Uri> Requests { get; } = [];

        public Task<byte[]> GetAsync(Uri url, string accept, CancellationToken cancellationToken = default)
        {
            Requests.Add(url);
            Assert.Equal("application/xml", accept);
            return Task.FromResult(ContractTestData.Fixture("guide", "ct_program.xml"));
        }
    }

    private sealed class CtFallbackFixtureGuideSource : IGuideDataSource
    {
        public List<Uri> Requests { get; } = [];

        public Task<byte[]> GetAsync(Uri url, string accept, CancellationToken cancellationToken = default)
        {
            Requests.Add(url);
            if (accept == "application/xml")
            {
                throw new HttpRequestException("Fixture XML source is unavailable.");
            }

            Assert.Equal("text/html", accept);
            return Task.FromResult(ContractTestData.Fixture("guide", "ct_web_program.html"));
        }
    }

    private static string CopyContractToTemporaryDirectory()
    {
        var destination = Path.Combine(Path.GetTempPath(), $"arss-windows-contract-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(destination);
        foreach (var sourcePath in Directory.EnumerateFiles(ContractTestData.Root, "*", SearchOption.AllDirectories))
        {
            var targetPath = Path.Combine(destination, Path.GetRelativePath(ContractTestData.Root, sourcePath));
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            File.Copy(sourcePath, targetPath);
        }

        return destination;
    }
}
