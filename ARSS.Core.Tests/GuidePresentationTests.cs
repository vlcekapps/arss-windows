using ARSS.Core.Guide;

namespace ARSS.Core.Tests;

public sealed class GuidePresentationTests
{
    private static readonly DateOnly SeptemberDay = new(2026, 9, 11);

    [Theory]
    [InlineData("ces roz", true)]
    [InlineData("ROZ ČES", true)]
    [InlineData("CRo Pl", true)]
    [InlineData("rozhlas plzen", true)]
    [InlineData("  Český   rozhlas  ", true)]
    [InlineData("", true)]
    [InlineData("nova", false)]
    [InlineData("ces brno", false)]
    public void StationSearchMatchesNormalizedNamesAndAliases(string query, bool expected)
    {
        var station = new GuideStation("radio.cro-plzen", GuideMedium.Radio, "Český rozhlas Plzeň", 0,
            "cro", ["ČRo Plzeň", "Czech Radio Pilsen"], new Dictionary<string, GuideProvider>());
        Assert.Equal(expected, GuidePresentation.MatchesStation(query, station));
        Assert.Equal("radio.cro-plzen", station.Id);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(3_599_999, true)]
    [InlineData(3_600_000, false)]
    public void AiringUsesInclusiveStartAndExclusiveEnd(long offset, bool expected)
    {
        var start = DateTimeOffset.Parse("2026-09-11T10:00:00+02:00");
        var program = Program(start, start.AddHours(1));
        Assert.Equal(expected, GuidePresentation.IsCurrentlyAiring(program, SeptemberDay, start.AddMilliseconds(offset)));
    }

    [Fact]
    public void MissingOrInvalidEndNeverClaimsCurrentlyAiring()
    {
        var now = DateTimeOffset.Parse("2026-09-11T10:00:00+02:00");
        Assert.False(GuidePresentation.IsCurrentlyAiring(Program(now.AddMinutes(-20), null), SeptemberDay, now));
        Assert.False(GuidePresentation.IsCurrentlyAiring(Program(now, now), SeptemberDay, now));
        Assert.False(GuidePresentation.IsCurrentlyAiring(Program(now, now.AddMinutes(-1)), SeptemberDay, now));
    }

    [Fact]
    public void NonTodayScheduleDoesNotReceiveAiringMarkerEvenForMisdatedData()
    {
        var now = DateTimeOffset.Parse("2026-09-11T10:00:00+02:00");
        var programs = new[] { Program(now.AddHours(-2), now.AddHours(-1)), Program(now.AddMinutes(-20), now.AddMinutes(20)) };
        Assert.False(GuidePresentation.IsCurrentlyAiring(programs[1], SeptemberDay.AddDays(1), now));
        Assert.Equal(0, GuidePresentation.PreferredProgramIndex(programs, SeptemberDay.AddDays(-1), now));
        Assert.Equal(0, GuidePresentation.PreferredProgramIndex(programs, SeptemberDay.AddDays(1), now));
        Assert.Equal(1, GuidePresentation.PreferredProgramIndex(programs, SeptemberDay, now));
    }

    [Fact]
    public void TodayFocusChoosesCurrentThenUpcomingThenFirst()
    {
        var now = DateTimeOffset.Parse("2026-09-11T10:00:00+02:00");
        var programs = new[] { Program(now.AddHours(-2), null), Program(now.AddHours(1), now.AddHours(2)) };
        Assert.Equal(1, GuidePresentation.PreferredProgramIndex(programs, SeptemberDay, now));
        Assert.Equal(0, GuidePresentation.PreferredProgramIndex(programs, SeptemberDay, now.AddHours(3)));
        Assert.Equal(-1, GuidePresentation.PreferredProgramIndex([], SeptemberDay, now));
    }

    [Fact]
    public void CzechDayIsNotTheUtcOrComputerCalendarDay()
    {
        var now = DateTimeOffset.Parse("2026-09-10T22:30:00Z");
        Assert.Equal(SeptemberDay, GuidePresentation.LocalDate(now));
        var overnight = Program(now.AddHours(-1), now.AddHours(1));
        Assert.True(GuidePresentation.IsCurrentlyAiring(overnight, SeptemberDay, now));
        Assert.False(GuidePresentation.IsCurrentlyAiring(overnight, SeptemberDay.AddDays(-1), now));
    }

    [Theory]
    [InlineData("2026-03-29T00:30:00Z", "2026-03-29T01:30:00Z", "2026-03-29T01:00:00Z")]
    [InlineData("2026-10-25T00:30:00Z", "2026-10-25T01:30:00Z", "2026-10-25T01:00:00Z")]
    public void DaylightSavingBoundariesUseAbsoluteInstants(string startText, string endText, string nowText)
    {
        var now = DateTimeOffset.Parse(nowText);
        var program = Program(DateTimeOffset.Parse(startText), DateTimeOffset.Parse(endText));
        Assert.True(GuidePresentation.IsCurrentlyAiring(program, GuidePresentation.LocalDate(now), now));
    }

    [Theory]
    [InlineData(false, false, GuideAudioDescriptionState.Unknown)]
    [InlineData(false, true, GuideAudioDescriptionState.NotAvailable)]
    [InlineData(true, false, GuideAudioDescriptionState.Available)]
    [InlineData(true, true, GuideAudioDescriptionState.Available)]
    public void AudioDescriptionNeverConflatesUnknownAndNo(bool available, bool known, GuideAudioDescriptionState expected)
    {
        var program = Program(DateTimeOffset.UnixEpoch, null) with { AudioDescription = available, AudioDescriptionKnown = known };
        Assert.Equal(expected, GuidePresentation.AudioDescriptionState(program));
    }

    [Fact]
    public void RefreshRunsAtNearestBoundaryAndRemainsBoundedAfterFinalProgramme()
    {
        var now = DateTimeOffset.Parse("2026-09-11T10:00:00+02:00");
        Assert.Equal(TimeSpan.FromMilliseconds(5_100), GuidePresentation.NextRefreshDelay(
            [Program(now.AddHours(-1), now.AddSeconds(5)), Program(now.AddSeconds(20), now.AddHours(1))], now));
        Assert.Equal(TimeSpan.FromMilliseconds(60_100), GuidePresentation.NextRefreshDelay(
            [Program(now.AddHours(-1), now.AddMinutes(-1))], now));
    }

    private static GuideProgram Program(DateTimeOffset start, DateTimeOffset? end) => new(
        "program", start.ToUnixTimeMilliseconds(), end?.ToUnixTimeMilliseconds(), "Pořad", "Popis", false, false, null, null);
}
