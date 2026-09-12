using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using ARSS.Core.Guide;
using ARSS.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace ARSS.Pages;

public sealed partial class TvGuidePage : Page
{
    private readonly AppServices _services = AppServices.Current;
    private readonly List<GuideStation> _allStations = [];
    private CancellationTokenSource? _request;
    private DispatcherQueueTimer? _clockTimer;
    private long _requestGeneration;
    private bool _loaded;
    private bool _busy;
    private bool _updatingStations;
    private string? _preferredStationId;
    private DateOnly _displayedDate;
    private GuideStation? _displayedStation;
    private ContentDialog? _detailDialog;

    public TvGuidePage()
    {
        InitializeComponent();
        ListFocus.Configure(ProgramList);
    }

    public ObservableCollection<StationView> Stations { get; } = [];

    public ObservableCollection<GuideProgramView> Programs { get; } = [];

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (_loaded)
        {
            return;
        }

        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.Now, GuidePresentation.PragueTimeZone);
        GuideDatePicker.Date = now;
        var settings = _services.SettingsStore.LoadAndMigrate(_services.Catalog);
        MediumCombo.SelectedIndex = settings.GuideMedium == "radio" ? 1 : 0;
        _loaded = true;
        ResetPrograms();
        LoadContractStations();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        _detailDialog?.Hide();
        CancelRequest();
        StopClock();
    }

    private void MediumCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loaded)
        {
            ResetPrograms();
            LoadContractStations();
        }
    }

    private void LoadContractStations()
    {
        var settings = _services.SettingsStore.LoadAndMigrate(_services.Catalog);
        _preferredStationId = CurrentMedium == GuideMedium.Television
            ? settings.TelevisionStationId : settings.RadioStationId;
        _allStations.Clear();
        _allStations.AddRange(_services.Guide.Stations(CurrentMedium));
        _updatingStations = true;
        StationSearch.Text = string.Empty;
        _updatingStations = false;
        ApplyStationFilter();
    }

    private void StationSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loaded && !_updatingStations)
        {
            ApplyStationFilter();
        }
    }

    private void ApplyStationFilter()
    {
        var previousId = (StationCombo.SelectedItem as StationView)?.Id;
        _updatingStations = true;
        try
        {
            Stations.Clear();
            foreach (var station in _allStations.Where(value => GuidePresentation.MatchesStation(StationSearch.Text, value)))
            {
                Stations.Add(new StationView(station));
            }

            // Filtering is temporary. Do not overwrite the remembered canonical
            // selection when it disappears, so clearing the filter restores it.
            StationCombo.SelectedItem = Stations.FirstOrDefault(value => value.Id == _preferredStationId)
                ?? Stations.FirstOrDefault(value => value.Id == previousId)
                ?? Stations.FirstOrDefault();
        }
        finally
        {
            _updatingStations = false;
        }

        if (previousId != (StationCombo.SelectedItem as StationView)?.Id)
        {
            ResetPrograms();
        }

        StationSearchStatus.Text = Stations.Count == 0
            ? Strings.Get("GuideParityNoStations")
            : Strings.Format("GuideParityStationCount", Stations.Count);
        SetBusy(_busy);
    }

    private void StationCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loaded && !_updatingStations)
        {
            _preferredStationId = (StationCombo.SelectedItem as StationView)?.Id;
            ResetPrograms();
        }
    }

    private void GuideDatePicker_DateChanged(object sender, DatePickerValueChangedEventArgs e)
    {
        if (_loaded)
        {
            ResetPrograms();
        }
    }

    private async void RefreshStationsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_loaded || _busy)
        {
            return;
        }

        var (generation, token) = BeginRequest();
        var medium = CurrentMedium;
        try
        {
            var refreshed = await _services.Guide.RefreshStationsAsync(medium, token);
            if (!IsCurrentRequest(generation))
            {
                return;
            }

            _allStations.Clear();
            _allStations.AddRange(refreshed);
            ApplyStationFilter();
            StatusText.Text = Strings.Format("StationsRefreshed", _allStations.Count);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (IsCurrentRequest(generation))
            {
                StatusText.Text = Strings.Format("GuideLoadFailed", error.Message);
                ScheduleClock(DateTimeOffset.Now);
            }
        }
        finally
        {
            CompleteRequest(generation);
        }
    }

    private async void ShowButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_loaded || _busy || StationCombo.SelectedItem is not StationView stationView)
        {
            return;
        }

        StopClock();
        var (generation, token) = BeginRequest();
        var station = stationView.Model;
        var date = DateOnly.FromDateTime(GuideDatePicker.Date.DateTime);
        var waitingFocus = FocusManager.GetFocusedElement(XamlRoot);
        StatusText.Text = Strings.Format("LoadingGuide", station.DisplayName);
        try
        {
            var values = await _services.Guide.LoadProgramAsync(station, date, token);
            if (!IsCurrentRequest(generation))
            {
                return;
            }

            _displayedDate = date;
            _displayedStation = station;
            Programs.Clear();
            var now = DateTimeOffset.Now;
            foreach (var program in values)
            {
                Programs.Add(new GuideProgramView(program, GuidePresentation.IsCurrentlyAiring(program, date, now)));
            }

            SaveSelection(station);
            StatusText.Text = Programs.Count == 0
                ? Strings.Format("GuideParityNoPrograms", station.DisplayName, date.ToString("d", CultureInfo.CurrentCulture))
                : Strings.Format("LoadedPrograms", Programs.Count, station.DisplayName);
            SetBusy(false);
            // A user who has tabbed elsewhere while the network was busy keeps
            // their focus. Timer ticks below never move it at all.
            if (Programs.Count > 0 && ReferenceEquals(waitingFocus, FocusManager.GetFocusedElement(XamlRoot)))
            {
                ProgramList.SelectedIndex = GuidePresentation.PreferredProgramIndex(values, date, now);
                ListFocus.SelectedOrFirst(ProgramList);
            }

            ScheduleClock(now);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (IsCurrentRequest(generation))
            {
                StatusText.Text = Strings.Format("GuideLoadFailed", error.Message);
                ScheduleClock(DateTimeOffset.Now);
            }
        }
        finally
        {
            CompleteRequest(generation);
        }
    }

    private (long Generation, CancellationToken Token) BeginRequest()
    {
        CancelRequest();
        _request = new CancellationTokenSource();
        SetBusy(true);
        return (_requestGeneration, _request.Token);
    }

    private bool IsCurrentRequest(long generation) => _loaded && generation == _requestGeneration;

    private void CompleteRequest(long generation)
    {
        if (IsCurrentRequest(generation))
        {
            _request?.Dispose();
            _request = null;
            SetBusy(false);
        }
    }

    private void CancelRequest()
    {
        _requestGeneration++;
        _request?.Cancel();
        _request?.Dispose();
        _request = null;
        SetBusy(false);
    }

    private void ResetPrograms()
    {
        CancelRequest();
        StopClock();
        Programs.Clear();
        _displayedStation = null;
        StatusText.Text = string.Empty;
    }

    private void ScheduleClock(DateTimeOffset now)
    {
        if (!_loaded || Programs.Count == 0)
        {
            return;
        }

        if (_clockTimer is null)
        {
            _clockTimer = DispatcherQueue.CreateTimer();
            _clockTimer.IsRepeating = false;
            _clockTimer.Tick += ClockTimer_Tick;
        }

        _clockTimer.Interval = GuidePresentation.NextRefreshDelay(Programs.Select(value => value.Model).ToArray(), now);
        _clockTimer.Start();
    }

    private void ClockTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        if (!_loaded || !ReferenceEquals(sender, _clockTimer))
        {
            return;
        }

        var now = DateTimeOffset.Now;
        foreach (var program in Programs)
        {
            if (program.UpdateCurrentlyAiring(GuidePresentation.IsCurrentlyAiring(program.Model, _displayedDate, now)) &&
                ProgramList.ContainerFromItem(program) is ListViewItem row)
            {
                AutomationProperties.SetName(row, program.AccessibleName);
            }
        }

        ScheduleClock(now);
    }

    private void StopClock()
    {
        if (_clockTimer is { } timer)
        {
            timer.Stop();
            timer.Tick -= ClockTimer_Tick;
            _clockTimer = null;
        }
    }

    private void SaveSelection(GuideStation station)
    {
        _preferredStationId = station.Id;
        _services.SettingsStore.Update(settings => station.Medium == GuideMedium.Television
            ? settings with { GuideMedium = "television", TelevisionStationId = station.Id }
            : settings with { GuideMedium = "radio", RadioStationId = station.Id });
    }

    private GuideMedium CurrentMedium => MediumCombo.SelectedIndex == 1 ? GuideMedium.Radio : GuideMedium.Television;

    private void SetBusy(bool value)
    {
        _busy = value;
        ShowButton.IsEnabled = !value && StationCombo.SelectedItem is StationView;
        RefreshStationsButton.IsEnabled = !value;
        UpdateDetailAvailability();
        StationCombo.IsEnabled = Stations.Count > 0;
        // Filters stay usable while loading. Changing them cancels the old
        // request instead of letting a late response replace the new context.
    }
}

public sealed class GuideProgramView : IAccessibleListItem, INotifyPropertyChanged
{
    private readonly string _baseHeading;
    private bool _currentlyAiring;

    public GuideProgramView(GuideProgram program, bool currentlyAiring = false)
    {
        Model = program;
        var start = Local(program.StartMillis).ToString("HH:mm", CultureInfo.CurrentCulture);
        var end = program.EndMillis is { } endMillis
            ? Local(endMillis).ToString("HH:mm", CultureInfo.CurrentCulture) : string.Empty;
        var range = end.Length > 0 ? $"{start}–{end}" : start;
        var marker = program.AudioDescription ? $"{Strings.Get("AudioDescriptionShort")} " : string.Empty;
        _baseHeading = $"{marker}{range} {program.Title}";
        _currentlyAiring = currentlyAiring;
        AudioDescriptionText = Strings.Get(GuidePresentation.AudioDescriptionState(program) switch
        {
            GuideAudioDescriptionState.Available => "GuideParityAdYes",
            GuideAudioDescriptionState.NotAvailable => "GuideParityAdNo",
            _ => "GuideParityAdUnknown",
        });
        Description = program.Description.Length > 0 ? program.Description : Strings.Get("NoDescription");
    }

    public GuideProgram Model { get; }

    public string Heading => _currentlyAiring ? $"{Strings.Get("GuideParityNow")}. {_baseHeading}" : _baseHeading;

    public string AudioDescriptionText { get; }

    public string Description { get; }

    public string AccessibleName => $"{Heading}. {AudioDescriptionText}. {Description}";

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool UpdateCurrentlyAiring(bool currentlyAiring)
    {
        if (_currentlyAiring == currentlyAiring)
        {
            return false;
        }

        _currentlyAiring = currentlyAiring;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Heading)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AccessibleName)));
        return true;
    }

    public override string ToString() => AccessibleName;

    private static DateTimeOffset Local(long milliseconds) => TimeZoneInfo.ConvertTime(
        DateTimeOffset.FromUnixTimeMilliseconds(milliseconds), GuidePresentation.PragueTimeZone);
}
