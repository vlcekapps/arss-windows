using System.Reflection;
using ARSS.Core.Feeds;
using ARSS.Core.Monitoring;
using ARSS.Core.Storage;
using ARSS.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace ARSS.Pages;

public sealed partial class SettingsPage : Page
{
    private bool _loadingCheckIntervals;
    private bool _loadingPreferences;
    private int _rssCheckIntervalMinutes = AppSettings.CheckManually;
    private int _podcastCheckIntervalMinutes = AppSettings.CheckManually;

    public SettingsPage()
    {
        InitializeComponent();
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "unknown";
        VersionText.Text = Strings.Format("ApplicationVersion", version);
        ContractText.Text = Strings.Format("ContractVersion", AppServices.Current.Catalog.Version);
        UpdateNotificationStatus();
        LoadCheckIntervalSettings();
        LoadPreferences();
        LoadVoicePreferences();
    }

    internal void UpdateNotificationStatus()
    {
        var notifications = AppServices.Current.Notifications;
        NotificationStatusText.Text = !notifications.IsSupported
            ? Strings.Get("NotificationsUnsupported")
            : notifications.CanNotify(MonitorKind.Rss)
                ? Strings.Get("NotificationsEnabled")
                : Strings.Get("NotificationsDisabled");
        BackgroundStatusText.Text = Strings.Get(AppServices.Current.BackgroundMonitoring.StatusResourceKey);
        VoiceBackgroundStatusText.Text = Strings.Get(AppServices.Current.VoiceMonitoring.Background.StatusResourceKey);
    }

    private void LoadPreferences()
    {
        var settings = AppServices.Current.SettingsStore.Load();
        _loadingPreferences = true;
        try
        {
            PopulatePreference(LanguageCombo, ["system", "cs", "en"], settings.Language, "PreferencesLanguage_");
            PopulatePreference(RssSoundCombo, AppSettings.NotificationSounds, settings.RssNotificationSound, "PreferencesSound_");
            PopulatePreference(PodcastSoundCombo, AppSettings.NotificationSounds, settings.PodcastNotificationSound, "PreferencesSound_");
            PopulatePreference(RssAggregateSortCombo, ["date", "source"], settings.RssAggregateSort, "AggregateSort_");
            PopulatePreference(PodcastAggregateSortCombo, ["date", "source"], settings.PodcastAggregateSort, "AggregateSort_");
            FilterBeforeListCheck.IsChecked = settings.FilterBeforeList;
            ArticleDatesCheck.IsChecked = settings.ShowArticleDates;
            EpisodeDatesCheck.IsChecked = settings.ShowEpisodeDates;
            BackgroundChecksCheck.IsChecked = settings.BackgroundChecksEnabled;
            // Allow disabling stale registration even if the installed path is unavailable.
            BackgroundChecksCheck.IsEnabled = settings.BackgroundChecksEnabled || AppServices.Current.BackgroundMonitoring.CanRegister;
        }
        finally { _loadingPreferences = false; }
    }

    private static void PopulatePreference(ComboBox combo, IEnumerable<string> values, string selected, string prefix)
    {
        combo.Items.Clear();
        foreach (var value in values)
        {
            var item = new ComboBoxItem { Content = Strings.Get(prefix + value), Tag = value };
            combo.Items.Add(item);
            if (value == selected) combo.SelectedItem = item;
        }
    }

    private async void Preference_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingPreferences || !IsLoaded) return;
        try
        {
            // Update only the changed field: another page or background worker may
            // have updated unrelated settings since this page was opened.
            AppServices.Current.SettingsStore.Update(settings => sender switch
            {
                var control when ReferenceEquals(control, LanguageCombo) && LanguageCombo.SelectedItem is ComboBoxItem { Tag: string language }
                    => settings with { Language = language },
                var control when ReferenceEquals(control, RssSoundCombo) && RssSoundCombo.SelectedItem is ComboBoxItem { Tag: string sound }
                    => settings with { RssNotificationSound = sound },
                var control when ReferenceEquals(control, PodcastSoundCombo) && PodcastSoundCombo.SelectedItem is ComboBoxItem { Tag: string sound }
                    => settings with { PodcastNotificationSound = sound },
                var control when ReferenceEquals(control, RssAggregateSortCombo) && RssAggregateSortCombo.SelectedItem is ComboBoxItem { Tag: string sort }
                    => settings with { RssAggregateSort = sort },
                var control when ReferenceEquals(control, PodcastAggregateSortCombo) && PodcastAggregateSortCombo.SelectedItem is ComboBoxItem { Tag: string sort }
                    => settings with { PodcastAggregateSort = sort },
                var control when ReferenceEquals(control, FilterBeforeListCheck) => settings with { FilterBeforeList = FilterBeforeListCheck.IsChecked == true },
                var control when ReferenceEquals(control, ArticleDatesCheck) => settings with { ShowArticleDates = ArticleDatesCheck.IsChecked == true },
                var control when ReferenceEquals(control, EpisodeDatesCheck) => settings with { ShowEpisodeDates = EpisodeDatesCheck.IsChecked == true },
                var control when ReferenceEquals(control, BackgroundChecksCheck) => settings with { BackgroundChecksEnabled = BackgroundChecksCheck.IsChecked == true },
                _ => settings,
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LoadPreferences();
            ShowSettingsStatus("SettingsSaveFailed");
            return;
        }
        SettingsStatus.Visibility = Visibility.Collapsed;
        if (ReferenceEquals(sender, LanguageCombo)) ShowSettingsStatus("PreferencesLanguageRestart");
        if (ReferenceEquals(sender, BackgroundChecksCheck))
        {
            BackgroundChecksCheck.IsEnabled = false;
            try { await AppServices.Current.RefreshFeedMonitoringAsync(); }
            catch { ShowSettingsStatus("MonitoringRefreshFailed"); }
            finally
            {
                LoadPreferences();
                UpdateNotificationStatus();
            }
        }
    }

    private void SoundPreview_Click(object sender, RoutedEventArgs e)
    {
        var kind = sender is Button { Tag: "rss" } ? MonitorKind.Rss : MonitorKind.Podcast;
        try
        {
            ShowSettingsStatus(AppServices.Current.Notifications.PreviewSound(kind)
                ? "PreferencesSoundPreviewSent" : "PreferencesSoundPreviewUnavailable");
        }
        catch { ShowSettingsStatus("PreferencesSoundPreviewUnavailable"); }
    }

    private void ShowSettingsStatus(string key)
    {
        SettingsStatus.Text = Strings.Get(key);
        SettingsStatus.Visibility = Visibility.Visible;
    }

    private void LoadCheckIntervalSettings()
    {
        var settings = AppServices.Current.SettingsStore.Load();
        _rssCheckIntervalMinutes = settings.RssCheckIntervalMinutes;
        _podcastCheckIntervalMinutes = settings.PodcastCheckIntervalMinutes;
        _loadingCheckIntervals = true;
        try
        {
            PopulateCheckIntervals(RssCheckIntervalCombo, _rssCheckIntervalMinutes);
            PopulateCheckIntervals(PodcastCheckIntervalCombo, _podcastCheckIntervalMinutes);
        }
        finally
        {
            _loadingCheckIntervals = false;
        }
    }

    private void PopulateCheckIntervals(ComboBox comboBox, int selectedMinutes)
    {
        comboBox.Items.Clear();
        foreach (var intervalMinutes in AppSettings.SupportedCheckIntervalMinutes)
        {
            comboBox.Items.Add(new ComboBoxItem
            {
                Content = CheckIntervalLabel(intervalMinutes),
                Tag = intervalMinutes,
            });
        }

        SelectCheckInterval(comboBox, selectedMinutes);
    }

    private static void SelectCheckInterval(ComboBox comboBox, int intervalMinutes)
    {
        comboBox.SelectedItem = comboBox.Items
            .OfType<ComboBoxItem>()
            .Single(item => item.Tag is int value && value == intervalMinutes);
    }

    private static string CheckIntervalLabel(int intervalMinutes) => intervalMinutes switch
    {
        AppSettings.CheckManually => Strings.Get("CheckIntervalManual"),
        1 => Strings.Get("CheckIntervalEveryMinute"),
        5 => Strings.Get("CheckIntervalEvery5Minutes"),
        10 => Strings.Get("CheckIntervalEvery10Minutes"),
        15 => Strings.Get("CheckIntervalEvery15Minutes"),
        30 => Strings.Get("CheckIntervalEvery30Minutes"),
        45 => Strings.Get("CheckIntervalEvery45Minutes"),
        60 => Strings.Get("CheckIntervalEveryHour"),
        180 => Strings.Get("CheckIntervalEvery3Hours"),
        360 => Strings.Get("CheckIntervalEvery6Hours"),
        720 => Strings.Get("CheckIntervalEvery12Hours"),
        _ => throw new ArgumentOutOfRangeException(nameof(intervalMinutes)),
    };

    private async void CheckIntervalCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingCheckIntervals ||
            sender is not ComboBox comboBox ||
            comboBox.SelectedItem is not ComboBoxItem { Tag: int intervalMinutes })
        {
            return;
        }

        var isRss = ReferenceEquals(comboBox, RssCheckIntervalCombo);
        var previousInterval = isRss
            ? _rssCheckIntervalMinutes
            : _podcastCheckIntervalMinutes;
        try
        {
            var saved = AppServices.Current.SettingsStore.Update(settings => isRss
                ? settings with { RssCheckIntervalMinutes = intervalMinutes }
                : settings with { PodcastCheckIntervalMinutes = intervalMinutes });
            _rssCheckIntervalMinutes = saved.RssCheckIntervalMinutes;
            _podcastCheckIntervalMinutes = saved.PodcastCheckIntervalMinutes;
            SettingsStatus.Text = string.Empty;
            SettingsStatus.Visibility = Visibility.Collapsed;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _loadingCheckIntervals = true;
            try
            {
                SelectCheckInterval(comboBox, previousInterval);
            }
            finally
            {
                _loadingCheckIntervals = false;
            }

            SettingsStatus.Visibility = Visibility.Visible;
            SettingsStatus.Text = Strings.Get("SettingsSaveFailed");
            return;
        }

        try
        {
            await AppServices.Current.RefreshFeedMonitoringAsync();
            UpdateNotificationStatus();
        }
        catch
        {
            SettingsStatus.Visibility = Visibility.Visible;
            SettingsStatus.Text = Strings.Get("MonitoringRefreshFailed");
        }
    }

    internal async Task FocusInitialControlAsync()
    {
        LanguageCombo.StartBringIntoView();
        await FocusManager.TryFocusAsync(
            LanguageCombo,
            FocusState.Keyboard);
    }

    private async void CoffeeButton_Click(object sender, RoutedEventArgs e) =>
        await Launcher.LaunchUriAsync(new Uri("https://obchod.pvlcek.cz/produkt/kupte-autorovi-kavu-podpora-tvorby-podcastu-a-karosy/"));

    private async void NotificationSettingsButton_Click(object sender, RoutedEventArgs e) =>
        await Launcher.LaunchUriAsync(new Uri("ms-settings:notifications"));

    private void ManageRssButton_Click(object sender, RoutedEventArgs e) =>
        Frame.Navigate(typeof(SubscriptionManagerPage), SubscriptionKind.Rss);

    private void ManagePodcastsButton_Click(object sender, RoutedEventArgs e) =>
        Frame.Navigate(typeof(SubscriptionManagerPage), SubscriptionKind.Podcast);
}
