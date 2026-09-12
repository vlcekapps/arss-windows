using ARSS.Core.Guide;

namespace ARSS.Core.Tests;

public sealed class GuideProgramDetailsTests
{
    private static readonly GuideStation Station = new("tv.ct1", GuideMedium.Television,
        "ČT1", 0, "ct", [], new Dictionary<string, GuideProvider>());
    private static GuideProgram Program => new("episode",
        DateTimeOffset.Parse("2026-09-11T21:30:00Z").ToUnixTimeMilliseconds(),
        DateTimeOffset.Parse("2026-09-11T22:30:00Z").ToUnixTimeMilliseconds(),
        "Noční pořad", "Úplný popis pořadu.", true, true,
        new Uri("https://example.org/program/1"), new Uri("https://example.org/archive/1"));

    [Fact]
    public void DetailKeepsStationTextAndCrossMidnightDatesInPrague()
    {
        var detail = GuideProgramDetails.Create(Program, Station);
        Assert.Equal("ČT1", detail.StationName);
        Assert.Equal(Program.Title, detail.Title);
        Assert.Equal(Program.Description, detail.Description);
        Assert.Equal(DateTimeOffset.Parse("2026-09-11T23:30:00+02:00"), detail.Start);
        Assert.Equal(11, detail.Start.Day);
        Assert.Equal(12, detail.End!.Value.Day);
        Assert.Equal(0, detail.End.Value.Hour);
        Assert.Equal(TimeSpan.FromHours(2), detail.Start.Offset);
        Assert.Equal(Program.ProgramUrl, detail.ProgramUrl);
        Assert.Equal(Program.ArchiveUrl, detail.ArchiveUrl);
    }

    [Fact]
    public void WinterUsesStandardTimeAndUnknownEndIsNotInvented()
    {
        var detail = GuideProgramDetails.Create(Program with
        {
            StartMillis = DateTimeOffset.Parse("2026-12-11T12:00:00Z").ToUnixTimeMilliseconds(),
            EndMillis = null,
        }, Station);
        Assert.Equal(13, detail.Start.Hour);
        Assert.Equal(TimeSpan.FromHours(1), detail.Start.Offset);
        Assert.Null(detail.End);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void InvalidEndDoesNotProduceAMisleadingRange(long delta)
    {
        Assert.Null(GuideProgramDetails.Create(Program with { EndMillis = Program.StartMillis + delta }, Station).End);
    }

    [Theory]
    [InlineData(false, false, GuideAudioDescriptionState.Unknown)]
    [InlineData(false, true, GuideAudioDescriptionState.NotAvailable)]
    [InlineData(true, false, GuideAudioDescriptionState.Available)]
    [InlineData(true, true, GuideAudioDescriptionState.Available)]
    public void DetailPreservesAllAudioDescriptionStates(bool ad, bool known, GuideAudioDescriptionState expected)
    {
        Assert.Equal(expected, GuideProgramDetails.Create(Program with
        { AudioDescription = ad, AudioDescriptionKnown = known }, Station).AudioDescription);
    }

    [Theory]
    [InlineData("https://example.org/program", true)]
    [InlineData("http://example.org/archive?q=1#part", true)]
    [InlineData("https://user:secret@example.org/", false)]
    [InlineData("https://user@example.org/", false)]
    [InlineData("file:///C:/Windows/notepad.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("ms-settings:privacy", false)]
    [InlineData("/relative/page", false)]
    public void ExternalLinksAreRestrictedToCredentialFreeWebAddresses(string address, bool allowed)
    {
        var url = new Uri(address, UriKind.RelativeOrAbsolute);
        var detail = GuideProgramDetails.Create(Program with { ProgramUrl = url, ArchiveUrl = null }, Station);
        Assert.Equal(allowed, detail.ProgramUrl is not null);
        Assert.Null(detail.ArchiveUrl);
    }

    [Fact]
    public void EqualArchiveIsHiddenButDistinctPathCaseIsPreserved()
    {
        Assert.Null(GuideProgramDetails.Create(Program with { ArchiveUrl = Program.ProgramUrl }, Station).ArchiveUrl);
        var distinct = new Uri("https://example.org/Program/1");
        Assert.Equal(distinct, GuideProgramDetails.Create(Program with { ArchiveUrl = distinct }, Station).ArchiveUrl);
    }

    [Fact]
    public void UnsafeProgrammeLinkDoesNotSuppressAnIndependentSafeArchive()
    {
        var detail = GuideProgramDetails.Create(Program with { ProgramUrl = new Uri("file:///C:/private") }, Station);
        Assert.Null(detail.ProgramUrl);
        Assert.Equal(Program.ArchiveUrl, detail.ArchiveUrl);
    }
}
