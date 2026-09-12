using System.Globalization;
using ARSS.Core.Feeds;
using ARSS.Services;
using Microsoft.UI.Xaml;

namespace ARSS.Pages;

public sealed partial class RssPage
{
    private async Task LoadAllAsync()
    {
        using var request = _loadGate.Begin();
        SetBusy(true);
        StatusText.Text = Strings.Get("AggregateLoading");
        try
        {
            // The visible filter is never the membership of All.
            var result = await AggregateFeeds.LoadAsync(Subscriptions.Select(view => view.Model).ToArray(),
                _services.FeedClient.FetchAsync, request.Token);
            if (!request.IsCurrent || !IsLoaded || !ReferenceEquals(SubscriptionList.SelectedItem, _allFeeds)) return;

            Articles.Clear();
            var order = _services.SettingsStore.Load().RssAggregateSort;
            foreach (var row in AggregateFeeds.Sort(result.Items, order, CultureInfo.CurrentCulture))
                Articles.Add(new FeedItemView(row.Item, source: row.Source, unknownDate: Strings.Get("AggregateDateUnknown")));

            foreach (var loaded in result.Loaded)
                await RecordManualCheckpointBestEffortAsync(loaded.Source.Url, loaded.Feed, request.Token);
            if (!request.IsCurrent || !IsLoaded || !ReferenceEquals(SubscriptionList.SelectedItem, _allFeeds)) return;

            BackButton.Visibility = Visibility.Visible;
            StatusText.Text = AggregateFeedPresentation.Status(result, Articles.Count);
            ListFocus.SelectedOrFirst(ArticleList);
        }
        catch (OperationCanceledException) when (request.Token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (request.IsCurrent && IsLoaded) StatusText.Text = Strings.Format("FeedLoadFailed", error.Message);
        }
        finally
        {
            if (request.IsCurrent && IsLoaded) SetBusy(false);
        }
    }
}
