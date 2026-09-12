namespace ARSS.Core.Guide;

/// <summary>An immutable, safe snapshot for a programme detail. It never loads a web page.</summary>
public sealed record GuideProgramDetails(
    string Title,
    string StationName,
    DateTimeOffset Start,
    DateTimeOffset? End,
    string Description,
    GuideAudioDescriptionState AudioDescription,
    Uri? ProgramUrl,
    Uri? ArchiveUrl)
{
    public static GuideProgramDetails Create(GuideProgram program, GuideStation station)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(station);
        var start = Local(program.StartMillis);
        var end = program.EndMillis is { } endMillis && endMillis > program.StartMillis
            ? Local(endMillis) : (DateTimeOffset?)null;
        var programUrl = SafeWebLink(program.ProgramUrl);
        var archiveUrl = SafeWebLink(program.ArchiveUrl);
        if (programUrl is not null && archiveUrl is not null &&
            string.Equals(programUrl.AbsoluteUri, archiveUrl.AbsoluteUri, StringComparison.Ordinal))
            archiveUrl = null;

        return new(program.Title, station.DisplayName, start, end, program.Description,
            GuidePresentation.AudioDescriptionState(program), programUrl, archiveUrl);
    }

    // Check again at the presentation boundary: provider data must never launch
    // a file, executable, custom protocol, or a URL containing credentials.
    public static Uri? SafeWebLink(Uri? url) =>
        url is { IsAbsoluteUri: true } && url.Scheme is "https" or "http" &&
        !string.IsNullOrWhiteSpace(url.Host) && string.IsNullOrEmpty(url.UserInfo) ? url : null;

    private static DateTimeOffset Local(long milliseconds) => TimeZoneInfo.ConvertTime(
        DateTimeOffset.FromUnixTimeMilliseconds(milliseconds), GuidePresentation.PragueTimeZone);
}
