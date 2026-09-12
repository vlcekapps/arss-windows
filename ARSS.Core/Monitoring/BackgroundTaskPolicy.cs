using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using ARSS.Core.Storage;

namespace ARSS.Core.Monitoring;

/// <summary>Pure policy for ARSS-owned, least-privilege Windows scheduled tasks.</summary>
public static class BackgroundTaskPolicy
{
    public const string Owner = "ARSS.69BC88EB-EBFA-4DA7-90D6-4B7370F2ACF3.Background.v1";
    public const string VoiceOwner = Owner + ".Voice";
    public const string XmlNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    public static string TaskName(MonitorKind kind, string userSid, bool voice = false)
    {
        ValidateSid(userSid);
        return $"ARSS-{userSid}-{(voice ? "voice-" : string.Empty)}{KindArgument(kind)}";
    }

    public static string KindArgument(MonitorKind kind) => kind switch
    {
        MonitorKind.Rss => "rss",
        MonitorKind.Podcast => "podcast",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static bool TryParseArguments(IReadOnlyList<string> arguments, out MonitorKind kind, bool voice = false)
    {
        kind = MonitorKind.Rss;
        if (arguments.Count != 2 || arguments[0] != CommandArgument(voice)) return false;
        if (arguments[1] == "rss") return true;
        if (arguments[1] != "podcast") return false;
        kind = MonitorKind.Podcast;
        return true;
    }

    public static int Interval(AppSettings settings, MonitorKind kind, bool voice = false) =>
        voice ? VoiceNotificationPolicy.Interval(settings, kind) :
        AppSettings.NormalizeCheckInterval(kind switch
        {
            MonitorKind.Rss => settings.RssCheckIntervalMinutes,
            MonitorKind.Podcast => settings.PodcastCheckIntervalMinutes,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        });

    public static bool ShouldSchedule(AppSettings settings, MonitorKind kind, bool voice = false) =>
        (voice ? settings.VoiceBackgroundChecksEnabled : settings.BackgroundChecksEnabled) &&
        Interval(settings, kind, voice) != AppSettings.CheckManually;

    public static string CreateXml(
        MonitorKind kind, int intervalMinutes, string executablePath, string userSid,
        DateTimeOffset start, bool voice = false)
    {
        if (AppSettings.NormalizeCheckInterval(intervalMinutes) != intervalMinutes || intervalMinutes == 0)
            throw new ArgumentOutOfRangeException(nameof(intervalMinutes));
        ValidateExecutable(executablePath);
        ValidateSid(userSid);
        XNamespace ns = XmlNamespace;
        XElement E(string name, object content) => new(ns + name, content);
        var document = new XDocument(new XElement(ns + "Task", new XAttribute("version", "1.2"),
            E("RegistrationInfo", new object[] { E("Source", voice ? VoiceOwner : Owner),
                E("Description", voice ? "ARSS optional voice feed checks after closing the reader" : "ARSS optional feed checks after closing the reader") }),
            E("Triggers", E("TimeTrigger", new object[] {
                E("Repetition", new object[] { E("Interval", $"PT{intervalMinutes}M"), E("StopAtDurationEnd", "false") }),
                E("StartBoundary", start.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture)), E("Enabled", "true") })),
            E("Principals", new XElement(ns + "Principal", new XAttribute("id", "Author"),
                E("UserId", userSid), E("LogonType", "InteractiveToken"), E("RunLevel", "LeastPrivilege"))),
            E("Settings", new object[] {
                E("MultipleInstancesPolicy", "IgnoreNew"), E("DisallowStartIfOnBatteries", "false"),
                E("StopIfGoingOnBatteries", "false"), E("AllowHardTerminate", "false"),
                E("StartWhenAvailable", "true"), E("RunOnlyIfNetworkAvailable", "true"),
                E("Enabled", "true"), E("Hidden", "false"), E("WakeToRun", "false"),
                E("ExecutionTimeLimit", "PT0S"), E("Priority", "7") }),
            new XElement(ns + "Actions", new XAttribute("Context", "Author"),
                E("Exec", new object[] { E("Command", executablePath),
                    E("Arguments", $"{CommandArgument(voice)} {KindArgument(kind)}"),
                    E("WorkingDirectory", Path.GetDirectoryName(executablePath)!) }))));
        return document.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>Never overwrite/remove a same-named task created by something else.</summary>
    public static bool IsOwned(string xml, MonitorKind kind, string executablePath, string userSid, bool voice = false)
    {
        try
        {
            ValidateExecutable(executablePath);
            ValidateSid(userSid);
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64 * 1024 });
            var root = XDocument.Load(reader).Root;
            XNamespace ns = XmlNamespace;
            var actions = root?.Element(ns + "Actions")?.Elements().ToArray();
            var principal = root?.Element(ns + "Principals")?.Elements().ToArray();
            return root?.Name == ns + "Task" &&
                root.Element(ns + "RegistrationInfo")?.Element(ns + "Source")?.Value == (voice ? VoiceOwner : Owner) &&
                principal is { Length: 1 } && principal[0].Element(ns + "UserId")?.Value == userSid &&
                principal[0].Element(ns + "LogonType")?.Value == "InteractiveToken" &&
                // Task Scheduler omits schema-default values when returning XML.
                // Only absence means LeastPrivilege; never accept another level.
                (principal[0].Element(ns + "RunLevel")?.Value ?? "LeastPrivilege") == "LeastPrivilege" &&
                actions is { Length: 1 } && actions[0].Name == ns + "Exec" &&
                string.Equals(actions[0].Element(ns + "Command")?.Value, executablePath, StringComparison.OrdinalIgnoreCase) &&
                actions[0].Element(ns + "Arguments")?.Value == $"{CommandArgument(voice)} {KindArgument(kind)}";
        }
        catch (Exception error) when (error is XmlException or ArgumentException)
        {
            return false;
        }
    }

    public static bool IsCurrentSchedule(string xml, int intervalMinutes)
    {
        if (intervalMinutes == AppSettings.CheckManually ||
            AppSettings.NormalizeCheckInterval(intervalMinutes) != intervalMinutes) return false;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64 * 1024 });
            var task = XDocument.Load(reader).Root;
            XNamespace ns = XmlNamespace;
            if (task?.Name != ns + "Task") return false;
            var triggers = task.Element(ns + "Triggers")?.Elements().ToArray();
            if (triggers is not { Length: 1 } || triggers[0].Name != ns + "TimeTrigger") return false;
            var trigger = triggers[0];
            var interval = trigger.Element(ns + "Repetition")?.Element(ns + "Interval")?.Value;
            return interval is not null && XmlConvert.ToTimeSpan(interval) == TimeSpan.FromMinutes(intervalMinutes) &&
                // Enabled defaults to true in both schema locations. An explicit
                // false, empty or unknown value is not the requested enabled task.
                (trigger.Element(ns + "Enabled")?.Value ?? "true") == "true" &&
                (task.Element(ns + "Settings")?.Element(ns + "Enabled")?.Value ?? "true") == "true";
        }
        catch (Exception error) when (error is XmlException or ArgumentException or FormatException or OverflowException)
        {
            return false;
        }
    }

    public static bool IsInstalledExecutable(string? currentExecutable, string? installDirectory)
    {
        if (string.IsNullOrWhiteSpace(currentExecutable) || string.IsNullOrWhiteSpace(installDirectory)) return false;
        try
        {
            return string.Equals(Path.GetFullPath(currentExecutable),
                Path.GetFullPath(Path.Combine(installDirectory, "ARSS.exe")), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static void ValidateExecutable(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        if (!Path.IsPathFullyQualified(executablePath) ||
            !Path.GetFileName(executablePath).Equals("ARSS.exe", StringComparison.OrdinalIgnoreCase) ||
            executablePath.Any(character => char.IsControl(character) || character == '"'))
            throw new ArgumentException("A fully qualified installed ARSS executable is required.", nameof(executablePath));
    }

    private static string CommandArgument(bool voice) => voice ? "--background-voice-check" : "--background-check";

    private static void ValidateSid(string userSid)
    {
        if (string.IsNullOrWhiteSpace(userSid) || !userSid.StartsWith("S-1-", StringComparison.Ordinal) ||
            userSid.Length > 184 || userSid.Skip(4).Any(character => !char.IsAsciiDigit(character) && character != '-'))
            throw new ArgumentException("A Windows user SID is required.", nameof(userSid));
    }
}
