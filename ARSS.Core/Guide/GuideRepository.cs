using System.Globalization;
using System.Text;
using ARSS.Core.Infrastructure;

namespace ARSS.Core.Guide;

public sealed class GuideRepository : IDisposable
{
    private readonly ContractCatalog _catalog;
    private readonly IGuideDataSource _source;
    private readonly bool _ownsSource;
    private readonly GuideSource _centrumChannelsSource;
    private readonly GuideSource _centrumScheduleSource;
    private readonly GuideSource _ctScheduleSource;
    private readonly GuideSource _ctWebScheduleSource;
    private readonly GuideSource _rozhlasStationsSource;
    private readonly GuideSource _rozhlasScheduleSource;
    private readonly GuideSource _smsRadioScheduleSource;
    private readonly GuideSource _smsTelevisionScheduleSource;
    private readonly SemaphoreSlim _ctWebGate = new(1, 1);
    private readonly Dictionary<DateOnly, IReadOnlyDictionary<string, IReadOnlyList<GuideProgram>>> _ctWebCache = [];

    public GuideRepository(ContractCatalog catalog, IGuideDataSource? source = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _centrumChannelsSource = RequiredSource(
            "centrum.channels", GuideMedium.Television, GuideSourceRole.Discovery, GuideSourceFormat.Json);
        _centrumScheduleSource = RequiredSource(
            "centrum.schedule", GuideMedium.Television, GuideSourceRole.Schedule, GuideSourceFormat.Json);
        _ctScheduleSource = RequiredSource(
            "ct.schedule", GuideMedium.Television, GuideSourceRole.Schedule, GuideSourceFormat.Xml);
        _ctWebScheduleSource = RequiredSource(
            "ct.web-schedule", GuideMedium.Television, GuideSourceRole.Schedule, GuideSourceFormat.Html);
        _rozhlasStationsSource = RequiredSource(
            "rozhlas.stations", GuideMedium.Radio, GuideSourceRole.Discovery, GuideSourceFormat.Json);
        _rozhlasScheduleSource = RequiredSource(
            "rozhlas.schedule", GuideMedium.Radio, GuideSourceRole.Schedule, GuideSourceFormat.Json);
        _smsRadioScheduleSource = RequiredSource(
            "sms.radio-schedule", GuideMedium.Radio, GuideSourceRole.Schedule, GuideSourceFormat.Html);
        _smsTelevisionScheduleSource = RequiredSource(
            "sms.television-schedule", GuideMedium.Television, GuideSourceRole.Schedule, GuideSourceFormat.Html);
        _source = source ?? new GuideHttpClient();
        _ownsSource = source is null;
    }

    public IReadOnlyList<GuideStation> Stations(GuideMedium medium) => _catalog.ForMedium(medium);

    public async Task<IReadOnlyList<GuideStation>> RefreshStationsAsync(
        GuideMedium medium,
        CancellationToken cancellationToken = default)
    {
        var discoverySource = medium switch
        {
            GuideMedium.Television => _centrumChannelsSource,
            GuideMedium.Radio => _rozhlasStationsSource,
            _ => throw new ArgumentOutOfRangeException(nameof(medium)),
        };
        if (!discoverySource.Enabled)
        {
            return Stations(medium);
        }

        try
        {
            var live = medium switch
            {
                GuideMedium.Television => GuideParsers.ParseCentrumStations(
                    await _source.GetAsync(
                        discoverySource.BaseUrl,
                        Accept(discoverySource.Format),
                        cancellationToken).ConfigureAwait(false),
                    _catalog),
                GuideMedium.Radio => GuideParsers.ParseRozhlasStations(
                    await _source.GetAsync(
                        discoverySource.BaseUrl,
                        Accept(discoverySource.Format),
                        cancellationToken).ConfigureAwait(false),
                    _catalog),
                _ => throw new ArgumentOutOfRangeException(nameof(medium)),
            };
            if (live.Count == 0)
            {
                return Stations(medium);
            }

            var merged = live.ToDictionary(station => station.Id, StringComparer.Ordinal);
            foreach (var station in Stations(medium))
            {
                merged.TryAdd(station.Id, station);
            }

            return merged.Values.OrderBy(station => station.SortOrder).ToArray();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (IsSourceFailure(error))
        {
            return Stations(medium);
        }
    }

    public Task<IReadOnlyList<GuideProgram>> LoadProgramAsync(
        GuideStation station,
        DateOnly date,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(station);
        return station.Medium switch
        {
            GuideMedium.Television => LoadTelevisionAsync(station, date, cancellationToken),
            GuideMedium.Radio => LoadRadioAsync(station, date, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(station)),
        };
    }

    private async Task<IReadOnlyList<GuideProgram>> LoadTelevisionAsync(
        GuideStation station,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        Exception? lastFailure = null;
        var candidates = new List<ScheduleCandidate>();
        if (station.Providers.TryGetValue("ct", out var ct) && ct.Channel is { Length: > 0 } channel)
        {
            candidates.Add(new ScheduleCandidate(
                _ctScheduleSource,
                () => LoadCtXmlAsync(channel, date, cancellationToken)));
            candidates.Add(new ScheduleCandidate(
                _ctWebScheduleSource,
                () => LoadCtWebAsync(channel, date, cancellationToken)));
        }

        if (station.Providers.TryGetValue("centrum", out var centrum) && centrum.Id is { Length: > 0 } centrumId)
        {
            candidates.Add(new ScheduleCandidate(
                _centrumScheduleSource,
                () => LoadCentrumAsync(centrumId, date, cancellationToken)));
        }

        if (station.Providers.TryGetValue("sms", out var sms) && sms.Name is { Length: > 0 } smsName)
        {
            candidates.Add(new ScheduleCandidate(
                _smsTelevisionScheduleSource,
                () => LoadSmsAsync(_smsTelevisionScheduleSource, smsName, date, cancellationToken),
                AcceptEmpty: true));
        }

        foreach (var candidate in candidates
                     .Where(candidate => candidate.Source.Enabled)
                     .OrderBy(candidate => candidate.Source.Priority))
        {
            var values = await TryLoadAsync(candidate.Loader, error => lastFailure = error).ConfigureAwait(false);
            if (values is not null && (values.Count > 0 || candidate.AcceptEmpty))
            {
                return values;
            }
        }

        return lastFailure is null
            ? Array.Empty<GuideProgram>()
            : throw new InvalidDataException($"No guide source returned a usable schedule for {station.DisplayName}.", lastFailure);
    }

    private async Task<IReadOnlyList<GuideProgram>> LoadRadioAsync(
        GuideStation station,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        Exception? lastFailure = null;
        var candidates = new List<ScheduleCandidate>();
        if (station.Providers.TryGetValue("rozhlas", out var rozhlas) && rozhlas.Id is { Length: > 0 } stationId)
        {
            candidates.Add(new ScheduleCandidate(
                _rozhlasScheduleSource,
                () => LoadRozhlasAsync(stationId, date, cancellationToken)));
        }

        if (station.Providers.TryGetValue("sms", out var sms) && sms.Name is { Length: > 0 } smsName)
        {
            candidates.Add(new ScheduleCandidate(
                _smsRadioScheduleSource,
                () => LoadSmsAsync(_smsRadioScheduleSource, smsName, date, cancellationToken),
                AcceptEmpty: true));
        }

        foreach (var candidate in candidates
                     .Where(candidate => candidate.Source.Enabled)
                     .OrderBy(candidate => candidate.Source.Priority))
        {
            var values = await TryLoadAsync(candidate.Loader, error => lastFailure = error).ConfigureAwait(false);
            if (values is not null && (values.Count > 0 || candidate.AcceptEmpty))
            {
                return values;
            }
        }

        return lastFailure is null
            ? Array.Empty<GuideProgram>()
            : throw new InvalidDataException($"No guide source returned a usable schedule for {station.DisplayName}.", lastFailure);
    }

    private async Task<IReadOnlyList<GuideProgram>> LoadCtWebAsync(
        string channel,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        await _ctWebGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_ctWebCache.TryGetValue(date, out var schedules))
            {
                var url = AppendPath(_ctWebScheduleSource.BaseUrl, $"{date:dd.MM.yyyy}/");
                schedules = GuideParsers.ParseCtWebProgram(
                    await _source.GetAsync(
                        url,
                        Accept(_ctWebScheduleSource.Format),
                        cancellationToken).ConfigureAwait(false),
                    date);
                if (!schedules.Values.Any(items => items.Count > 0))
                {
                    throw new InvalidDataException("The Czech Television schedule contains no programmes.");
                }

                _ctWebCache.Clear();
                _ctWebCache[date] = schedules;
            }

            return schedules.TryGetValue(channel, out var result) ? result : Array.Empty<GuideProgram>();
        }
        finally
        {
            _ctWebGate.Release();
        }
    }

    private async Task<IReadOnlyList<GuideProgram>> LoadCtXmlAsync(
        string channel,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        var query = $"user=test&date={date:dd.MM.yyyy}&channel={Uri.EscapeDataString(channel)}";
        return GuideParsers.ParseCtProgram(
            await _source.GetAsync(
                AppendQuery(_ctScheduleSource.BaseUrl, query),
                Accept(_ctScheduleSource.Format),
                cancellationToken).ConfigureAwait(false),
            date,
            channel);
    }

    private async Task<IReadOnlyList<GuideProgram>> LoadCentrumAsync(
        string channel,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        var url = AppendQuery(
            AppendPath(_centrumScheduleSource.BaseUrl, $"{date:yyyy-MM-dd}"),
            $"channels%5B%5D={Uri.EscapeDataString(channel)}");
        return GuideParsers.ParseCentrumProgram(
            await _source.GetAsync(
                url,
                Accept(_centrumScheduleSource.Format),
                cancellationToken).ConfigureAwait(false),
            channel);
    }

    private async Task<IReadOnlyList<GuideProgram>> LoadRozhlasAsync(
        string stationId,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        var url = AppendPath(
            _rozhlasScheduleSource.BaseUrl,
            $"{date:yyyy/MM/dd}/{Uri.EscapeDataString(stationId)}.json");
        return GuideParsers.ParseRozhlasProgram(
            await _source.GetAsync(
                url,
                Accept(_rozhlasScheduleSource.Format),
                cancellationToken).ConfigureAwait(false),
            stationId);
    }

    private async Task<IReadOnlyList<GuideProgram>> LoadSmsAsync(
        GuideSource scheduleSource,
        string stationName,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        var url = AppendQuery(
            scheduleSource.BaseUrl,
            $"cas=0&den={date:yyyy-MM-dd}&stanice={EncodeCp1250(stationName)}");
        return GuideParsers.ParseSmsProgram(
            await _source.GetAsync(url, Accept(scheduleSource.Format), cancellationToken).ConfigureAwait(false),
            date,
            stationName);
    }

    private GuideSource RequiredSource(
        string id,
        GuideMedium medium,
        GuideSourceRole role,
        GuideSourceFormat format)
    {
        var source = _catalog.FindGuideSource(id)
            ?? throw new InvalidDataException($"The ARSS Contract does not define required guide source {id}.");
        if (source.Medium != medium || source.Role != role || source.Format != format)
        {
            throw new InvalidDataException($"Guide source {id} has an unsupported medium, role, or format.");
        }

        return source;
    }

    private static string Accept(GuideSourceFormat format) => format switch
    {
        GuideSourceFormat.Json => "application/json",
        GuideSourceFormat.Xml => "application/xml",
        GuideSourceFormat.Html => "text/html",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    private static Uri AppendPath(Uri baseUrl, string relativePath)
    {
        var builder = new UriBuilder(baseUrl);
        builder.Path = $"{builder.Path.TrimEnd('/')}/{relativePath.TrimStart('/')}";
        return builder.Uri;
    }

    private static Uri AppendQuery(Uri baseUrl, string query)
    {
        var builder = new UriBuilder(baseUrl);
        var existingQuery = builder.Query.TrimStart('?');
        builder.Query = existingQuery.Length == 0 ? query : $"{existingQuery}&{query}";
        return builder.Uri;
    }

    private static async Task<IReadOnlyList<GuideProgram>?> TryLoadAsync(
        Func<Task<IReadOnlyList<GuideProgram>>> loader,
        Action<Exception> failed)
    {
        try
        {
            return await loader().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (IsSourceFailure(error))
        {
            failed(error);
            return null;
        }
    }

    private static bool IsSourceFailure(Exception error) =>
        error is HttpRequestException or InvalidDataException or System.Text.Json.JsonException or System.Xml.XmlException;

    private static string EncodeCp1250(string value)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var bytes = Encoding.GetEncoding(1250, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetBytes(value);
        var result = new StringBuilder(bytes.Length * 3);
        foreach (var item in bytes)
        {
            if (item is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9' ||
                item is (byte)'-' or (byte)'_' or (byte)'.' or (byte)'~')
            {
                result.Append((char)item);
            }
            else if (item == (byte)' ')
            {
                result.Append('+');
            }
            else
            {
                result.Append('%').Append(item.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return result.ToString();
    }

    public void Dispose()
    {
        _ctWebGate.Dispose();
        if (_ownsSource && _source is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    private sealed record ScheduleCandidate(
        GuideSource Source,
        Func<Task<IReadOnlyList<GuideProgram>>> Loader,
        bool AcceptEmpty = false);
}
