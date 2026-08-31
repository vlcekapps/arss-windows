using System.Net;
using System.Net.Http.Headers;

namespace ARSS.Core.Feeds;

public sealed class FeedClient : IDisposable
{
    private static readonly HttpStatusCode[] UserAgentRetryStatuses =
        [HttpStatusCode.Forbidden, HttpStatusCode.NotAcceptable];

    private readonly HttpClient _http;
    private readonly FeedParser _parser;

    public FeedClient(FeedParser? parser = null, HttpMessageHandler? handler = null)
    {
        _parser = parser ?? new FeedParser();
        handler ??= new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15),
        };
        _http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(35),
        };
    }

    public async Task<ParsedFeed> FetchAsync(Uri url, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        Exception? firstError = null;
        foreach (var userAgent in new[] { "ARSS-Windows/1.0", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) ARSS/1.0" })
        {
            try
            {
                var (payload, finalUrl) = await DownloadAsync(url, userAgent, cancellationToken).ConfigureAwait(false);
                return _parser.Parse(payload, finalUrl);
            }
            catch (HttpRequestException error) when (
                error.StatusCode is not null && UserAgentRetryStatuses.Contains(error.StatusCode.Value) && firstError is null)
            {
                firstError = error;
            }
        }

        throw firstError ?? new HttpRequestException("Feed download failed.");
    }

    private async Task<(byte[] Payload, Uri Url)> DownloadAsync(
        Uri initialUrl,
        string userAgent,
        CancellationToken cancellationToken)
    {
        RequireWebUrl(initialUrl);
        var current = initialUrl;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var redirect = 0; redirect <= 5; redirect++)
        {
            RequireWebUrl(current);
            if (!visited.Add(current.AbsoluteUri))
            {
                throw new HttpRequestException("Feed redirect loop detected.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.ParseAdd(userAgent);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/rss+xml"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/atom+xml", 0.9));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml", 0.8));
            using var response = await _http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            if (IsRedirect(response.StatusCode))
            {
                if (redirect == 5 || response.Headers.Location is null)
                {
                    throw new HttpRequestException("Feed redirect limit exceeded.", null, response.StatusCode);
                }

                var next = response.Headers.Location.IsAbsoluteUri
                    ? response.Headers.Location
                    : new Uri(current, response.Headers.Location);
                if (current.Scheme == Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttps)
                {
                    throw new HttpRequestException("HTTPS downgrade redirect rejected.");
                }

                current = next;
                continue;
            }

            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > FeedParser.DefaultMaximumBytes)
            {
                throw new InvalidDataException("Feed exceeds the response size limit.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var output = new MemoryStream();
            var buffer = new byte[81920];
            while (true)
            {
                var remaining = FeedParser.DefaultMaximumBytes + 1 - checked((int)output.Length);
                var read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining)), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                output.Write(buffer, 0, read);
                if (output.Length > FeedParser.DefaultMaximumBytes)
                {
                    throw new InvalidDataException("Feed exceeds the response size limit.");
                }
            }

            return (output.ToArray(), current);
        }

        throw new HttpRequestException("Feed redirect limit exceeded.");
    }

    private static void RequireWebUrl(Uri url)
    {
        if (!url.IsAbsoluteUri || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps) || !string.IsNullOrEmpty(url.UserInfo))
        {
            throw new ArgumentException("Feed URL must be an absolute HTTP(S) URL without credentials.");
        }
    }

    private static bool IsRedirect(HttpStatusCode code) => (int)code is 301 or 302 or 303 or 307 or 308;

    public void Dispose() => _http.Dispose();
}
