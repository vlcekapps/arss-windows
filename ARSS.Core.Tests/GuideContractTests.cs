using System.Text.Json;
using ARSS.Core.Guide;
using ARSS.Core.Infrastructure;

namespace ARSS.Core.Tests;

public sealed class GuideContractTests
{
    private readonly ContractCatalog _catalog = ContractCatalog.Load(ContractTestData.Root);

    [Fact]
    public void FullStationCatalogMatchesNormalizedGolden()
    {
        using var golden = ContractTestData.Golden("guide", "stations.normalized.json");
        var expected = golden.RootElement.GetProperty("stations").EnumerateArray().ToArray();
        Assert.Equal(expected.Length, _catalog.Stations.Count);
        Assert.Equal(192, _catalog.Stations.Count);
        for (var index = 0; index < expected.Length; index++)
        {
            AssertStation(expected[index], _catalog.Stations[index]);
        }

        Assert.Equal("tv.nova-krimi", _catalog.Find("centrum:559")?.Id);
        Assert.Equal("tv.oneplay-sport-md10", _catalog.Find("sms:Oneplay Sport MD10")?.Id);
        Assert.Equal("radio.radiozurnal", _catalog.Find("rozhlas:radiozurnal")?.Id);
    }

    [Fact]
    public void GuideSourceCatalogIsLoadedWithoutLosingContractFields()
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(
            Path.Combine(ContractTestData.Root, "catalogs", "guide_sources.json")));
        var expected = document.RootElement.GetProperty("sources").EnumerateArray().ToArray();

        Assert.Equal(expected.Length, _catalog.GuideSources.Count);
        Assert.Equal(8, _catalog.GuideSources.Count);
        for (var index = 0; index < expected.Length; index++)
        {
            var item = expected[index];
            var source = _catalog.GuideSources[index];
            Assert.Equal(item.GetProperty("id").GetString(), source.Id);
            Assert.Equal(
                item.GetProperty("medium").GetString(),
                source.Medium == GuideMedium.Television ? "television" : "radio");
            Assert.Equal(
                item.GetProperty("role").GetString(),
                source.Role == GuideSourceRole.Discovery ? "discovery" : "schedule");
            Assert.Equal(
                new Uri(item.GetProperty("baseUrl").GetString()!, UriKind.Absolute).AbsoluteUri,
                source.BaseUrl.AbsoluteUri);
            Assert.Equal(
                item.GetProperty("format").GetString(),
                source.Format.ToString().ToLowerInvariant());
            Assert.Equal(item.GetProperty("priority").GetInt32(), source.Priority);
            Assert.Equal(item.GetProperty("enabled").GetBoolean(), source.Enabled);
            Assert.Same(source, _catalog.FindGuideSource(source.Id));
        }
    }

    [Fact]
    public void ProviderStationFixturesMatchGoldens()
    {
        AssertStations(
            GuideParsers.ParseCentrumStations(ContractTestData.Fixture("guide", "centrum_channels.json"), _catalog),
            "centrum_channels.json");
        AssertStations(
            GuideParsers.ParseRozhlasStations(ContractTestData.Fixture("guide", "rozhlas_stations.json"), _catalog),
            "rozhlas_stations.json");
    }

    [Fact]
    public void AllGuideFixturesMatchContractGoldens()
    {
        AssertPrograms(
            GuideParsers.ParseCentrumProgram(ContractTestData.Fixture("guide", "centrum_program.json"), "3"),
            "centrum_program.json");
        AssertPrograms(
            GuideParsers.ParseCtProgram(ContractTestData.Fixture("guide", "ct_program.xml"), new DateOnly(2026, 7, 22), "ct1"),
            "ct_program.json");
        var ctWeb = GuideParsers.ParseCtWebProgram(
            ContractTestData.Fixture("guide", "ct_web_program.html"),
            new DateOnly(2026, 7, 22));
        AssertPrograms(ctWeb["ct1"], "ct_web_program_ct1.json");
        AssertPrograms(
            GuideParsers.ParseRozhlasProgram(ContractTestData.Fixture("guide", "rozhlas_program.json"), "radiozurnal"),
            "rozhlas_program.json");
        AssertPrograms(
            GuideParsers.ParseSmsProgram(
                ContractTestData.Fixture("guide", "sms_program.html"),
                new DateOnly(2026, 7, 22),
                "Nova Sport 3"),
            "sms_program.json");
    }

    [Fact]
    public void CzechTelevisionAudioDescriptionSurvivesBothParsers()
    {
        var xml = GuideParsers.ParseCtProgram(
            ContractTestData.Fixture("guide", "ct_program.xml"),
            new DateOnly(2026, 7, 22),
            "ct1");
        var web = GuideParsers.ParseCtWebProgram(
            ContractTestData.Fixture("guide", "ct_web_program.html"),
            new DateOnly(2026, 7, 22))["ct1"];

        Assert.True(xml[0].AudioDescription);
        Assert.True(xml[0].AudioDescriptionKnown);
        Assert.True(web[0].AudioDescription);
        Assert.True(web[0].AudioDescriptionKnown);
    }

    private static void AssertStations(IReadOnlyList<GuideStation> actual, string goldenName)
    {
        using var golden = ContractTestData.Golden("guide", goldenName);
        var expected = golden.RootElement.GetProperty("stations").EnumerateArray().ToArray();
        Assert.Equal(expected.Length, actual.Count);
        for (var index = 0; index < expected.Length; index++)
        {
            AssertStation(expected[index], actual[index]);
        }
    }

    private static void AssertStation(JsonElement expected, GuideStation actual)
    {
        Assert.Equal(expected.GetProperty("id").GetString(), actual.Id);
        Assert.Equal(expected.GetProperty("displayName").GetString(), actual.DisplayName);
        Assert.Equal(expected.GetProperty("sortOrder").GetInt32(), actual.SortOrder);
        Assert.Equal(
            expected.GetProperty("medium").GetString(),
            actual.Medium == GuideMedium.Television ? "television" : "radio");
    }

    private static void AssertPrograms(IReadOnlyList<GuideProgram> actual, string goldenName)
    {
        using var golden = ContractTestData.Golden("guide", goldenName);
        var expected = golden.RootElement.GetProperty("programs").EnumerateArray().ToArray();
        Assert.Equal(expected.Length, actual.Count);
        for (var index = 0; index < expected.Length; index++)
        {
            var item = expected[index];
            var parsed = actual[index];
            Assert.Equal(item.GetProperty("id").GetString(), parsed.Id);
            Assert.Equal(item.GetProperty("startMillis").GetInt64(), parsed.StartMillis);
            Assert.Equal(ContractTestData.NullableLong(item, "endMillis"), parsed.EndMillis);
            Assert.Equal(item.GetProperty("title").GetString(), parsed.Title);
            Assert.Equal(item.GetProperty("description").GetString(), parsed.Description);
            Assert.Equal(item.GetProperty("audioDescription").GetBoolean(), parsed.AudioDescription);
            Assert.Equal(item.GetProperty("audioDescriptionKnown").GetBoolean(), parsed.AudioDescriptionKnown);
            Assert.Equal(ContractTestData.NullableText(item, "programUrl"), parsed.ProgramUrl?.AbsoluteUri);
            Assert.Equal(ContractTestData.NullableText(item, "archiveUrl"), parsed.ArchiveUrl?.AbsoluteUri);
        }
    }
}
