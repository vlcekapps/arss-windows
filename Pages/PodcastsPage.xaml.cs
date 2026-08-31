using System.Collections.ObjectModel;
using ARSS.Core.Feeds;
using ARSS.Core.Infrastructure;
using ARSS.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Media.Core;
using Windows.System;

namespace ARSS.Pages;

public sealed partial class PodcastsPage : Page
{
    private readonly AppServices _services = AppServices.Current;
    private readonly LatestRequestGate _loadGate = new();
    private bool _loaded;
    private bool _busy;

    public PodcastsPage()
    {
        InitializeComponent();
    }

    public ObservableCollection<SubscriptionView> Subscriptions { get; } = [];

    public ObservableCollection<PodcastEpisodeView> Episodes { get; } = [];

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        foreach (var subscription in (await _services.LoadSubscriptionsWithDefaultsAsync()).Where(item => item.Kind == SubscriptionKind.Podcast))
        {
            Subscriptions.Add(new SubscriptionView(subscription));
        }
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        CancelPendingLoad();
        StopPlayback();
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
            Title = Strings.Get("AddPodcastDialogTitle"),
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
            var subscription = FeedSubscription.Create(title.Text, url.Text, SubscriptionKind.Podcast);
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
        Episodes.Clear();
        StopPlayback();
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

            Episodes.Clear();
            foreach (var item in feed.Items)
            {
                Episodes.Add(new PodcastEpisodeView(item));
            }

            BackButton.Visibility = Visibility.Visible;
            StatusText.Text = Strings.Format("LoadedItems", Episodes.Count, feed.Title.Length > 0 ? feed.Title : selected.Title);
            if (Episodes.Count > 0)
            {
                EpisodeList.Focus(FocusState.Programmatic);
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
            all.Where(item => item.Kind != SubscriptionKind.Podcast).Concat(Subscriptions.Select(item => item.Model)));
    }

    private void EpisodeList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PodcastEpisodeView episode)
        {
            Play(episode);
        }
    }

    private void EpisodeList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && EpisodeList.SelectedItem is PodcastEpisodeView episode)
        {
            e.Handled = true;
            Play(episode);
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

    private void Play(PodcastEpisodeView episode)
    {
        if (episode.Item.MediaUrl is null)
        {
            StatusText.Text = Strings.Get("NoPlayableMedia");
            return;
        }

        PodcastPlayer.Source = MediaSource.CreateFromUri(episode.Item.MediaUrl);
        StatusText.Text = Strings.Format("PlayingEpisode", episode.Title);
        PodcastPlayer.Focus(FocusState.Programmatic);
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        CancelPendingLoad();
        StopPlayback();
        Episodes.Clear();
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

    private void StopPlayback()
    {
        PodcastPlayer.MediaPlayer?.Pause();
        PodcastPlayer.Source = null;
    }

    private void SetBusy(bool value)
    {
        _busy = value;
        AddButton.IsEnabled = !value;
        RemoveButton.IsEnabled = !value;
        RefreshButton.IsEnabled = !value;
    }
}

public sealed class PodcastEpisodeView
{
    public PodcastEpisodeView(FeedItem item)
    {
        Item = item;
        Title = item.Title.Length > 0 ? item.Title : item.Url.AbsoluteUri;
        Details = string.Join(", ", new[] { item.PublishedText, item.DurationText }.Where(value => !string.IsNullOrWhiteSpace(value)));
        AccessibleName = string.IsNullOrEmpty(Details) ? Title : $"{Title}, {Details}";
    }

    public FeedItem Item { get; }

    public string Title { get; }

    public string Details { get; }

    public string AccessibleName { get; }
}
