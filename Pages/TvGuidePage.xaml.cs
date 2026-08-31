using System.Collections.ObjectModel;
using System.Globalization;
using ARSS.Core.Guide;
using ARSS.Core.Storage;
using ARSS.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ARSS.Pages;

public sealed partial class TvGuidePage : Page
{
    private readonly AppServices _services = AppServices.Current;
    private bool _loaded;
    private bool _busy;

    public TvGuidePage()
    {
        InitializeComponent();
    }

    public ObservableCollection<StationView> Stations { get; } = [];

    public ObservableCollection<GuideProgramView> Programs { get; } = [];

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        GuideDatePicker.Date = DateTimeOffset.Now;
        var settings = _services.SettingsStore.LoadAndMigrate(_services.Catalog);
        MediumCombo.SelectedIndex = settings.GuideMedium == "radio" ? 1 : 0;
        LoadContractStations(CurrentMedium, settings);
    }

    private void MediumCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded)
        {
            return;
        }

        LoadContractStations(CurrentMedium, _services.SettingsStore.LoadAndMigrate(_services.Catalog));
        Programs.Clear();
    }

    private void LoadContractStations(GuideMedium medium, AppSettings settings)
    {
        Stations.Clear();
        foreach (var station in _services.Guide.Stations(medium))
        {
            Stations.Add(new StationView(station));
        }

        var preferredId = medium == GuideMedium.Television ? settings.TelevisionStationId : settings.RadioStationId;
        StationCombo.SelectedItem = Stations.FirstOrDefault(item => item.Id == preferredId) ?? Stations.FirstOrDefault();
    }

    private async void RefreshStationsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        SetBusy(true);
        try
        {
            var selectedId = (StationCombo.SelectedItem as StationView)?.Id;
            var refreshed = await _services.Guide.RefreshStationsAsync(CurrentMedium);
            Stations.Clear();
            foreach (var station in refreshed)
            {
                Stations.Add(new StationView(station));
            }

            StationCombo.SelectedItem = Stations.FirstOrDefault(item => item.Id == selectedId) ?? Stations.FirstOrDefault();
            StatusText.Text = Strings.Format("StationsRefreshed", Stations.Count);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void ShowButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || StationCombo.SelectedItem is not StationView stationView)
        {
            return;
        }

        SetBusy(true);
        var station = stationView.Model;
        StatusText.Text = Strings.Format("LoadingGuide", station.DisplayName);
        try
        {
            var date = DateOnly.FromDateTime(GuideDatePicker.Date.DateTime);
            var values = await _services.Guide.LoadProgramAsync(station, date);
            Programs.Clear();
            foreach (var program in values)
            {
                Programs.Add(new GuideProgramView(program));
            }

            SaveSelection(station);
            StatusText.Text = Strings.Format("LoadedPrograms", Programs.Count, station.DisplayName);
            if (Programs.Count > 0)
            {
                ProgramList.Focus(FocusState.Programmatic);
            }
        }
        catch (Exception error)
        {
            StatusText.Text = Strings.Format("GuideLoadFailed", error.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SaveSelection(GuideStation station)
    {
        var settings = _services.SettingsStore.LoadAndMigrate(_services.Catalog);
        settings = station.Medium == GuideMedium.Television
            ? settings with { GuideMedium = "television", TelevisionStationId = station.Id }
            : settings with { GuideMedium = "radio", RadioStationId = station.Id };
        _services.SettingsStore.Save(settings);
    }

    private GuideMedium CurrentMedium => MediumCombo.SelectedIndex == 1 ? GuideMedium.Radio : GuideMedium.Television;

    private void SetBusy(bool value)
    {
        _busy = value;
        ShowButton.IsEnabled = !value;
        RefreshStationsButton.IsEnabled = !value;
        MediumCombo.IsEnabled = !value;
        StationCombo.IsEnabled = !value;
        GuideDatePicker.IsEnabled = !value;
    }
}

public sealed class GuideProgramView
{
    private static readonly TimeZoneInfo PragueTimeZone = ResolvePragueTimeZone();

    public GuideProgramView(GuideProgram program)
    {
        var start = Local(program.StartMillis).ToString("HH:mm", CultureInfo.CurrentCulture);
        var end = program.EndMillis is { } endMillis
            ? Local(endMillis).ToString("HH:mm", CultureInfo.CurrentCulture)
            : string.Empty;
        var range = end.Length > 0 ? $"{start}–{end}" : start;
        var marker = program.AudioDescription ? $"{Strings.Get("AudioDescriptionShort")} " : string.Empty;
        Heading = $"{marker}{range} {program.Title}";
        Description = program.Description.Length > 0 ? program.Description : Strings.Get("NoDescription");
        AccessibleName = $"{Heading}. {Description}";
    }

    public string Heading { get; }

    public string Description { get; }

    public string AccessibleName { get; }

    private static DateTimeOffset Local(long milliseconds) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(milliseconds), PragueTimeZone);

    private static TimeZoneInfo ResolvePragueTimeZone()
    {
        foreach (var id in new[] { "Europe/Prague", "Central Europe Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
                // Try the platform-specific identifier.
            }
        }

        return TimeZoneInfo.Local;
    }
}
