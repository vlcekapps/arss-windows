using System.Globalization;
using ARSS.Core.Feeds;
using ARSS.Core.Guide;
using ARSS.Core.Infrastructure;
using ARSS.Core.Storage;
using Windows.Storage;

namespace ARSS.Services;

public sealed class AppServices : IDisposable
{
    private static readonly Lazy<AppServices> Instance = new(() => new AppServices());

    private AppServices()
    {
        Catalog = ContractCatalog.Load();
        var dataDirectory = ApplicationData.Current.LocalFolder.Path;
        Subscriptions = new SubscriptionStore(dataDirectory);
        SettingsStore = new AppSettingsStore(dataDirectory);
        FeedClient = new FeedClient();
        Guide = new GuideRepository(Catalog);
    }

    public static AppServices Current => Instance.Value;

    public ContractCatalog Catalog { get; }

    public SubscriptionStore Subscriptions { get; }

    public AppSettingsStore SettingsStore { get; }

    public FeedClient FeedClient { get; }

    public GuideRepository Guide { get; }

    public async Task<IReadOnlyList<FeedSubscription>> LoadSubscriptionsWithDefaultsAsync()
    {
        var values = await Subscriptions.LoadAsync().ConfigureAwait(false);
        var settings = SettingsStore.Load();
        if (settings.DefaultFeedsInitialized)
        {
            return values;
        }

        var locale = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("cs", StringComparison.OrdinalIgnoreCase)
            ? "cs"
            : "en";
        var defaults = Catalog.DefaultFeeds.TryGetValue(locale, out var localized)
            ? localized
            : Catalog.DefaultFeeds["en"];
        var merged = values.Concat(defaults)
            .GroupBy(item => item.Url.AbsoluteUri, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();
        await Subscriptions.SaveAsync(merged).ConfigureAwait(false);
        SettingsStore.Save(settings with { DefaultFeedsInitialized = true });
        return merged;
    }

    public void Dispose()
    {
        Guide.Dispose();
        FeedClient.Dispose();
    }
}
