using System.Collections.ObjectModel;
using ARSS.Core.Feeds;
using ARSS.Core.Infrastructure;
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
    private bool _loaded;
    private bool _busy;

    public RssPage()
    {
        InitializeComponent();
    }

    public ObservableCollection<SubscriptionView> Subscriptions { get; } = [];

    public ObservableCollection<FeedItemView> Articles { get; } = [];

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        foreach (var subscription in (await _services.LoadSubscriptionsWithDefaultsAsync()).Where(item => item.Kind == SubscriptionKind.Rss))
        {
            Subscriptions.Add(new SubscriptionView(subscription));
        }
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e) => CancelPendingLoad();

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
            var view = new SubscriptionView(subscription);
            Subscriptions.Add(view);
            await SaveAsync();
            SubscriptionList.SelectedItem = view;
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
        Subscriptions.Remove(selected);
        Articles.Clear();
        BackButton.Visibility = Visibility.Collapsed;
        await SaveAsync();
        StatusText.Text = Strings.Get("SubscriptionRemoved");
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e) => await LoadSelectedAsync();

    private async void SubscriptionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SubscriptionList.SelectedItem is SubscriptionView)
        {
            await LoadSelectedAsync();
        }
        else
        {
            CancelPendingLoad();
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
            foreach (var item in feed.Items)
            {
                Articles.Add(new FeedItemView(item));
            }

            BackButton.Visibility = Visibility.Visible;
            StatusText.Text = Strings.Format("LoadedItems", Articles.Count, feed.Title.Length > 0 ? feed.Title : selected.Title);
            if (Articles.Count > 0)
            {
                ArticleList.Focus(FocusState.Programmatic);
            }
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

    private async void ArticleList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && ArticleList.SelectedItem is FeedItemView item)
        {
            e.Handled = true;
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
        await Launcher.LaunchUriAsync(item.Item.Url);
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        CancelPendingLoad();
        Articles.Clear();
        SubscriptionList.SelectedItem = null;
        BackButton.Visibility = Visibility.Collapsed;
        SubscriptionList.Focus(FocusState.Programmatic);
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
    }
}

public sealed class FeedItemView
{
    public FeedItemView(FeedItem item)
    {
        Item = item;
        Title = item.Title.Length > 0 ? item.Title : item.Url.AbsoluteUri;
        Published = item.PublishedText ?? string.Empty;
        AccessibleName = string.IsNullOrEmpty(Published) ? Title : $"{Title}, {Published}";
    }

    public FeedItem Item { get; }

    public string Title { get; }

    public string Published { get; }

    public string AccessibleName { get; }
}
