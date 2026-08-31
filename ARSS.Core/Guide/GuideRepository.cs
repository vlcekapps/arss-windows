using System.Globalization;
using System.Text;
using ARSS.Core.Infrastructure;

namespace ARSS.Core.Guide;

public sealed class GuideRepository : IDisposable
{
    private static readonly Uri CentrumStationsUrl = new("https://tvprogram.centrum.cz/api/channels");
    private static readonly Uri CentrumScheduleBase = new("https://tvprogram.centrum.cz/api/broadcasting/");
    private static readonly Uri CtWebScheduleBase = new("https://www.ceskatelevize.cz/tv-program/");
    private static readonly Uri CtXmlScheduleUrl = new("https://www.ceskatelevize.cz/services-old/programme/xml/schedule.php");
    private static readonly Uri RozhlasStationsUrl = new("https://api.rozhlas.cz/data/v2/meta/stations.json");
    private static readonly Uri RozhlasScheduleBase = new("https://api.rozhlas.cz/data/v2/schedule/day/");
    private static readonly Uri SmsScheduleUrl = new("https://m.tv.sms.cz/");

    private readonly ContractCatalog _catalog;
    private readonly IGuideDataSource _source;
    private readonly bool _ownsSource;
    private readonly SemaphoreSlim _ctWebGate = new(1, 1);
    private readonly Dictionary<DateOnly, IReadOnlyDictionary<string, IReadOnlyList<GuideProgram>>> _ctWebCache = [];

    public GuideRepository(ContractCatalog catalog, IGuideDataSource? source = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _source = source ?? new GuideHttpClient();
        _ownsSource = source is null;
    }

    public IReadOnlyList<GuideStation> Stations(GuideMedium medium) => _catalog.ForMedium(medium);

    public async Task<IReadOnlyList<GuideStation>> RefreshStationsAsync(
        GuideMedium medium,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var live = medium switch
            {
                GuideMedium.Television => GuideParsers.ParseCentrumStations(
                    await _source.GetAsync(CentrumStationsUrl, "application/json", cancellationToken).ConfigureAwait(false),
                    _catalog),
                GuideMedium.Radio => GuideParsers.ParseRozhlasStations(
                    await _source.GetAsync(RozhlasStationsUrl, "application/json", cancellationToken).ConfigureAwait(false),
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
        if (station.Providers.TryGetValue("ct", out var ct) && ct.Channel is { Length: > 0 } channel)
        {
            var xml = await TryLoadAsync(
                () => LoadCtXmlAsync(channel, date, cancellationToken),
                error => lastFailure = error).ConfigureAwait(false);
            if (xml is { Count: > 0 })
            {
                return xml;
            }

            var web = await TryLoadAsync(
                () => LoadCtWebAsync(channel, date, cancellationToken),
                error => lastFailure = error).ConfigureAwait(false);
            if (web is { Count: > 0 })
            {
                return web;
            }
        }

        if (station.Providers.TryGetValue("centrum", out var centrum) && centrum.Id is { Length: > 0 } centrumId)
        {
            var values = await TryLoadAsync(
                () => LoadCentrumAsync(centrumId, date, cancellationToken),
                error => lastFailure = error).ConfigureAwait(false);
            if (values is { Count: > 0 })
            {
                return values;
            }
        }

        if (station.Providers.TryGetValue("sms", out var sms) && sms.Name is { Length: > 0 } smsName)
        {
            var values = await TryLoadAsync(
                () => LoadSmsAsync(smsName, date, cancellationToken),
                error => lastFailure = error).ConfigureAwait(false);
            if (values is not null)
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
        if (station.Providers.TryGetValue("rozhlas", out var rozhlas) && rozhlas.Id is { Length: > 0 } stationId)
        {
            var values = await TryLoadAsync(
                () => LoadRozhlasAsync(stationId, date, cancellationToken),
                error => lastFailure = error).ConfigureAwait(false);
            if (values is { Count: > 0 })
            {
                return values;
            }
        }

        if (station.Providers.TryGetValue("sms", out var sms) && sms.Name is { Length: > 0 } smsName)
        {
            var values = await TryLoadAsync(
                () => LoadSmsAsync(smsName, date, cancellationToken),
                error => lastFailure = error).ConfigureAwait(false);
            if (values is not null)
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
                var url = new Uri(CtWebScheduleBase, $"{date:dd.MM.yyyy}/");
                schedules = GuideParsers.ParseCtWebProgram(
                    await _source.GetAsync(url, "text/html", cancellationToken).ConfigureAwait(false),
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
        var query = $"?user=test&date={date:dd.MM.yyyy}&channel={Uri.EscapeDataString(channel)}";
        return GuideParsers.ParseCtProgram(
            await _source.GetAsync(new Uri(CtXmlScheduleUrl + query), "application/xml", cancellationToken).ConfigureAwait(false),
            date,
            channel);
    }

    private async Task<IReadOnlyList<GuideProgram>> LoadCentrumAsync(
        string channel,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        var url = new Uri(CentrumScheduleBase, $"{date:yyyy-MM-dd}?channels%5B%5D={Uri.EscapeDataString(channel)}");
        return GuideParsers.ParseCentrumProgram(
            await _source.GetAsync(url, "application/json", cancellationToken).ConfigureAwait(false),
            channel);
    }

    private async Task<IReadOnlyList<GuideProgram>> LoadRozhlasAsync(
        string stationId,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        var url = new Uri(RozhlasScheduleBase, $"{date:yyyy/MM/dd}/{Uri.EscapeDataString(stationId)}.json");
        return GuideParsers.ParseRozhlasProgram(
            await _source.GetAsync(url, "application/json", cancellationToken).ConfigureAwait(false),
            stationId);
    }

    private async Task<IReadOnlyList<GuideProgram>> LoadSmsAsync(
        string stationName,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        var url = new Uri(SmsScheduleUrl + $"?cas=0&den={date:yyyy-MM-dd}&stanice={EncodeCp1250(stationName)}");
        return GuideParsers.ParseSmsProgram(
            await _source.GetAsync(url, "text/html", cancellationToken).ConfigureAwait(false),
            date,
            stationName);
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
}
