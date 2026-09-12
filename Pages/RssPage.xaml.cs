using System.Collections.ObjectModel;
using ARSS.Core.Feeds;
using ARSS.Core.Infrastructure;
using ARSS.Core.Monitoring;
using ARSS.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace ARSS.Pages;

public sealed partial class RssPage : Page
{
    private readonly AppServices _services = AppServices.Current;
    private readonly LatestRequestGate _loadGate = new();
    private Task _subscriptionsLoadTask = Task.CompletedTask;
    private long _subscriptionsGeneration;
    private bool _loaded;
    private bool _busy;

    public RssPage()
    {
        InitializeComponent();
        ListFocus.Configure(SubscriptionList);
        ListFocus.Configure(ArticleList);
        ListFocus.ConfigureBackNavigation(SubscriptionList, FocusPrimaryNavigation);
        ListFocus.ConfigureBackNavigation(ArticleList, BackToSubscriptions);
        Subscriptions.CollectionChanged += (_, _) => ApplyFeedFilter();
    }

    public ObservableCollection<SubscriptionView> Subscriptions { get; } = [];

    public ObservableCollection<FeedItemView> Articles { get; } = [];

    internal async Task FocusInitialControlAsync()
    {
        if (!IsLoaded)
        {
            return;
        }

        var loading = _subscriptionsLoadTask;
        var previousFocus = FocusManager.GetFocusedElement(XamlRoot);
        await loading;
        if (IsLoaded && ReferenceEquals(loading, _subscriptionsLoadTask) &&
            ReferenceEquals(previousFocus, FocusManager.GetFocusedElement(XamlRoot)))
        {
            ListFocus.SelectedOrFirst(SubscriptionList);
        }
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (_loaded)
        {
            return;
        }

        _subscriptionsLoadTask = LoadSubscriptionsAsync();
        await _subscriptionsLoadTask;
    }

    private async Task LoadSubscriptionsAsync()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        ConfigureFilterOrder();
        var generation = ++_subscriptionsGeneration;
        try
        {
            var subscriptions = await _services.LoadSubscriptionsWithDefaultsAsync();
            if (!IsLoaded || generation != _subscriptionsGeneration)
            {
                return;
            }

            Subscriptions.Clear();
            foreach (var subscription in subscriptions.Where(item => item.Kind == SubscriptionKind.Rss))
            {
                Subscriptions.Add(CreateSubscriptionView(subscription));
            }
            ReconcileDefaultFeed();
            SelectDefaultFeedIfVisible();
        }
        catch (Exception error)
        {
            if (!IsLoaded || generation != _subscriptionsGeneration)
            {
                return;
            }

            _loaded = false;
            StatusText.Text = Strings.Format("SubscriptionLoadFailed", error.Message);
        }
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        ++_subscriptionsGeneration;
        _loaded = false;
        CancelPendingLoad();
    }

    private async void AddButton_Click(object sender, RoutedEventArgs e)
    {
        var title = new TextBox { Header = Strings.Get("FeedTitleLabel") };
        var url = new TextBox { Header = Strings.Get("FeedUrlLabel"), PlaceholderText = "https://" };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(title);
        content.Children.Add(url);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = Strings.Get("AddRssDialogTitle"),
            Content = content,
            PrimaryButtonText = Strings.Get("Add"),
            CloseButtonText = Strings.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        try
        {
            var subscription = FeedSubscription.Create(title.Text, url.Text, SubscriptionKind.Rss);
            var view = CreateSubscriptionView(subscription);
            Subscriptions.Add(view);
            try
            {
                await SaveAsync();
            }
            catch (Exception error)
            {
                Subscriptions.Remove(view);
                StatusText.Text = Strings.Format("SubscriptionSaveFailed", error.Message);
                return;
            }

            FeedFilterBox.Text = string.Empty;
            SubscriptionList.SelectedItem = view;
            ListFocus.SelectedOrFirst(SubscriptionList);
        }
        catch (ArgumentException)
        {
            StatusText.Text = Strings.Get("InvalidFeed");
        }
    }

    private async void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        if (SubscriptionList.SelectedItem is not SubscriptionView selected)
        {
            StatusText.Text = Strings.Get("NoSelection");
            return;
        }

        CancelPendingLoad();
        var originalIndex = Subscriptions.IndexOf(selected);
        Subscriptions.Remove(selected);
        try
        {
            await SaveAsync();
        }
        catch (Exception error)
        {
            Subscriptions.Insert(originalIndex, selected);
            SubscriptionList.SelectedItem = selected;
            StatusText.Text = Strings.Format("SubscriptionSaveFailed", error.Message);
            return;
        }

        Articles.Clear();
        BackButton.Visibility = Visibility.Collapsed;
        StatusText.Text = Strings.Get("SubscriptionRemoved");
        ReconcileDefaultFeed();
        ListFocus.SelectedOrFirst(SubscriptionList);
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e) => await LoadSelectedAsync();

    private void SubscriptionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Arrow keys and restored focus change selection, not the opened feed.
        CancelPendingLoad();
    }

    private async void SubscriptionList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SubscriptionView selected)
        {
            // Native ItemClick precedes SelectionChanged. Use the clicked row,
            // not the previous selection, and finish selection before loading.
            SubscriptionList.SelectedItem = selected;
            await LoadSelectedAsync();
        }
    }

    private async Task LoadSelectedAsync()
    {
        if (SubscriptionList.SelectedItem is not SubscriptionView selectedView)
        {
            StatusText.Text = Strings.Get("NoSelection");
            return;
        }

        using var request = _loadGate.Begin();
        SetBusy(true);
        var selected = selectedView.Model;
        StatusText.Text = Strings.Format("LoadingFeed", selected.Title);
        try
        {
            var feed = await _services.FeedClient.FetchAsync(selected.Url, request.Token);
            if (!request.IsCurrent || !ReferenceEquals(SubscriptionList.SelectedItem, selectedView))
            {
                return;
            }

            Articles.Clear();
            var showDates = _services.SettingsStore.Load().ShowArticleDates;
            foreach (var item in feed.Items)
            {
                Articles.Add(new FeedItemView(item, showDates));
            }

            await RecordManualCheckpointBestEffortAsync(selected.Url, feed, request.Token);
            if (!request.IsCurrent || !IsLoaded || !ReferenceEquals(SubscriptionList.SelectedItem, selectedView))
            {
                return;
            }

            BackButton.Visibility = Visibility.Visible;
            StatusText.Text = Strings.Format("LoadedItems", Articles.Count, feed.Title.Length > 0 ? feed.Title : selected.Title);
            ListFocus.SelectedOrFirst(ArticleList);
        }
        catch (OperationCanceledException) when (request.Token.IsCancellationRequested)
        {
            // A newer selection or page navigation superseded this request.
        }
        catch (Exception error)
        {
            if (request.IsCurrent)
            {
                StatusText.Text = Strings.Format("FeedLoadFailed", error.Message);
                SubscriptionList.Focus(FocusState.Programmatic);
            }
        }
        finally
        {
            if (request.IsCurrent)
            {
                SetBusy(false);
            }
        }
    }

    private async Task SaveAsync()
    {
        var all = await _services.Subscriptions.LoadAsync();
        await _services.Subscriptions.SaveAsync(
            all.Where(item => item.Kind != SubscriptionKind.Rss).Concat(Subscriptions.Select(item => item.Model)));
    }

    private async void ArticleList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is FeedItemView item)
        {
            await OpenArticleAsync(item);
        }
    }

    private void SubscriptionList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Delete)
        {
            e.Handled = true;
            RemoveButton_Click(sender, e);
        }
    }

    private async Task OpenArticleAsync(FeedItemView item)
    {
        StatusText.Text = Strings.Get("OpeningBrowser");
        try
        {
            if (!await Launcher.LaunchUriAsync(item.Item.Url))
            {
                StatusText.Text = Strings.Get("BrowserOpenFailed");
            }
        }
        catch
        {
            StatusText.Text = Strings.Get("BrowserOpenFailed");
        }
    }

    private async Task RecordManualCheckpointBestEffortAsync(
        Uri feedUrl,
        ParsedFeed feed,
        CancellationToken cancellationToken)
    {
        try
        {
            await _services.FeedMonitor.RecordManualCheckpointAsync(
                MonitorKind.Rss,
                feedUrl,
                feed,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Displaying a successfully downloaded feed remains useful. A later
            // successful monitor pass will safely establish the checkpoint.
        }
    }

    private void BackButton_Click(object sender, RoutedEventArgs e) => BackToSubscriptions();

    private void BackToSubscriptions()
    {
        CancelPendingLoad();
        Articles.Clear();
        BackButton.Visibility = Visibility.Collapsed;
        StatusText.Text = string.Empty;
        ListFocus.SelectedOrFirst(SubscriptionList);
    }

    private void FocusPrimaryNavigation()
    {
        // A feed completing after this key must not pull focus into articles.
        CancelPendingLoad();
        if (((App)Application.Current).MainWindow is MainWindow window)
        {
            window.FocusPrimaryNavigation();
        }
    }

    private void CancelPendingLoad()
    {
        _loadGate.Cancel();
        if (_busy)
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool value)
    {
        _busy = value;
        AddButton.IsEnabled = !value;
        RemoveButton.IsEnabled = !value;
        RefreshButton.IsEnabled = !value;
        SetDefaultButton.IsEnabled = !value;
        OpenDefaultButton.IsEnabled = !value;
    }
}

public sealed class FeedItemView : IAccessibleListItem
{
    public FeedItemView(FeedItem item, bool showDate = true)
    {
        Item = item;
        Title = item.Title.Length > 0 ? item.Title : item.Url.AbsoluteUri;
        Published = FeedPresentationPolicy.Details(item, showDate, includeDuration: false);
        AccessibleName = string.IsNullOrEmpty(Published) ? Title : $"{Title}, {Published}";
    }

    public FeedItem Item { get; }

    public string Title { get; }

    public string Published { get; }

    public string AccessibleName { get; }

    public override string ToString() => AccessibleName;
}
