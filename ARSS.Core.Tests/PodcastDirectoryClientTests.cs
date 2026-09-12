using System.Globalization;
using System.Net;
using System.Text;
using ARSS.Core.Directories;

namespace ARSS.Core.Tests;

public sealed class PodcastDirectoryClientTests
{
    private static readonly DirectoryEntry Target = new(
        "Srdce nevidomého dopraváka",
        new Uri("https://feeds.castos.com/79gk3"),
        "Pavel Vlček");

    [Fact]
    public async Task PartialMultiwordSearchUsesBoundedUsefulAppleVariants()
    {
        var source = new RecordingSource(url =>
        {
            if (url.Host == "api.podcastindex.org")
            {
                return [];
            }

            return QueryParameter(url, "term") == "srdce" ? [Target] : [];
        });
        using var client = new PodcastDirectoryClient(source);

        var results = await client.SearchAsync(
            "  srdce   nevi  ",
            CultureInfo.GetCultureInfo("cs-CZ"));

        Assert.Equal(Target, results[0]);
        Assert.Equal(
            ["srdce nevi", "srdce", "nevi"],
            source.Requests
                .Where(url => url.Host == "itunes.apple.com")
                .Select(url => QueryParameter(url, "term")));
        Assert.All(
            source.Requests.Where(url => url.Host == "itunes.apple.com"),
            url => Assert.Equal("CZ", QueryParameter(url, "country")));
        Assert.Equal(
            "srdce nevi",
            QueryParameter(source.Requests[0], "term"));
        Assert.Equal("/search", source.Requests[0].AbsolutePath);
        Assert.Equal(
            ["srdce nevi", "srdce", "nevi"],
            PodcastDirectoryClient.SearchVariants("  srdce   nevi  "));
        Assert.Equal(
            ["jeden dva tři čtyři pět", "jeden dva tři čtyři", "jeden", "čtyři"],
            PodcastDirectoryClient.SearchVariants("jeden dva tři čtyři pět"));
    }

    [Theory]
    [InlineData("srdce")]
    [InlineData("srdce nevi")]
    [InlineData("srdce nevidomého")]
    [InlineData("srdce nevidomeho")]
    public void RelevantPodcastRanksAheadOfPartialAndAuthorOnlyMatches(string query)
    {
        var candidates = new[]
        {
            new DirectoryEntry(
                "Otcovo srdce pre Slovensko",
                new Uri("https://example.test/other.xml"),
                "Jiný autor"),
            new DirectoryEntry(
                "Nesouvisející výsledek",
                new Uri("https://example.test/noise.xml"),
                "Srdce"),
            Target,
        };

        var ranked = candidates
            .Select((entry, order) => new
            {
                Entry = entry,
                Order = order,
                Score = PodcastDirectoryClient.RelevanceScore(entry, query),
            })
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Order)
            .Select(item => item.Entry)
            .ToArray();

        Assert.Equal(Target, ranked[0]);
    }

    [Fact]
    public async Task CanonicalFeedsAreMergedBetterMetadataWinsAndNonDefaultPortsRemainDistinct()
    {
        var generic = new DirectoryEntry(
            "Obecný záznam",
            new Uri("http://Example.com:80/feed/"));
        var secure = new DirectoryEntry(
            Target.Title,
            new Uri("https://example.com/feed"),
            Target.Detail);
        var nonDefaultPort = new DirectoryEntry(
            "Archiv na jiném portu",
            new Uri("http://example.com:443/feed"));
        var source = new RecordingSource(url =>
            url.Host == "api.podcastindex.org"
                ? [generic, nonDefaultPort]
                : [secure]);
        using var client = new PodcastDirectoryClient(source);

        var results = await client.SearchAsync(
            "srdce nevidomého",
            CultureInfo.GetCultureInfo("cs-CZ"));

        Assert.Equal(2, results.Count);
        Assert.Equal(secure, results[0]);
        Assert.Contains(nonDefaultPort, results);
        Assert.DoesNotContain(generic, results);
    }

    [Fact]
    public void ParserSupportsAppleAndPodcastIndexShapesAndFiltersUnsafeDuplicates()
    {
        const string apple = """
            {
              "results": [
                {"feedUrl":"http://EXAMPLE.test:80/feed/","collectionName":"One"},
                {"feedUrl":"https://example.test/feed","collectionName":"Duplicate"},
                {"feedUrl":"https://user:secret@example.test/private","collectionName":"Credentials"},
                {"feedUrl":"file:///secret","collectionName":"Local"},
                {"feedUrl":"https://two.test/feed","trackName":"Two","artistName":"Author"},
                {"feedUrl":"https://fallback.test/feed"}
              ]
            }
            """;

        var appleEntries = HttpPodcastDirectorySource.ParseResponse(
            Encoding.UTF8.GetBytes(apple));

        Assert.Collection(
            appleEntries,
            entry => Assert.Equal(("One", "http://example.test/feed/", ""),
                (entry.Title, entry.Url.AbsoluteUri, entry.Detail)),
            entry => Assert.Equal(("Two", "https://two.test/feed", "Author"),
                (entry.Title, entry.Url.AbsoluteUri, entry.Detail)),
            entry => Assert.Equal(("fallback.test", "https://fallback.test/feed", ""),
                (entry.Title, entry.Url.AbsoluteUri, entry.Detail)));

        const string podcastIndexWithInvalidAppleMember = """
            {"results":null,"feeds":[
              {"url":"https://example.test/podcast.xml","title":"Accessible podcast","author":"Example author"}
            ]}
            """;
        var withBom = Encoding.UTF8.GetPreamble()
            .Concat(Encoding.UTF8.GetBytes(podcastIndexWithInvalidAppleMember))
            .ToArray();

        var podcastIndexEntries = HttpPodcastDirectorySource.ParseResponse(withBom);

        var entry = Assert.Single(podcastIndexEntries);
        Assert.Equal("Accessible podcast", entry.Title);
        Assert.Equal("https://example.test/podcast.xml", entry.Url.AbsoluteUri);
        Assert.Equal("Example author", entry.Detail);
    }

    [Fact]
    public void PublicPodcastIndexAppleReplacementShapeIsParsed()
    {
        const string publicPodcastIndex = """
            {"resultCount":1,"results":[{
              "feedUrl":"https://example.test/public-podcast.xml",
              "collectionName":"Public Podcast Index result",
              "artistName":"Example author"
            }]}
            """;

        var entry = Assert.Single(HttpPodcastDirectorySource.ParseResponse(
            Encoding.UTF8.GetBytes(publicPodcastIndex)));

        Assert.Equal("Public Podcast Index result", entry.Title);
        Assert.Equal("https://example.test/public-podcast.xml", entry.Url.AbsoluteUri);
        Assert.Equal("Example author", entry.Detail);
    }

    [Fact]
    public void ParserRejectsInvalidJsonAndBoundsProviderItems()
    {
        Assert.Throws<InvalidDataException>(() =>
            HttpPodcastDirectorySource.ParseResponse(Encoding.UTF8.GetBytes("[1,2,3]")));
        Assert.Throws<InvalidDataException>(() =>
            HttpPodcastDirectorySource.ParseResponse(Encoding.UTF8.GetBytes("{")));

        var results = string.Join(
            ',',
            Enumerable.Range(0, 250).Select(index =>
                $$"""{"feedUrl":"https://example{{index}}.test/feed","collectionName":"{{index}}"}"""));
        var payload = Encoding.UTF8.GetBytes($$"""{"results":[{{results}}]}""");

        Assert.Equal(200, HttpPodcastDirectorySource.ParseResponse(payload).Count);
    }

    [Fact]
    public async Task HttpSourceFollowsSafeRelativeRedirectAndParsesResponse()
    {
        var handler = new RecordingHandler((_, call) => call == 1
            ? Redirect("/final")
            : JsonResponse("""
                {"results":[{"feedUrl":"https://example.test/feed","collectionName":"Example"}]}
                """));
        using var source = new HttpPodcastDirectorySource(handler);

        var results = await source.SearchAsync(new Uri("https://directory.test/start"));

        Assert.Equal("Example", Assert.Single(results).Title);
        Assert.Equal(
            ["https://directory.test/start", "https://directory.test/final"],
            handler.Requests.Select(url => url.AbsoluteUri));
    }

    [Fact]
    public async Task HttpSourceRejectsCredentialsAndHttpsDowngrade()
    {
        using var initialCredentials = new HttpPodcastDirectorySource(new RecordingHandler(
            (_, _) => JsonResponse("{\"results\":[]}")));
        await Assert.ThrowsAsync<ArgumentException>(() => initialCredentials.SearchAsync(
            new Uri("https://user:secret@directory.test/search")));

        var redirectHandler = new RecordingHandler((_, _) =>
            Redirect("http://directory.test/insecure"));
        using var downgrade = new HttpPodcastDirectorySource(redirectHandler);
        await Assert.ThrowsAsync<HttpRequestException>(() => downgrade.SearchAsync(
            new Uri("https://directory.test/search")));
        Assert.Single(redirectHandler.Requests);

        using var redirectCredentials = new HttpPodcastDirectorySource(new RecordingHandler(
            (_, _) => Redirect("https://user:secret@directory.test/private")));
        await Assert.ThrowsAsync<ArgumentException>(() => redirectCredentials.SearchAsync(
            new Uri("https://directory.test/search")));
    }

    [Fact]
    public async Task HttpSourceEnforcesDeclaredAndStreamingResponseLimits()
    {
        using var declared = new HttpPodcastDirectorySource(
            new RecordingHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[9]),
            }),
            maximumResponseBytes: 8);
        await Assert.ThrowsAsync<InvalidDataException>(() => declared.SearchAsync(
            new Uri("https://directory.test/declared")));

        using var streamed = new HttpPodcastDirectorySource(
            new RecordingHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new UnknownLengthContent(new byte[9]),
            }),
            maximumResponseBytes: 8);
        await Assert.ThrowsAsync<InvalidDataException>(() => streamed.SearchAsync(
            new Uri("https://directory.test/streamed")));
    }

    [Fact]
    public async Task HttpSourceStopsAtRedirectLimit()
    {
        var handler = new RecordingHandler((_, call) => Redirect($"/redirect-{call}"));
        using var source = new HttpPodcastDirectorySource(handler);

        await Assert.ThrowsAsync<HttpRequestException>(() => source.SearchAsync(
            new Uri("https://directory.test/start")));

        Assert.Equal(6, handler.Requests.Count);
    }

    [Fact]
    public async Task UsefulPodcastIndexResultSurvivesAppleFailure()
    {
        var expected = new HttpRequestException("Apple is unavailable.");
        var source = new RecordingSource(url =>
        {
            if (url.Host == "api.podcastindex.org")
            {
                return [Target];
            }

            throw expected;
        });
        using var client = new PodcastDirectoryClient(source);

        var results = await client.SearchAsync(
            "srdce nevi",
            CultureInfo.GetCultureInfo("cs-CZ"));

        Assert.Equal(Target, Assert.Single(results));
        Assert.Equal(2, source.Requests.Count);
    }

    [Fact]
    public async Task PodcastIndexFailureDoesNotHideUsefulAppleFallback()
    {
        var source = new RecordingSource(url =>
        {
            if (url.Host == "api.podcastindex.org")
            {
                throw new HttpRequestException("Podcast Index is unavailable.");
            }

            return QueryParameter(url, "term") == "srdce" ? [Target] : [];
        });
        using var client = new PodcastDirectoryClient(source);

        var results = await client.SearchAsync(
            "srdce nevi",
            CultureInfo.GetCultureInfo("cs-CZ"));

        Assert.Equal(Target, Assert.Single(results));
    }

    [Fact]
    public async Task FailedAppleFallbackIsSurfacedWhenEarlierResultsAreNotUseful()
    {
        var expected = new HttpRequestException("Apple fallback is unavailable.");
        var noise = new DirectoryEntry(
            "Nesouvisející výsledek",
            new Uri("https://example.test/noise.xml"));
        var source = new RecordingSource(url =>
        {
            if (url.Host == "api.podcastindex.org" ||
                QueryParameter(url, "term") == "srdce nevi")
            {
                return [noise];
            }

            throw expected;
        });
        using var client = new PodcastDirectoryClient(source);

        var thrown = await Assert.ThrowsAsync<HttpRequestException>(() => client.SearchAsync(
            "srdce nevi",
            CultureInfo.GetCultureInfo("cs-CZ")));

        Assert.Same(expected, thrown);
        Assert.Equal(3, source.Requests.Count);
    }

    [Fact]
    public async Task SearchResultsAreBoundedAndCancellationIsNotSuppressed()
    {
        var many = Enumerable.Range(0, 100)
            .Select(index => new DirectoryEntry(
                $"Feed {index}",
                new Uri($"https://example{index}.test/feed")))
            .ToArray();
        using var boundedClient = new PodcastDirectoryClient(new RecordingSource(url =>
            url.Host == "api.podcastindex.org" ? many : []));

        Assert.Equal(DirectorySearch.MaximumResults, (await boundedClient.SearchAsync("feed")).Count);

        using var cancellationClient = new PodcastDirectoryClient(new RecordingSource(_ => []));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cancellationClient.SearchAsync("feed", cancellationToken: cancellation.Token));
    }

    private static string QueryParameter(Uri url, string name)
    {
        foreach (var parameter in url.Query.TrimStart('?').Split('&'))
        {
            var parts = parameter.Split('=', 2);
            if (parts.Length > 0 && parts[0] == name)
            {
                return parts.Length == 1
                    ? string.Empty
                    : Uri.UnescapeDataString(parts[1].Replace('+', ' '));
            }
        }

        return string.Empty;
    }

    private static HttpResponseMessage JsonResponse(string payload) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(payload, Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage Redirect(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return response;
    }

    private sealed class RecordingSource(
        Func<Uri, IReadOnlyList<DirectoryEntry>> response) : IPodcastDirectorySource
    {
        public List<Uri> Requests { get; } = [];

        public Task<IReadOnlyList<DirectoryEntry>> SearchAsync(
            Uri url,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(url);
            return Task.FromResult(response(url));
        }
    }

    private sealed class RecordingHandler(
        Func<HttpRequestMessage, int, HttpResponseMessage> response) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request.RequestUri!);
            return Task.FromResult(response(request, Requests.Count));
        }
    }

    private sealed class UnknownLengthContent(byte[] payload) : HttpContent
    {
        protected override Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context) => stream.WriteAsync(payload).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
