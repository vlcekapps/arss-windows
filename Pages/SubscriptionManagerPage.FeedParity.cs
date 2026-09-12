using ARSS.Core.Feeds;
using ARSS.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace ARSS.Pages;

public sealed partial class SubscriptionManagerPage
{
    private void SetDefaultButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _kind != SubscriptionKind.Rss || CurrentSubscriptionList.SelectedItem is not ManagedSubscriptionView selected) return;
        try
        {
            _services.SettingsStore.Update(settings => settings with { DefaultRssFeedUrl = selected.Model.Url.AbsoluteUri });
            ApplyFilter();
            StatusText.Text = Strings.Format("FeedParityDefaultSet", selected.Title);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { StatusText.Text = Strings.Get("SettingsSaveFailed"); }
    }

    private void ReconcileDefaultFeed()
    {
        if (_kind != SubscriptionKind.Rss) return;
        try
        {
            var current = _services.SettingsStore.Load();
            if (current.DefaultRssFeedUrl == FeedPresentationPolicy.RemainingDefault(current.DefaultRssFeedUrl, _subscriptions.Select(item => item.Model))) return;
            _services.SettingsStore.Update(settings => settings with
            {
                DefaultRssFeedUrl = FeedPresentationPolicy.RemainingDefault(settings.DefaultRssFeedUrl, _subscriptions.Select(item => item.Model)),
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { StatusText.Text = Strings.Get("SettingsSaveFailed"); }
    }

    private void CopyFeedUrlButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || CurrentSubscriptionList.SelectedItem is not ManagedSubscriptionView selected) return;
        try
        {
            var data = new DataPackage();
            data.SetText(selected.Model.Url.AbsoluteUri);
            Clipboard.SetContent(data);
            StatusText.Text = Strings.Get("FeedParityUrlCopied");
        }
        catch { StatusText.Text = Strings.Get("FeedParityCopyFailed"); }
    }

    private async void OpenFeedUrlButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || CurrentSubscriptionList.SelectedItem is not ManagedSubscriptionView selected) return;
        try
        {
            if (!await Launcher.LaunchUriAsync(selected.Model.Url)) StatusText.Text = Strings.Get("BrowserOpenFailed");
        }
        catch { StatusText.Text = Strings.Get("BrowserOpenFailed"); }
    }

    private void CurrentSubscriptionList_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (_busy) return;
        for (var element = e.OriginalSource as DependencyObject; element is not null && !ReferenceEquals(element, CurrentSubscriptionList); element = VisualTreeHelper.GetParent(element))
        {
            if (element is FrameworkElement { DataContext: ManagedSubscriptionView selected })
            {
                CurrentSubscriptionList.SelectedItem = VisibleSubscriptions.FirstOrDefault(item => item.Model.Id == selected.Model.Id);
                break;
            }
        }
        if (CurrentSubscriptionList.SelectedItem is not ManagedSubscriptionView) return;
        var menu = new MenuFlyout();
        AddAction("Rename", RenameButton_Click);
        AddAction("FeedParityCopyUrlLabel", CopyFeedUrlButton_Click);
        AddAction("FeedParityOpenUrlLabel", OpenFeedUrlButton_Click);
        if (_kind == SubscriptionKind.Rss) AddAction("FeedParitySetDefaultLabel", SetDefaultButton_Click);
        AddAction("Remove", RemoveButton_Click);
        menu.ShowAt(CurrentSubscriptionList);
        e.Handled = true;

        void AddAction(string key, RoutedEventHandler action)
        {
            var item = new MenuFlyoutItem { Text = Strings.Get(key) };
            item.Click += action;
            menu.Items.Add(item);
        }
    }
}
