using System.Globalization;
using ARSS.Core.Guide;
using ARSS.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace ARSS.Pages;

public sealed partial class TvGuidePage
{
    private void ProgramList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateDetailAvailability();

    private void UpdateDetailAvailability()
    {
        if (ProgramDetailButton is not null)
            ProgramDetailButton.IsEnabled = _loaded && !_busy && ProgramList.SelectedItem is GuideProgramView;
    }

    private async void ProgramDetailButton_Click(object sender, RoutedEventArgs e)
    {
        if (ProgramList.SelectedItem is GuideProgramView selected) await ShowProgramDetailsAsync(selected);
    }

    private async void ProgramList_ItemClick(object sender, ItemClickEventArgs e)
    {
        // Arrow selection and clock updates never open a dialog or a browser.
        if (e.ClickedItem is GuideProgramView selected) await ShowProgramDetailsAsync(selected);
    }

    private async Task ShowProgramDetailsAsync(GuideProgramView selected)
    {
        if (!_loaded || _busy || _detailDialog is not null ||
            _displayedStation is not { } station || !Programs.Contains(selected)) return;

        ProgramList.SelectedItem = selected;
        var generation = _requestGeneration;
        var details = GuideProgramDetails.Create(selected.Model, station);
        var lines = new List<string>
        {
            Strings.Format("GuideDetailStation", details.StationName),
            Strings.Format("GuideDetailStart", details.Start.ToString("g", CultureInfo.CurrentCulture)),
            details.End is { } end
                ? Strings.Format("GuideDetailEnd", end.ToString("g", CultureInfo.CurrentCulture))
                : Strings.Get("GuideDetailEndUnknown"),
            Strings.Get("GuideDetailTimeZone"),
            Strings.Get(details.AudioDescription switch
            {
                GuideAudioDescriptionState.Available => "GuideParityAdYes",
                GuideAudioDescriptionState.NotAvailable => "GuideParityAdNo",
                _ => "GuideParityAdUnknown",
            }),
            string.Empty,
            string.IsNullOrWhiteSpace(details.Description) ? Strings.Get("NoDescription") : details.Description,
        };
        var text = new TextBox
        {
            Header = Strings.Get("GuideDetailInformation"),
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Text = string.Join(Environment.NewLine, lines),
            MinHeight = 140,
            MaxHeight = Math.Max(120, XamlRoot.Size.Height * 0.45),
        };
        AutomationProperties.SetName(text, Strings.Get("GuideDetailInformation"));
        ScrollViewer.SetVerticalScrollBarVisibility(text, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(text, ScrollBarVisibility.Disabled);
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(text);
        var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = details.Title,
            Content = content,
            CloseButtonText = Strings.Get("GuideDetailBack"),
            DefaultButton = ContentDialogButton.None,
        };
        AddWebButton(details.ProgramUrl, "GuideDetailOpenProgram");
        AddWebButton(details.ArchiveUrl, "GuideDetailOpenArchive");
        content.Children.Add(feedback);
        dialog.Opened += (_, _) => text.Focus(FocusState.Programmatic);
        _detailDialog = dialog;
        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception error)
        {
            StartupDiagnostics.Record("Programme detail", error);
            if (_loaded) StatusText.Text = Strings.Get("GuideDetailFailed");
        }
        finally
        {
            if (ReferenceEquals(_detailDialog, dialog)) _detailDialog = null;
            if (_loaded && IsLoaded && generation == _requestGeneration && Programs.Contains(selected))
            {
                ProgramList.SelectedItem = selected;
                ListFocus.SelectedOrFirst(ProgramList);
            }
        }

        void AddWebButton(Uri? address, string label)
        {
            if (address is null) return;
            var button = new Button { Content = Strings.Get(label) };
            button.Click += async (_, _) =>
            {
                if (!ReferenceEquals(_detailDialog, dialog) || !_loaded) return;
                button.IsEnabled = false;
                try
                {
                    // Only an explicit action leaves ARSS. Keep the detail open
                    // for the user's return, and never embed a browser here.
                    if (GuideProgramDetails.SafeWebLink(address) is null || !await Launcher.LaunchUriAsync(address))
                    {
                        feedback.Text = Strings.Get("BrowserOpenFailed");
                        feedback.Visibility = Visibility.Visible;
                    }
                }
                catch
                {
                    feedback.Text = Strings.Get("BrowserOpenFailed");
                    feedback.Visibility = Visibility.Visible;
                }
                finally { button.IsEnabled = true; }
            };
            content.Children.Add(button);
        }
    }
}
