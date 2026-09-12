namespace ARSS.Core.Guide;

public enum GuideMedium
{
    Television,
    Radio,
}

public enum GuideSourceRole
{
    Discovery,
    Schedule,
}

public enum GuideSourceFormat
{
    Json,
    Xml,
    Html,
}

public sealed record GuideSource(
    string Id,
    GuideMedium Medium,
    GuideSourceRole Role,
    Uri BaseUrl,
    GuideSourceFormat Format,
    int Priority,
    bool Enabled);

public sealed record GuideProvider(
    string? Id = null,
    string? Name = null,
    string? Channel = null,
    string? Slug = null);

public sealed record GuideStation(
    string Id,
    GuideMedium Medium,
    string DisplayName,
    int SortOrder,
    string Family,
    IReadOnlyList<string> Aliases,
    IReadOnlyDictionary<string, GuideProvider> Providers)
{
    public override string ToString() => DisplayName;
}

public sealed record GuideProgram(
    string Id,
    long StartMillis,
    long? EndMillis,
    string Title,
    string Description,
    bool AudioDescription,
    bool AudioDescriptionKnown,
    Uri? ProgramUrl,
    Uri? ArchiveUrl);
