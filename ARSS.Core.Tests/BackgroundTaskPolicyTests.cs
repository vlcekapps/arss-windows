using System.Xml.Linq;
using ARSS.Core.Monitoring;
using ARSS.Core.Storage;

namespace ARSS.Core.Tests;

public sealed class BackgroundTaskPolicyTests
{
    private const string Sid = "S-1-5-21-111-222-333-1001";
    private static readonly string Exe = Path.Combine(Path.GetTempPath(), "ARSS & reader", "ARSS.exe");
    private static readonly DateTimeOffset Start = new(2026, 9, 11, 12, 0, 0, TimeSpan.FromHours(2));

    [Fact]
    public void DefaultAndManualSettingsNeverScheduleTasks()
    {
        Assert.False(BackgroundTaskPolicy.ShouldSchedule(new AppSettings(), MonitorKind.Rss));
        Assert.False(BackgroundTaskPolicy.ShouldSchedule(new AppSettings(RssCheckIntervalMinutes: 1), MonitorKind.Rss));
        Assert.False(BackgroundTaskPolicy.ShouldSchedule(new AppSettings(BackgroundChecksEnabled: true), MonitorKind.Podcast));
    }

    [Fact]
    public void EachKindKeepsItsOwnIntervalAndManualSwitch()
    {
        var settings = new AppSettings(RssCheckIntervalMinutes: 1, PodcastCheckIntervalMinutes: 720, BackgroundChecksEnabled: true);
        Assert.Equal(1, BackgroundTaskPolicy.Interval(settings, MonitorKind.Rss));
        Assert.Equal(720, BackgroundTaskPolicy.Interval(settings, MonitorKind.Podcast));
        Assert.True(BackgroundTaskPolicy.ShouldSchedule(settings, MonitorKind.Rss));
        Assert.False(BackgroundTaskPolicy.ShouldSchedule(settings with { RssCheckIntervalMinutes = 0 }, MonitorKind.Rss));
        Assert.True(BackgroundTaskPolicy.ShouldSchedule(settings with { RssCheckIntervalMinutes = 0 }, MonitorKind.Podcast));
    }

    [Theory]
    [InlineData(1)] [InlineData(5)] [InlineData(10)] [InlineData(15)] [InlineData(30)]
    [InlineData(45)] [InlineData(60)] [InlineData(180)] [InlineData(360)] [InlineData(720)]
    public void XmlHasSafeIndependentScheduleAndNoShellOrCredentials(int minutes)
    {
        var xml = BackgroundTaskPolicy.CreateXml(MonitorKind.Podcast, minutes, Exe, Sid, Start);
        var root = XDocument.Parse(xml).Root!;
        XNamespace ns = BackgroundTaskPolicy.XmlNamespace;
        string Value(string name) => root.Descendants(ns + name).Single().Value;
        Assert.Equal($"PT{minutes}M", Value("Interval"));
        Assert.Equal("InteractiveToken", Value("LogonType"));
        Assert.Equal("LeastPrivilege", Value("RunLevel"));
        Assert.Equal("IgnoreNew", Value("MultipleInstancesPolicy"));
        Assert.Equal("false", Value("AllowHardTerminate"));
        Assert.Equal("false", Value("WakeToRun"));
        Assert.Equal("false", Value("Hidden"));
        Assert.Equal(Exe, Value("Command"));
        Assert.Equal("--background-check podcast", Value("Arguments"));
        Assert.Equal(Path.GetDirectoryName(Exe), Value("WorkingDirectory"));
        Assert.True(BackgroundTaskPolicy.IsOwned(xml, MonitorKind.Podcast, Exe, Sid));
        Assert.DoesNotContain(root.Descendants(), element => element.Name.LocalName.Contains("Password", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(0)] [InlineData(-1)] [InlineData(2)] [InlineData(721)]
    public void UnsupportedIntervalsAreRejected(int minutes) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => BackgroundTaskPolicy.CreateXml(MonitorKind.Rss, minutes, Exe, Sid, Start));

    [Fact]
    public void OnlyCurrentInstalledExeCanRegister()
    {
        var installed = Path.GetDirectoryName(Exe)!;
        Assert.True(BackgroundTaskPolicy.IsInstalledExecutable(Exe, installed));
        Assert.False(BackgroundTaskPolicy.IsInstalledExecutable(Path.Combine(installed, "bin", "ARSS.exe"), installed));
        Assert.False(BackgroundTaskPolicy.IsInstalledExecutable(Path.Combine(installed, "ARSS-helper.exe"), installed));
        Assert.False(BackgroundTaskPolicy.IsInstalledExecutable(Exe, null));
    }

    [Fact]
    public void CommandRequiresExactKindAndNoExtraArguments()
    {
        Assert.True(BackgroundTaskPolicy.TryParseArguments(["--background-check", "rss"], out var kind));
        Assert.Equal(MonitorKind.Rss, kind);
        Assert.True(BackgroundTaskPolicy.TryParseArguments(["--background-check", "podcast"], out kind));
        Assert.Equal(MonitorKind.Podcast, kind);
        Assert.False(BackgroundTaskPolicy.TryParseArguments(["--background-check", "rss & calc"], out _));
        Assert.False(BackgroundTaskPolicy.TryParseArguments(["--background-check", "rss", "extra"], out _));
        Assert.False(BackgroundTaskPolicy.TryParseArguments(["--background-check"], out _));
    }

    [Fact]
    public void OwnershipRejectsForeignUserPathKindOrAdditionalActions()
    {
        var xml = BackgroundTaskPolicy.CreateXml(MonitorKind.Rss, 5, Exe, Sid, Start);
        Assert.False(BackgroundTaskPolicy.IsOwned(xml, MonitorKind.Podcast, Exe, Sid));
        Assert.False(BackgroundTaskPolicy.IsOwned(xml, MonitorKind.Rss, Exe, Sid + "2"));
        Assert.False(BackgroundTaskPolicy.IsOwned(xml, MonitorKind.Rss, Path.Combine(Path.GetTempPath(), "foreign", "ARSS.exe"), Sid));
        Assert.False(BackgroundTaskPolicy.IsOwned(xml.Replace(BackgroundTaskPolicy.Owner, "Other owner", StringComparison.Ordinal), MonitorKind.Rss, Exe, Sid));
        Assert.False(BackgroundTaskPolicy.IsOwned(xml.Replace("</Actions>", "<Exec><Command>other.exe</Command></Exec></Actions>", StringComparison.Ordinal), MonitorKind.Rss, Exe, Sid));
        Assert.False(BackgroundTaskPolicy.IsOwned("<!DOCTYPE Task [<!ENTITY x SYSTEM 'file:///secret'>]><Task>&x;</Task>", MonitorKind.Rss, Exe, Sid));
    }

    [Fact]
    public void WindowsNormalizedXmlWithOmittedDefaultsRemainsOwnedAndCurrent()
    {
        var xml = WithoutSchemaDefaults();
        Assert.True(BackgroundTaskPolicy.IsOwned(xml, MonitorKind.Rss, Exe, Sid));
        Assert.True(BackgroundTaskPolicy.IsCurrentSchedule(xml, 5));
        Assert.False(BackgroundTaskPolicy.IsCurrentSchedule(xml, 10));
        Assert.False(BackgroundTaskPolicy.IsOwned(xml, MonitorKind.Podcast, Exe, Sid));
        Assert.False(BackgroundTaskPolicy.IsOwned(xml, MonitorKind.Rss, Exe, Sid + "2"));
        Assert.False(BackgroundTaskPolicy.IsOwned(xml.Replace(BackgroundTaskPolicy.Owner, "Other", StringComparison.Ordinal), MonitorKind.Rss, Exe, Sid));
        Assert.False(BackgroundTaskPolicy.IsOwned(xml.Replace("--background-check rss", "--background-check podcast", StringComparison.Ordinal), MonitorKind.Rss, Exe, Sid));
    }

    [Theory]
    [InlineData("LeastPrivilege", true)]
    [InlineData("HighestAvailable", false)]
    [InlineData("Unknown", false)]
    [InlineData("", false)]
    public void ExplicitRunLevelMustStillBeLeastPrivilege(string level, bool owned)
    {
        var document = XDocument.Parse(WithoutSchemaDefaults());
        XNamespace ns = BackgroundTaskPolicy.XmlNamespace;
        document.Descendants(ns + "Principal").Single().Add(new XElement(ns + "RunLevel", level));
        Assert.Equal(owned, BackgroundTaskPolicy.IsOwned(document.ToString(), MonitorKind.Rss, Exe, Sid));
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("true", null, true)]
    [InlineData(null, "true", true)]
    [InlineData("true", "true", true)]
    [InlineData("false", null, false)]
    [InlineData(null, "false", false)]
    [InlineData("false", "true", false)]
    [InlineData("true", "false", false)]
    [InlineData("unknown", null, false)]
    [InlineData(null, "unknown", false)]
    [InlineData("", null, false)]
    [InlineData(null, "", false)]
    public void EnabledDefaultsApplyOnlyToMissingElements(string? triggerEnabled, string? taskEnabled, bool current)
    {
        var document = XDocument.Parse(WithoutSchemaDefaults());
        XNamespace ns = BackgroundTaskPolicy.XmlNamespace;
        if (triggerEnabled is not null)
            document.Descendants(ns + "TimeTrigger").Single().Add(new XElement(ns + "Enabled", triggerEnabled));
        if (taskEnabled is not null)
            document.Root!.Element(ns + "Settings")!.Add(new XElement(ns + "Enabled", taskEnabled));
        Assert.Equal(current, BackgroundTaskPolicy.IsCurrentSchedule(document.ToString(), 5));
    }

    [Fact]
    public void EquivalentNormalizedDurationDoesNotResetSchedule()
    {
        var xml = BackgroundTaskPolicy.CreateXml(MonitorKind.Rss, 60, Exe, Sid, Start);
        Assert.True(BackgroundTaskPolicy.IsCurrentSchedule(xml.Replace("PT60M", "PT1H", StringComparison.Ordinal), 60));
        Assert.False(BackgroundTaskPolicy.IsCurrentSchedule(xml.Replace("PT60M", "invalid", StringComparison.Ordinal), 60));
        Assert.False(BackgroundTaskPolicy.IsCurrentSchedule(xml, 0));
        Assert.False(BackgroundTaskPolicy.IsCurrentSchedule("<Task>", 5));
        Assert.False(BackgroundTaskPolicy.IsCurrentSchedule("<!DOCTYPE Task [<!ENTITY x SYSTEM 'file:///secret'>]><Task>&x;</Task>", 5));
    }

    private static string WithoutSchemaDefaults()
    {
        var document = XDocument.Parse(BackgroundTaskPolicy.CreateXml(MonitorKind.Rss, 5, Exe, Sid, Start));
        XNamespace ns = BackgroundTaskPolicy.XmlNamespace;
        document.Descendants(ns + "RunLevel").Remove();
        document.Descendants(ns + "Enabled").Remove();
        return document.ToString(SaveOptions.DisableFormatting);
    }

    [Fact]
    public void TaskNamesArePerUserAndStrictlyBounded()
    {
        Assert.NotEqual(BackgroundTaskPolicy.TaskName(MonitorKind.Rss, Sid), BackgroundTaskPolicy.TaskName(MonitorKind.Podcast, Sid));
        Assert.NotEqual(BackgroundTaskPolicy.TaskName(MonitorKind.Rss, Sid), BackgroundTaskPolicy.TaskName(MonitorKind.Rss, Sid + "2"));
        Assert.Throws<ArgumentException>(() => BackgroundTaskPolicy.TaskName(MonitorKind.Rss, "user\\path"));
        Assert.Throws<ArgumentException>(() => BackgroundTaskPolicy.CreateXml(MonitorKind.Rss, 5, "ARSS.exe", Sid, Start));
        Assert.Throws<ArgumentException>(() => BackgroundTaskPolicy.CreateXml(MonitorKind.Rss, 5, Exe + " --arg", Sid, Start));
    }
}
