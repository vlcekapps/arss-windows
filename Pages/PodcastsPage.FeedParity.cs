using System.Collections.ObjectModel;
using System.Globalization;
using ARSS.Core.Feeds;
using ARSS.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Playback;

namespace ARSS.Pages;

public sealed partial class PodcastsPage
{
    public ObservableCollection<object> VisibleSubscriptions { get; } = [];
    private readonly AllFeedsView _allFeeds = new(Strings.Get("AllFeeds"));
    private bool _loadingPlaybackRate;
    private double _selectedPlaybackRate = 1;

    private void ConfigureFilterOrder()
    {
        var before = _services.SettingsStore.Load().FilterBeforeList;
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

    private void ConfigurePlaybackRate()
    {
        _selectedPlaybackRate = PodcastPlaybackPolicy.NormalizeRate(_services.SettingsStore.Load().PodcastPlaybackRate);
        _loadingPlaybackRate = true;
        try
        {
            PlaybackRateCombo.Items.Clear();
            foreach (var rate in PodcastPlaybackPolicy.Rates)
                PlaybackRateCombo.Items.Add(new ComboBoxItem { Content = $"{rate.ToString("0.##", CultureInfo.CurrentCulture)}×", Tag = rate });
            SelectPlaybackRate(_selectedPlaybackRate);
        }
        finally { _loadingPlaybackRate = false; }
        UpdatePlaybackControls();
    }

    private void SelectPlaybackRate(double rate)
    {
        var wasLoading = _loadingPlaybackRate;
        _loadingPlaybackRate = true;
        try { PlaybackRateCombo.SelectedItem = PlaybackRateCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Tag, rate)); }
        finally { _loadingPlaybackRate = wasLoading; }
    }

    private void PlaybackRateCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingPlaybackRate || PlaybackRateCombo.SelectedItem is not ComboBoxItem { Tag: double rate }) return;
        var previous = _selectedPlaybackRate;
        try
        {
            if (_mediaPlayer?.Source is not null && !TryApplyPlaybackRate(rate))
            {
                SelectPlaybackRate(previous);
                StatusText.Text = Strings.Get("PlayerParityRateFailed");
                return;
            }
            _services.SettingsStore.Update(settings => settings with { PodcastPlaybackRate = rate });
            _selectedPlaybackRate = rate;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            TryApplyPlaybackRate(previous);
            SelectPlaybackRate(previous);
            StatusText.Text = Strings.Get("SettingsSaveFailed");
        }
    }

    private bool TryApplyPlaybackRate(double rate)
    {
        try
        {
            if (_mediaPlayer is not { Source: not null } player) return true;
            if (!player.PlaybackSession.IsSupportedPlaybackRateRange(rate, rate)) return false;
            player.PlaybackSession.PlaybackRate = rate;
            return true;
        }
        catch { return false; }
    }

    private void SeekBackButton_Click(object sender, RoutedEventArgs e) => SeekBy(TimeSpan.FromSeconds(-15));
    private void SeekForwardButton_Click(object sender, RoutedEventArgs e) => SeekBy(TimeSpan.FromSeconds(30));

    private void SeekBy(TimeSpan delta)
    {
        try
        {
            if (_mediaPlayer is not { Source: not null } player) return;
            var session = player.PlaybackSession;
            var target = PodcastPlaybackPolicy.SeekTarget(session.Position, session.NaturalDuration, delta, session.CanSeek);
            if (target is null) { StatusText.Text = Strings.Get("PlayerParitySeekUnavailable"); return; }
            session.Position = target.Value;
        }
        catch { StatusText.Text = Strings.Get("PlayerParitySeekFailed"); }
    }

    private void PlaybackSession_CapabilitiesChanged(MediaPlaybackSession sender, object args)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsLoaded && ReferenceEquals(_mediaPlayer?.PlaybackSession, sender)) UpdatePlaybackControls();
        });
    }

    private void UpdatePlaybackControls()
    {
        var canSeek = false;
        try
        {
            var session = _mediaPlayer?.PlaybackSession;
            canSeek = _mediaPlayer?.Source is not null && session is { CanSeek: true } && session.NaturalDuration > TimeSpan.Zero;
        }
        catch (Exception)
        {
            // A failed/closing native source may already have invalidated its
            // session. Keep navigation usable and its seek buttons disabled.
        }
        SeekBackButton.IsEnabled = canSeek;
        SeekForwardButton.IsEnabled = canSeek;
    }
}
