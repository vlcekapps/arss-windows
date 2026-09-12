using System.Collections.ObjectModel;
using ARSS.Core.Feeds;
using ARSS.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ARSS.Pages;

public sealed partial class RssPage
{
    // The saved collection is always Subscriptions, never this filtered projection.
    public ObservableCollection<object> VisibleSubscriptions { get; } = [];
    private readonly AllFeedsView _allFeeds = new(Strings.Get("AllFeeds"));
    private string? _defaultRssFeedUrl;

    private void ConfigureFilterOrder()
    {
        var settings = _services.SettingsStore.Load();
        _defaultRssFeedUrl = settings.DefaultRssFeedUrl;
        var before = settings.FilterBeforeList;
        SubscriptionPane.Children.Remove(FeedFilterBox);
        SubscriptionPane.Children.Insert(before ? 1 : SubscriptionPane.Children.Count, FeedFilterBox);
        Grid.SetRow(FeedFilterBox, before ? 1 : 2);
        Grid.SetRow(SubscriptionList, before ? 2 : 1);
        FilterRow.Height = before ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        ListRow.Height = before ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
    }

    private void FeedFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SubscriptionList is null) return;
        CancelPendingLoad();
        ApplyFeedFilter();
        if (_loaded) StatusText.Text = Strings.Format("FilteredSubscriptions", VisibleSubscriptions.Count);
    }

    private void ApplyFeedFilter()
    {
        if (SubscriptionList is null || FeedFilterBox is null) return;
        var selected = SubscriptionList.SelectedItem;
        var projection = FeedPresentationPolicy.Filter(Subscriptions, item => item.Model, FeedFilterBox.Text).Cast<object>().ToList();
        if (AggregateFeeds.ShouldOffer(Subscriptions.Count) &&
            ARSS.Core.Directories.DirectorySearch.Matches(FeedFilterBox.Text, _allFeeds.DisplayTitle))
            projection.Insert(0, _allFeeds);
        if (VisibleSubscriptions.SequenceEqual(projection)) return;
        VisibleSubscriptions.Clear();
        foreach (var item in projection) VisibleSubscriptions.Add(item);
        SubscriptionList.SelectedItem = projection.FirstOrDefault(item => ReferenceEquals(item, selected) ||
            item is SubscriptionView view && selected is SubscriptionView previous && view.Model.Id == previous.Model.Id);
        SetBusy(_busy);
    }

    private SubscriptionView CreateSubscriptionView(FeedSubscription subscription) =>
        new(subscription, FeedPresentationPolicy.IsDefault(subscription, _defaultRssFeedUrl)
            ? Strings.Get("FeedParityDefaultMarker") : null);

    private void ReconcileDefaultFeed()
    {
        try
        {
            var current = _services.SettingsStore.Load();
            if (current.DefaultRssFeedUrl == FeedPresentationPolicy.RemainingDefault(current.DefaultRssFeedUrl, Subscriptions.Select(item => item.Model))) return;
            _defaultRssFeedUrl = _services.SettingsStore.Update(settings => settings with
            {
                DefaultRssFeedUrl = FeedPresentationPolicy.RemainingDefault(
                    settings.DefaultRssFeedUrl, Subscriptions.Select(item => item.Model)),
            }).DefaultRssFeedUrl;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = Strings.Get("SettingsSaveFailed");
        }
    }

    private void SelectDefaultFeedIfVisible()
    {
        var defaultUrl = _services.SettingsStore.Load().DefaultRssFeedUrl;
        if (SubscriptionList.SelectedItem is null)
            SubscriptionList.SelectedItem = VisibleSubscriptions.OfType<SubscriptionView>().FirstOrDefault(item => FeedPresentationPolicy.IsDefault(item.Model, defaultUrl));
    }

    private void SetDefaultButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (SubscriptionList.SelectedItem is not SubscriptionView selected)
        {
            StatusText.Text = Strings.Get("NoSelection");
            return;
        }
        try
        {
            _services.SettingsStore.Update(settings => settings with { DefaultRssFeedUrl = selected.Model.Url.AbsoluteUri });
            _defaultRssFeedUrl = selected.Model.Url.AbsoluteUri;
            var all = Subscriptions.Select(item => item.Model).ToArray();
            Subscriptions.Clear();
            foreach (var item in all) Subscriptions.Add(CreateSubscriptionView(item));
            SubscriptionList.SelectedItem = VisibleSubscriptions.OfType<SubscriptionView>().FirstOrDefault(item => item.Model.Id == selected.Model.Id);
            StatusText.Text = Strings.Format("FeedParityDefaultSet", selected.Title);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = Strings.Get("SettingsSaveFailed");
        }
    }

    private async void OpenDefaultButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var defaultUrl = _services.SettingsStore.Load().DefaultRssFeedUrl;
        var selected = Subscriptions.FirstOrDefault(item => FeedPresentationPolicy.IsDefault(item.Model, defaultUrl));
        if (selected is null)
        {
            StatusText.Text = Strings.Get("FeedParityNoDefault");
            return;
        }
        FeedFilterBox.Text = string.Empty;
        SubscriptionList.SelectedItem = selected;
        await LoadSelectedAsync();
    }
}
