using System.Collections.ObjectModel;
using ARSS.Core.Feeds;
using ARSS.Core.Infrastructure;
using ARSS.Core.Monitoring;
using ARSS.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.System;

namespace ARSS.Pages;

public sealed partial class PodcastsPage : Page
{
    private readonly AppServices _services = AppServices.Current;
    private readonly LatestRequestGate _pageLifetimeGate = new();
    private readonly LatestRequestGate _loadGate = new();
    private readonly PlaybackSessionGate<MediaPlayer> _playbackSessions = new();
    private LatestRequestGate.Lease? _pageLifetime;
    private Task _subscriptionsLoadTask = Task.CompletedTask;
    private bool _loaded;
    private bool _busy;
    private NotificationTarget? _pendingNotificationTarget;
    private MediaPlayer? _mediaPlayer;
    private MediaSource? _mediaSource;

    public PodcastsPage()
    {
        InitializeComponent();
        ListFocus.Configure(SubscriptionList);
        ListFocus.Configure(EpisodeList);
        ListFocus.ConfigureBackNavigation(SubscriptionList, FocusPrimaryNavigation);
        ListFocus.ConfigureBackNavigation(EpisodeList, BackToSubscriptions);
        Subscriptions.CollectionChanged += (_, _) => ApplyFeedFilter();
    }

    public ObservableCollection<SubscriptionView> Subscriptions { get; } = [];

    public ObservableCollection<PodcastEpisodeView> Episodes { get; } = [];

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

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _pendingNotificationTarget = e.Parameter as NotificationTarget;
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
        ConfigurePlaybackRate();
        var pageLifetime = _pageLifetimeGate.Begin();
        _pageLifetime = pageLifetime;
        try
        {
            var subscriptions = await _services.LoadSubscriptionsWithDefaultsAsync();
            if (!IsPageActive(pageLifetime))
            {
                return;
            }

            Subscriptions.Clear();
            foreach (var subscription in subscriptions.Where(item => item.Kind == SubscriptionKind.Podcast))
            {
                Subscriptions.Add(new SubscriptionView(subscription));
            }

        }
        catch (Exception error)
        {
            if (!IsPageActive(pageLifetime))
            {
                return;
            }

            StatusText.Text = Strings.Format("SubscriptionLoadFailed", error.Message);
            return;
        }

        if (!IsPageActive(pageLifetime))
        {
            return;
        }

        if (_pendingNotificationTarget is { SubscriptionId: Guid subscriptionId })
        {
            var selected = Subscriptions.FirstOrDefault(item => item.Model.Id == subscriptionId);
            if (selected is null)
            {
                _pendingNotificationTarget = null;
                StatusText.Text = Strings.Get("NotificationEpisodeUnavailable");
                SubscriptionList.Focus(FocusState.Programmatic);
            }
            else
            {
                FeedFilterBox.Text = string.Empty;
                SubscriptionList.SelectedItem = selected;
                // A notification is explicit activation, unlike arrow selection.
                await LoadSelectedAsync();
            }
        }
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        _pageLifetimeGate.Cancel();
        _pageLifetime?.Dispose();
        _pageLifetime = null;
        CancelPendingLoad();
        DisposeMediaPlayer();
    }

    private async void AddButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetPageLifetime(out var pageLifetime))
        {
            return;
        }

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
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || !IsPageActive(pageLifetime))
        {
            return;
        }

        try
        {
            var subscription = FeedSubscription.Create(title.Text, url.Text, SubscriptionKind.Podcast);
            var view = new SubscriptionView(subscription);
            Subscriptions.Add(view);
            try
            {
                await SaveAsync();
            }
            catch (Exception error)
            {
                if (!IsPageActive(pageLifetime))
                {
                    return;
                }

                Subscriptions.Remove(view);
                StatusText.Text = Strings.Format("SubscriptionSaveFailed", error.Message);
                return;
            }

            if (!IsPageActive(pageLifetime))
            {
                return;
            }

            FeedFilterBox.Text = string.Empty;
            SubscriptionList.SelectedItem = view;
            ListFocus.SelectedOrFirst(SubscriptionList);
        }
        catch (ArgumentException)
        {
            if (IsPageActive(pageLifetime))
            {
                StatusText.Text = Strings.Get("InvalidFeed");
            }
        }
    }

    private async void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetPageLifetime(out var pageLifetime))
        {
            return;
        }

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
            if (!IsPageActive(pageLifetime))
            {
                return;
            }

            Subscriptions.Insert(originalIndex, selected);
            SubscriptionList.SelectedItem = selected;
            StatusText.Text = Strings.Format("SubscriptionSaveFailed", error.Message);
            return;
        }

        if (!IsPageActive(pageLifetime))
        {
            return;
        }

        Episodes.Clear();
        StopPlayback();
        BackButton.Visibility = Visibility.Collapsed;
        StatusText.Text = Strings.Get("SubscriptionRemoved");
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
            _pendingNotificationTarget = null;
            SubscriptionList.SelectedItem = selected;
            await LoadSelectedAsync();
        }
    }

    private async Task LoadSelectedAsync()
    {
        if (!TryGetPageLifetime(out var pageLifetime))
        {
            return;
        }

        if (SubscriptionList.SelectedItem is not SubscriptionView selectedView)
        {
            StatusText.Text = Strings.Get("NoSelection");
            return;
        }

        using var request = _loadGate.Begin();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            request.Token,
            pageLifetime.Token);
        SetBusy(true);
        var selected = selectedView.Model;
        StatusText.Text = Strings.Format("LoadingFeed", selected.Title);
        try
        {
            var feed = await _services.FeedClient.FetchAsync(selected.Url, cancellation.Token);
            if (!request.IsCurrent ||
                !IsPageActive(pageLifetime) ||
                !ReferenceEquals(SubscriptionList.SelectedItem, selectedView))
            {
                return;
            }

            Episodes.Clear();
            var showDates = _services.SettingsStore.Load().ShowEpisodeDates;
            foreach (var item in feed.Items)
            {
                Episodes.Add(new PodcastEpisodeView(item, showDates));
            }

            await RecordManualCheckpointBestEffortAsync(selected.Url, feed, cancellation.Token);
            if (!request.IsCurrent ||
                !IsPageActive(pageLifetime) ||
                !ReferenceEquals(SubscriptionList.SelectedItem, selectedView))
            {
                return;
            }

            BackButton.Visibility = Visibility.Visible;
            StatusText.Text = Strings.Format("LoadedItems", Episodes.Count, feed.Title.Length > 0 ? feed.Title : selected.Title);
            if (TryPlayPendingNotification(selected))
            {
                return;
            }

            ListFocus.SelectedOrFirst(EpisodeList);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // A newer selection or page navigation superseded this request.
        }
        catch (Exception error)
        {
            if (request.IsCurrent && IsPageActive(pageLifetime))
            {
                StatusText.Text = Strings.Format("FeedLoadFailed", error.Message);
                SubscriptionList.Focus(FocusState.Programmatic);
            }
        }
        finally
        {
            if (request.IsCurrent && IsPageActive(pageLifetime))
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
        if (!TryGetPageLifetime(out _))
        {
            return;
        }

        if (episode.Item.MediaUrl is null)
        {
            StatusText.Text = Strings.Get("NoPlayableMedia");
            return;
        }

        // A player belongs to exactly one opening. Its late native events cannot
        // be attributed to a replacement episode, even when titles are identical.
        StopPlayback();
        StatusText.Text = Strings.Format("OpeningEpisode", episode.Title);
        try
        {
            _mediaSource = MediaSource.CreateFromUri(episode.Item.MediaUrl);
            var player = CreateMediaPlayer(episode.Title);
            player.Source = _mediaSource;
            UpdatePlaybackControls();
            PodcastPlayer.Focus(FocusState.Programmatic);
        }
        catch (Exception)
        {
            // Native creation/attachment can fail synchronously, without a
            // MediaFailed event. Do not let that escape an ItemClick handler.
            DisposeMediaPlayer();
            StatusText.Text = Strings.Format("PlaybackFailed", episode.Title);
            EpisodeList.Focus(FocusState.Programmatic);
        }
    }

    private void MediaPlayer_MediaOpened(MediaPlayer sender, object args)
    {
        var pageLifetime = Volatile.Read(ref _pageLifetime);
        if (pageLifetime is null || !_playbackSessions.TryGetCurrent(sender, out var playback))
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsPageActive(pageLifetime) && _playbackSessions.IsCurrent(playback))
            {
                StatusText.Text = Strings.Format("PlayingEpisode", playback.Title);
                if (!TryApplyPlaybackRate(_selectedPlaybackRate))
                {
                    TryApplyPlaybackRate(1);
                    _selectedPlaybackRate = 1;
                    SelectPlaybackRate(1);
                    StatusText.Text = Strings.Get("PlayerParityRateFailed");
                }
                UpdatePlaybackControls();
            }
        });
    }

    private void MediaPlayer_MediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        var pageLifetime = Volatile.Read(ref _pageLifetime);
        if (pageLifetime is null || !_playbackSessions.TryGetCurrent(sender, out var playback))
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsPageActive(pageLifetime) && _playbackSessions.IsCurrent(playback))
            {
                StopPlayback();
                StatusText.Text = Strings.Format("PlaybackFailed", playback.Title);
                EpisodeList.Focus(FocusState.Programmatic);
            }
        });
    }

    private bool TryPlayPendingNotification(FeedSubscription selected)
    {
        if (_pendingNotificationTarget is not
            {
                Kind: NotificationTargetKind.Podcast,
                SubscriptionId: Guid subscriptionId,
                MediaUrl: { } mediaUrl,
            } target ||
            subscriptionId != selected.Id)
        {
            return false;
        }

        _pendingNotificationTarget = null;
        var episode = Episodes.FirstOrDefault(value =>
            UriEquals(value.Item.MediaUrl, mediaUrl) ||
            target.ItemUrl is not null && UriEquals(value.Item.Url, target.ItemUrl));
        if (episode is null)
        {
            StatusText.Text = Strings.Get("NotificationEpisodeUnavailable");
            BackButton.Focus(FocusState.Programmatic);
            return true;
        }

        EpisodeList.SelectedItem = episode;
        EpisodeList.ScrollIntoView(episode);
        Play(episode);
        return true;
    }

    private async Task RecordManualCheckpointBestEffortAsync(
        Uri feedUrl,
        ParsedFeed feed,
        CancellationToken cancellationToken)
    {
        try
        {
            await _services.FeedMonitor.RecordManualCheckpointAsync(
                MonitorKind.Podcast,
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
            // Displaying and playing a successfully downloaded feed remains useful.
            // A later successful monitor pass will safely establish the checkpoint.
        }
    }

    private static bool UriEquals(Uri? first, Uri second) =>
        first is not null &&
        string.Equals(first.AbsoluteUri, second.AbsoluteUri, StringComparison.Ordinal);

    private void BackButton_Click(object sender, RoutedEventArgs e) => BackToSubscriptions();

    private void BackToSubscriptions()
    {
        CancelPendingLoad();
        StopPlayback();
        Episodes.Clear();
        _pendingNotificationTarget = null;
        BackButton.Visibility = Visibility.Collapsed;
        StatusText.Text = string.Empty;
        ListFocus.SelectedOrFirst(SubscriptionList);
    }

    private void FocusPrimaryNavigation()
    {
        _pendingNotificationTarget = null;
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

    private void StopPlayback() => DisposeMediaPlayer();

    private MediaPlayer CreateMediaPlayer(string title)
    {
        var player = new MediaPlayer();
        _mediaPlayer = player;
        _playbackSessions.Begin(player, title);
        player.AutoPlay = true;
        player.MediaOpened += MediaPlayer_MediaOpened;
        player.MediaFailed += MediaPlayer_MediaFailed;
        player.PlaybackSession.NaturalDurationChanged += PlaybackSession_CapabilitiesChanged;
        player.PlaybackSession.SeekableRangesChanged += PlaybackSession_CapabilitiesChanged;
        PodcastPlayer.SetMediaPlayer(player);
        return player;
    }

    private void DisposeMediaPlayer()
    {
        // Invalidate first: detaching, pausing or disposing may race a callback
        // already raised on the native media thread or queued for the UI thread.
        _playbackSessions.Invalidate();
        var player = _mediaPlayer;
        var source = _mediaSource;
        _mediaPlayer = null;
        _mediaSource = null;
        if (player is not null)
        {
            ReleasePlaybackResource(() => player.MediaOpened -= MediaPlayer_MediaOpened);
            ReleasePlaybackResource(() => player.MediaFailed -= MediaPlayer_MediaFailed);
            ReleasePlaybackResource(() => player.PlaybackSession.NaturalDurationChanged -= PlaybackSession_CapabilitiesChanged);
            ReleasePlaybackResource(() => player.PlaybackSession.SeekableRangesChanged -= PlaybackSession_CapabilitiesChanged);
            ReleasePlaybackResource(() => PodcastPlayer.SetMediaPlayer(null));
            ReleasePlaybackResource(player.Pause);
            ReleasePlaybackResource(() => player.Source = null);
            ReleasePlaybackResource(player.Dispose);
        }
        if (source is not null) ReleasePlaybackResource(source.Dispose);
        UpdatePlaybackControls();
    }

    private static void ReleasePlaybackResource(Action release)
    {
        try { release(); }
        catch (Exception)
        {
            // One failed WinRT cleanup step must not skip the remaining releases
            // or crash normal Back/page-unload navigation. The session is invalid.
        }
    }

    private void SetBusy(bool value)
    {
        _busy = value;
        AddButton.IsEnabled = !value;
        RemoveButton.IsEnabled = !value;
        RefreshButton.IsEnabled = !value;
    }

    private bool TryGetPageLifetime(out LatestRequestGate.Lease pageLifetime)
    {
        if (_loaded && _pageLifetime is { IsCurrent: true } current)
        {
            pageLifetime = current;
            return true;
        }

        pageLifetime = null!;
        return false;
    }

    private bool IsPageActive(LatestRequestGate.Lease pageLifetime) =>
        _loaded &&
        ReferenceEquals(_pageLifetime, pageLifetime) &&
        pageLifetime.IsCurrent;
}

public sealed class PodcastEpisodeView : IAccessibleListItem
{
    public PodcastEpisodeView(FeedItem item, bool showDate = true)
    {
        Item = item;
        Title = item.Title.Length > 0 ? item.Title : item.Url.AbsoluteUri;
        Details = FeedPresentationPolicy.Details(item, showDate, includeDuration: true);
        AccessibleName = string.IsNullOrEmpty(Details) ? Title : $"{Title}, {Details}";
    }

    public FeedItem Item { get; }

    public string Title { get; }

    public string Details { get; }

    public string AccessibleName { get; }

    public override string ToString() => AccessibleName;
}
