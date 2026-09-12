using System.Globalization;
using ARSS.Core.Monitoring;
using ARSS.Core.Storage;
using ARSS.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ARSS.Pages;

public sealed partial class SettingsPage
{
    private bool _loadingVoice;
    private CancellationTokenSource? _voicePreview;

    private void LoadVoicePreferences()
    {
        _loadingVoice = true;
        try
        {
            var settings = AppServices.Current.SettingsStore.Load();
            PopulateVoiceIntervals(RssVoiceIntervalCombo, settings.RssVoiceCheckIntervalMinutes);
            PopulateVoiceIntervals(PodcastVoiceIntervalCombo, settings.PodcastVoiceCheckIntervalMinutes);
            VoiceBackgroundCheck.IsChecked = settings.VoiceBackgroundChecksEnabled;
            VoiceBackgroundCheck.IsEnabled = settings.VoiceBackgroundChecksEnabled || AppServices.Current.VoiceMonitoring.Background.CanRegister;
            var voice = WindowsVoiceService.DefaultVoiceName;
            VoiceEngineText.Text = voice is null ? Strings.Get("VoiceUnavailable") : Strings.Format("VoiceDefaultEngine", voice);
        }
        finally { _loadingVoice = false; }
        UpdateNotificationStatus();
    }

    private static void PopulateVoiceIntervals(ComboBox combo, int minutes)
    {
        combo.Items.Clear();
        foreach (var interval in AppSettings.SupportedCheckIntervalMinutes)
            combo.Items.Add(new ComboBoxItem { Tag = interval,
                Content = interval == 0 ? Strings.Get("VoiceDisabled") : CheckIntervalLabel(interval) });
        SelectCheckInterval(combo, minutes);
    }

    private async void VoiceInterval_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingVoice || !IsLoaded || sender is not ComboBox combo ||
            combo.SelectedItem is not ComboBoxItem { Tag: int minutes }) return;
        try
        {
            AppServices.Current.SettingsStore.Update(settings => ReferenceEquals(combo, RssVoiceIntervalCombo)
                ? settings with { RssVoiceCheckIntervalMinutes = minutes }
                : settings with { PodcastVoiceCheckIntervalMinutes = minutes });
            await RefreshVoicePreferencesAsync();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LoadVoicePreferences();
            ShowSettingsStatus("SettingsSaveFailed");
        }
    }

    private async void VoiceBackground_Click(object sender, RoutedEventArgs e)
    {
        if (_loadingVoice || !IsLoaded) return;
        try
        {
            AppServices.Current.SettingsStore.Update(settings => settings with {
                VoiceBackgroundChecksEnabled = VoiceBackgroundCheck.IsChecked == true });
            await RefreshVoicePreferencesAsync();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LoadVoicePreferences();
            ShowSettingsStatus("SettingsSaveFailed");
        }
    }

    private async Task RefreshVoicePreferencesAsync()
    {
        RssVoiceIntervalCombo.IsEnabled = PodcastVoiceIntervalCombo.IsEnabled = VoiceBackgroundCheck.IsEnabled = false;
        try
        {
            await AppServices.Current.RefreshFeedMonitoringAsync();
            ShowSettingsStatus("VoiceSettingsSaved");
        }
        catch { ShowSettingsStatus("MonitoringRefreshFailed"); }
        finally
        {
            RssVoiceIntervalCombo.IsEnabled = PodcastVoiceIntervalCombo.IsEnabled = true;
            LoadVoicePreferences();
        }
    }

    private async void VoicePreview_Click(object sender, RoutedEventArgs e)
    {
        if (_voicePreview is not null) { _voicePreview.Cancel(); return; }
        if (sender is not Button previewButton) return;
        var kind = sender is Button { Tag: "rss" } ? MonitorKind.Rss : MonitorKind.Podcast;
        using var cancellation = new CancellationTokenSource();
        _voicePreview = cancellation;
        // Keep the invoked button enabled and focused. It becomes the local Stop
        // action instead of moving keyboard/NVDA focus to the subscription manager.
        var originalContent = previewButton.Content;
        try
        {
            StopVoiceButton.IsEnabled = true;
            previewButton.Content = Strings.Get("VoiceStopPreview");
            RssVoicePreviewButton.IsEnabled = ReferenceEquals(previewButton, RssVoicePreviewButton);
            PodcastVoicePreviewButton.IsEnabled = ReferenceEquals(previewButton, PodcastVoicePreviewButton);
            var text = VoiceNotificationPolicy.Format(kind, kind == MonitorKind.Rss ? "tn.cz" : Strings.Get("VoiceExamplePodcast"),
                Strings.Get(kind == MonitorKind.Rss ? "VoiceExampleArticle" : "VoiceExampleEpisode"),
                CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
            await AppServices.Current.VoiceMonitoring.Voice.SpeakAsync(text, cancellation.Token, userInitiated: true);
            if (IsLoaded) ShowSettingsStatus("VoicePreviewCompleted");
        }
        catch (OperationCanceledException) { if (IsLoaded) ShowSettingsStatus("VoicePreviewStopped"); }
        catch (Exception error)
        {
            StartupDiagnostics.Record("Voice preview", error);
            if (IsLoaded) ShowSettingsStatus("VoiceUnavailable");
        }
        finally
        {
            _voicePreview = null;
            previewButton.Content = originalContent;
            if (IsLoaded && ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot), StopVoiceButton))
                previewButton.Focus(FocusState.Programmatic);
            StopVoiceButton.IsEnabled = false;
            RssVoicePreviewButton.IsEnabled = PodcastVoicePreviewButton.IsEnabled = true;
        }
    }

    private void StopVoice_Click(object sender, RoutedEventArgs e) => _voicePreview?.Cancel();
    private void VoicePage_Unloaded(object sender, RoutedEventArgs e) => _voicePreview?.Cancel();
}
