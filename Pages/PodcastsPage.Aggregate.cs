using System.Globalization;
using ARSS.Core.Feeds;
using ARSS.Services;
using Microsoft.UI.Xaml;

namespace ARSS.Pages;

public sealed partial class PodcastsPage
{
    private async Task LoadAllAsync()
    {
        if (!TryGetPageLifetime(out var pageLifetime)) return;
        using var request = _loadGate.Begin();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(request.Token, pageLifetime.Token);
        SetBusy(true);
        _pendingNotificationTarget = null;
        StatusText.Text = Strings.Get("AggregateLoading");
        try
        {
            // Real source identities remain attached to every episode, including
            // identical titles or article URLs from different subscriptions.
            var result = await AggregateFeeds.LoadAsync(Subscriptions.Select(view => view.Model).ToArray(),
                _services.FeedClient.FetchAsync, cancellation.Token);
            if (!request.IsCurrent || !IsPageActive(pageLifetime) || !ReferenceEquals(SubscriptionList.SelectedItem, _allFeeds)) return;

            Episodes.Clear();
            var order = _services.SettingsStore.Load().PodcastAggregateSort;
            foreach (var row in AggregateFeeds.Sort(result.ItemsFor(SubscriptionKind.Podcast), order, CultureInfo.CurrentCulture))
                Episodes.Add(new PodcastEpisodeView(row.Item, source: row.Source, unknownDate: Strings.Get("AggregateDateUnknown")));

            foreach (var loaded in result.Loaded)
                await RecordManualCheckpointBestEffortAsync(loaded.Source.Url, loaded.Feed, cancellation.Token);
            if (!request.IsCurrent || !IsPageActive(pageLifetime) || !ReferenceEquals(SubscriptionList.SelectedItem, _allFeeds)) return;

            BackButton.Visibility = Visibility.Visible;
            StatusText.Text = AggregateFeedPresentation.Status(result, Episodes.Count);
            ListFocus.SelectedOrFirst(EpisodeList);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (request.IsCurrent && IsPageActive(pageLifetime)) StatusText.Text = Strings.Format("FeedLoadFailed", error.Message);
        }
        finally
        {
            if (request.IsCurrent && IsPageActive(pageLifetime)) SetBusy(false);
        }
    }
}
