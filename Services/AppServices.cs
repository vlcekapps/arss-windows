using System.Globalization;
using System.ComponentModel;
using System.Runtime.InteropServices;
using ARSS.Core.Directories;
using ARSS.Core.Feeds;
using ARSS.Core.Guide;
using ARSS.Core.Infrastructure;
using ARSS.Core.Monitoring;
using ARSS.Core.Storage;
using Windows.Storage;

namespace ARSS.Services;

public sealed class AppServices : IDisposable
{
    private static readonly Lazy<AppServices> Instance = new(() => new AppServices());
    private bool _notificationActivationAvailable;
    private readonly BackgroundMonitorTransaction _monitorTransaction;
    private FileStream? _foregroundLease;
    private readonly object _foregroundGate = new();

    private AppServices()
    {
        Catalog = ContractCatalog.Load();
        var dataDirectory = ResolveDataDirectory();
        ForegroundLeasePath = Path.Combine(dataDirectory, ".foreground-monitoring.lock");
        _monitorTransaction = new BackgroundMonitorTransaction(dataDirectory);
        BackgroundMonitoring = new BackgroundFeedMonitoring();
        Subscriptions = new SubscriptionStore(dataDirectory);
        SettingsStore = new AppSettingsStore(dataDirectory);
        FeedClient = new FeedClient();
        Checkpoints = new JsonCheckpointStore(dataDirectory);
        NotificationTargets = new JsonNotificationTargetStore(dataDirectory);
        Notifications = new WindowsNotificationService(
            new FeedNotificationPlanner(NotificationTargets));
        Notifications.SoundPreference = kind =>
        {
            var settings = SettingsStore.Load();
            return kind == MonitorKind.Rss ? settings.RssNotificationSound : settings.PodcastNotificationSound;
        };
        FeedMonitor = new FeedMonitor(
            FeedClient.FetchAsync,
            Subscriptions.LoadAsync,
            Checkpoints,
            kind => Volatile.Read(ref _notificationActivationAvailable) &&
                    Notifications.CanNotify(kind));
        FeedScheduler = new ForegroundFeedScheduler(
            SettingsStore.Load,
            RunForegroundMonitoringTransactionAsync,
            static (_, _) => Task.CompletedTask,
            FeedMonitor.AcknowledgeAsync);
        VoiceMonitoring = new VoiceFeedMonitoring(dataDirectory, SettingsStore, Subscriptions, FeedClient);
        RssDirectory = ARSS.Core.Directories.RssDirectory.LoadFromContract();
        PodcastDirectory = new PodcastDirectoryClient();
        Guide = new GuideRepository(Catalog);
    }

    public static AppServices Current => Instance.Value;

    internal static string ResolveDataDirectory()
    {
        const int errorInsufficientBuffer = 122;
        const int appModelErrorNoPackage = 15700;
        uint packageNameLength = 0;
        var result = GetCurrentPackageFullName(ref packageNameLength, IntPtr.Zero);
        return result switch
        {
            errorInsufficientBuffer => ApplicationData.Current.LocalFolder.Path,
            appModelErrorNoPackage => AppDataDirectory.PrepareUnpackaged(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
            _ => throw new Win32Exception(result, "Could not determine the ARSS package identity."),
        };
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, IntPtr packageFullName);

    public ContractCatalog Catalog { get; }

    public SubscriptionStore Subscriptions { get; }

    public AppSettingsStore SettingsStore { get; }

    public FeedClient FeedClient { get; }

    public JsonCheckpointStore Checkpoints { get; }

    public JsonNotificationTargetStore NotificationTargets { get; }

    public WindowsNotificationService Notifications { get; }

    public FeedMonitor FeedMonitor { get; }

    public ForegroundFeedScheduler FeedScheduler { get; }

    public BackgroundFeedMonitoring BackgroundMonitoring { get; }

    public VoiceFeedMonitoring VoiceMonitoring { get; }

    internal string ForegroundLeasePath { get; }

    public RssDirectory RssDirectory { get; }

    public PodcastDirectoryClient PodcastDirectory { get; }

    public GuideRepository Guide { get; }

    public bool NotificationActivationAvailable =>
        Volatile.Read(ref _notificationActivationAvailable);

    public void SetNotificationActivationAvailable(bool available) =>
        Volatile.Write(ref _notificationActivationAvailable, available);

    public async Task StartFeedMonitoringAsync(CancellationToken cancellationToken = default)
    {
        // A task may still be finishing as the UI opens. Failure to acquire this
        // advisory presence lease does not block UI; transaction leases arbitrate.
        EnsureForegroundLease();
        await FeedScheduler.StartAsync(cancellationToken).ConfigureAwait(false);
        await VoiceMonitoring.Scheduler.StartAsync(cancellationToken).ConfigureAwait(false);
        await Task.WhenAll(
            BackgroundMonitoring.ReconcileAsync(SettingsStore.Load(), cancellationToken),
            VoiceMonitoring.Background.ReconcileAsync(SettingsStore.Load(), cancellationToken)).ConfigureAwait(false);
    }

    public async Task RefreshFeedMonitoringAsync(CancellationToken cancellationToken = default)
    {
        await Task.WhenAll(FeedScheduler.RefreshAsync(cancellationToken),
            VoiceMonitoring.Scheduler.RefreshAsync(cancellationToken)).ConfigureAwait(false);
        await Task.WhenAll(
            BackgroundMonitoring.ReconcileAsync(SettingsStore.Load(), cancellationToken),
            VoiceMonitoring.Background.ReconcileAsync(SettingsStore.Load(), cancellationToken)).ConfigureAwait(false);
    }

    private void EnsureForegroundLease()
    {
        lock (_foregroundGate)
            _foregroundLease ??= BackgroundMonitorTransaction.TryAcquireLease(ForegroundLeasePath);
    }

    private Task<FeedMonitorResult> RunForegroundMonitoringTransactionAsync(MonitorKind kind, CancellationToken cancellationToken)
    {
        EnsureForegroundLease();
        return RunFeedMonitoringTransactionAsync(kind, requireBackgroundEnabled: false, cancellationToken);
    }

    internal Task<FeedMonitorResult> RunBackgroundMonitoringTransactionAsync(MonitorKind kind, CancellationToken cancellationToken) =>
        RunFeedMonitoringTransactionAsync(kind, requireBackgroundEnabled: true, cancellationToken);

    private Task<FeedMonitorResult> RunFeedMonitoringTransactionAsync(MonitorKind kind, bool requireBackgroundEnabled, CancellationToken cancellationToken) =>
        _monitorTransaction.ExecuteAsync(kind, FeedMonitor.RunOnceAsync,
            async (result, token) =>
            {
                // Recheck saved intervals before delivery: switching to manual must
                // not deliver a check already in flight in another process.
                var settings = SettingsStore.Load();
                if (BackgroundTaskPolicy.Interval(settings, kind) == AppSettings.CheckManually ||
                    requireBackgroundEnabled && !settings.BackgroundChecksEnabled)
                    throw new OperationCanceledException("Automatic checks have been disabled.");
                var plan = await Notifications.PublishAsync(result, token).ConfigureAwait(false);
                if (plan.Notifications.Count == 0)
                    throw new InvalidOperationException("Windows notifications became unavailable before publishing.");
            }, FeedMonitor.AcknowledgeAsync, cancellationToken);

    public Task StopFeedMonitoringAsync(CancellationToken cancellationToken = default) =>
        Task.WhenAll(FeedScheduler.StopAsync(cancellationToken), VoiceMonitoring.Scheduler.StopAsync(cancellationToken));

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
        SettingsStore.Update(current => current with { DefaultFeedsInitialized = true });
        return merged;
    }

    public void Dispose()
    {
        FeedScheduler.Dispose();
        VoiceMonitoring.Dispose();
        _foregroundLease?.Dispose();
        FeedMonitor.Dispose();
        Notifications.Dispose();
        Guide.Dispose();
        PodcastDirectory.Dispose();
        FeedClient.Dispose();
    }
}
