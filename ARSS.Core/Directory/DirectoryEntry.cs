namespace ARSS.Core.Directories;

public sealed record DirectoryEntry
{
    public DirectoryEntry(string title, Uri url, string detail = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(detail);
        if (!url.IsAbsoluteUri ||
            (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(url.UserInfo))
        {
            throw new ArgumentException(
                "Directory URLs must be absolute HTTP or HTTPS URLs without credentials.",
                nameof(url));
        }

        Title = title.Trim();
        Url = url;
        Detail = detail.Trim();
    }

    public string Title { get; }

    public Uri Url { get; }

    public string Detail { get; }
}
