using System.Net;
using System.Net.Http.Headers;

namespace ARSS.Core.Guide;

public interface IGuideDataSource
{
    Task<byte[]> GetAsync(Uri url, string accept, CancellationToken cancellationToken = default);
}

public sealed class GuideHttpClient : IGuideDataSource, IDisposable
{
    public const int MaximumResponseBytes = 8 * 1024 * 1024;

    private readonly HttpClient _http;

    public GuideHttpClient(HttpMessageHandler? handler = null)
    {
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

    public async Task<byte[]> GetAsync(
        Uri url,
        string accept,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentException.ThrowIfNullOrWhiteSpace(accept);
        var current = url;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var redirect = 0; redirect <= 5; redirect++)
        {
            RequireHttps(current);
            if (!visited.Add(current.AbsoluteUri))
            {
                throw new HttpRequestException("Guide redirect loop detected.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.ParseAdd("ARSS-Windows/1.0");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
            using var response = await _http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                if (redirect == 5 || response.Headers.Location is null)
                {
                    throw new HttpRequestException("Guide redirect limit exceeded.", null, response.StatusCode);
                }

                var next = response.Headers.Location.IsAbsoluteUri
                    ? response.Headers.Location
                    : new Uri(current, response.Headers.Location);
                if (next.Scheme != Uri.UriSchemeHttps)
                {
                    throw new HttpRequestException("Guide HTTPS downgrade redirect rejected.");
                }

                current = next;
                continue;
            }

            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaximumResponseBytes)
            {
                throw new InvalidDataException("Guide response exceeds the size limit.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var output = new MemoryStream();
            var buffer = new byte[81920];
            while (true)
            {
                var remaining = MaximumResponseBytes + 1 - checked((int)output.Length);
                var read = await stream.ReadAsync(
                    buffer.AsMemory(0, Math.Min(buffer.Length, remaining)),
                    cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                output.Write(buffer, 0, read);
                if (output.Length > MaximumResponseBytes)
                {
                    throw new InvalidDataException("Guide response exceeds the size limit.");
                }
            }

            return output.ToArray();
        }

        throw new HttpRequestException("Guide redirect limit exceeded.");
    }

    private static void RequireHttps(Uri url)
    {
        if (!url.IsAbsoluteUri || url.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(url.UserInfo))
        {
            throw new ArgumentException("Guide URL must be an absolute HTTPS URL without credentials.");
        }
    }

    public void Dispose() => _http.Dispose();
}
