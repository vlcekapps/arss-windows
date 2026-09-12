using System.Xml.Linq;
using ARSS.Core.Monitoring;
using ARSS.Core.Storage;

namespace ARSS.Core.Tests;

public sealed class VoiceBackgroundTaskPolicyTests
{
    private const string Sid = "S-1-5-21-111-222-333-1001";
    private static readonly string Exe = Path.Combine(Path.GetTempPath(), "ARSS & reader", "ARSS.exe");
    private static readonly DateTimeOffset Start = new(2026, 9, 12, 12, 0, 0, TimeSpan.FromHours(2));

    [Fact]
    public void VoiceTasksHaveIndependentOptInAndIntervals()
    {
        var voice = new AppSettings(RssVoiceCheckIntervalMinutes: 1, PodcastVoiceCheckIntervalMinutes: 720,
            VoiceBackgroundChecksEnabled: true);
        Assert.True(BackgroundTaskPolicy.ShouldSchedule(voice, MonitorKind.Rss, voice: true));
        Assert.True(BackgroundTaskPolicy.ShouldSchedule(voice, MonitorKind.Podcast, voice: true));
        Assert.False(BackgroundTaskPolicy.ShouldSchedule(voice, MonitorKind.Rss));
        Assert.Equal(1, BackgroundTaskPolicy.Interval(voice, MonitorKind.Rss, voice: true));
        Assert.Equal(720, BackgroundTaskPolicy.Interval(voice, MonitorKind.Podcast, voice: true));
        Assert.Equal(0, BackgroundTaskPolicy.Interval(voice, MonitorKind.Rss));
        Assert.False(BackgroundTaskPolicy.ShouldSchedule(voice with { VoiceBackgroundChecksEnabled = false }, MonitorKind.Rss, voice: true));
        Assert.False(BackgroundTaskPolicy.ShouldSchedule(voice with { RssVoiceCheckIntervalMinutes = 0 }, MonitorKind.Rss, voice: true));
        Assert.False(BackgroundTaskPolicy.ShouldSchedule(new AppSettings(RssCheckIntervalMinutes: 1, BackgroundChecksEnabled: true), MonitorKind.Rss, voice: true));
    }

    [Theory]
    [InlineData(MonitorKind.Rss, "rss")]
    [InlineData(MonitorKind.Podcast, "podcast")]
    public void ExistingNamesAndArgumentsStayExactAndVoiceCannotClaimRegularTask(MonitorKind kind, string argument)
    {
        Assert.Equal($"ARSS-{Sid}-{argument}", BackgroundTaskPolicy.TaskName(kind, Sid));
        Assert.Equal($"ARSS-{Sid}-voice-{argument}", BackgroundTaskPolicy.TaskName(kind, Sid, voice: true));
        var regularXml = BackgroundTaskPolicy.CreateXml(kind, 5, Exe, Sid, Start);
        var voiceXml = BackgroundTaskPolicy.CreateXml(kind, 5, Exe, Sid, Start, voice: true);
        Assert.True(BackgroundTaskPolicy.IsOwned(regularXml, kind, Exe, Sid));
        Assert.False(BackgroundTaskPolicy.IsOwned(regularXml, kind, Exe, Sid, voice: true));
        Assert.True(BackgroundTaskPolicy.IsOwned(voiceXml, kind, Exe, Sid, voice: true));
        Assert.False(BackgroundTaskPolicy.IsOwned(voiceXml, kind, Exe, Sid));
        Assert.True(BackgroundTaskPolicy.IsCurrentSchedule(voiceXml, 5));
        XNamespace ns = BackgroundTaskPolicy.XmlNamespace;
        var root = XDocument.Parse(voiceXml).Root!;
        Assert.Equal($"--background-voice-check {argument}", root.Descendants(ns + "Arguments").Single().Value);
        Assert.Equal(BackgroundTaskPolicy.VoiceOwner, root.Descendants(ns + "Source").Single().Value);
        Assert.Equal("LeastPrivilege", root.Descendants(ns + "RunLevel").Single().Value);
        Assert.Equal("InteractiveToken", root.Descendants(ns + "LogonType").Single().Value);
        root.Descendants(ns + "RunLevel").Remove();
        root.Descendants(ns + "Enabled").Remove();
        Assert.True(BackgroundTaskPolicy.IsOwned(root.ToString(), kind, Exe, Sid, voice: true));
        Assert.True(BackgroundTaskPolicy.IsCurrentSchedule(root.ToString(), 5));
    }

    [Theory]
    [InlineData("rss", MonitorKind.Rss)]
    [InlineData("podcast", MonitorKind.Podcast)]
    public void VoiceArgumentsAreStrictAndNotOrdinaryNotificationActivations(string argument, MonitorKind expected)
    {
        Assert.True(BackgroundTaskPolicy.TryParseArguments(["--background-voice-check", argument], out var kind, voice: true));
        Assert.Equal(expected, kind);
        Assert.False(BackgroundTaskPolicy.TryParseArguments(["--background-voice-check", argument], out _));
        Assert.False(BackgroundTaskPolicy.TryParseArguments(["--background-check", argument], out _, voice: true));
        Assert.False(BackgroundTaskPolicy.TryParseArguments(["--background-voice-check", argument, "extra"], out _, voice: true));
        Assert.False(BackgroundTaskPolicy.TryParseArguments(["--background-voice-check", argument + " & calc"], out _, voice: true));
    }

    [Fact]
    public void VoiceOwnershipRequiresVoiceOwnerAndExactActionBoth()
    {
        var xml = BackgroundTaskPolicy.CreateXml(MonitorKind.Rss, 5, Exe, Sid, Start, voice: true);
        Assert.False(BackgroundTaskPolicy.IsOwned(xml.Replace(BackgroundTaskPolicy.VoiceOwner, BackgroundTaskPolicy.Owner, StringComparison.Ordinal), MonitorKind.Rss, Exe, Sid, voice: true));
        Assert.False(BackgroundTaskPolicy.IsOwned(xml.Replace("--background-voice-check", "--background-check", StringComparison.Ordinal), MonitorKind.Rss, Exe, Sid, voice: true));
        Assert.False(BackgroundTaskPolicy.IsOwned(xml.Replace("LeastPrivilege", "HighestAvailable", StringComparison.Ordinal), MonitorKind.Rss, Exe, Sid, voice: true));
        Assert.False(BackgroundTaskPolicy.IsOwned(xml, MonitorKind.Podcast, Exe, Sid, voice: true));
        Assert.False(BackgroundTaskPolicy.IsOwned(xml, MonitorKind.Rss, Exe, Sid + "2", voice: true));
    }
}
