using System.Globalization;
using ARSS.Core.Feeds;
using ARSS.Core.Monitoring;
using ARSS.Core.Storage;

namespace ARSS.Services;

/// <summary>Independent fetch, baseline, delivery receipts and schedule for speech.</summary>
public sealed class VoiceFeedMonitoring : IDisposable
{
    private readonly string _directory;
    private readonly AppSettingsStore _settings;
    private readonly SubscriptionStore _subscriptions;
    private readonly FeedClient _client;
    public WindowsVoiceService Voice { get; }
    public ForegroundFeedScheduler Scheduler { get; }
    public BackgroundFeedMonitoring Background { get; } = new(voice: true);

    public VoiceFeedMonitoring(string dataDirectory, AppSettingsStore settings,
        SubscriptionStore subscriptions, FeedClient client)
    {
        _directory = Path.Combine(dataDirectory, "voice-monitoring");
        _settings = settings;
        _subscriptions = subscriptions;
        _client = client;
        Voice = new WindowsVoiceService(_directory);
        Scheduler = new ForegroundFeedScheduler(
            () => VoiceNotificationPolicy.ToMonitoringSettings(_settings.Load()),
            (kind, token) => RunOnceAsync(kind, requireBackgroundEnabled: false, token),
            static (_, _) => Task.CompletedTask, static (_, _) => Task.CompletedTask,
            errorHandler: (_, error) => StartupDiagnostics.Record("Voice feed check", error));
    }

    public async Task<FeedMonitorResult> RunOnceAsync(MonitorKind kind, bool requireBackgroundEnabled, CancellationToken cancellationToken)
    {
        var settings = _settings.Load();
        if (!Enabled(settings, kind, requireBackgroundEnabled)) return new FeedMonitorResult(kind, [], []);
        var generation = VoiceNotificationPolicy.Generation(settings, kind);
        // A damaged/missing generation must never resume an unrelated old baseline.
        if (string.IsNullOrEmpty(generation)) return new FeedMonitorResult(kind, [], []);
        var directory = Path.Combine(_directory, BackgroundTaskPolicy.KindArgument(kind), generation);
        using var monitor = new FeedMonitor(_client.FetchAsync, _subscriptions.LoadAsync, new JsonCheckpointStore(directory));
        var transaction = new BackgroundMonitorTransaction(directory);
        VoiceDeliveryJournal? journal = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        return await transaction.ExecuteAsync(kind, monitor.RunOnceAsync,
            async (result, token) =>
            {
                // Load receipts only after acquiring the transaction lease: another
                // process may have completed part of this batch while we waited.
                journal = new VoiceDeliveryJournal(directory);
                if (result.Failures.Count == 0) journal.RetainPending(result.NewItems);
                foreach (var item in result.NewItems)
                {
                    token.ThrowIfCancellationRequested();
                    var current = _settings.Load();
                    if (!Enabled(current, kind, requireBackgroundEnabled) ||
                        VoiceNotificationPolicy.Generation(current, kind) != generation)
                        throw new OperationCanceledException("Spoken alerts have been disabled or restarted.");
                    if (journal.Contains(item)) continue;
                    var text = VoiceNotificationPolicy.Format(kind, item.Subscription.Title, item.Item.Title,
                        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
                    await Voice.SpeakAsync(text, token, () =>
                    {
                        var latest = _settings.Load();
                        return Enabled(latest, kind, requireBackgroundEnabled) &&
                            VoiceNotificationPolicy.Generation(latest, kind) == generation;
                    }).ConfigureAwait(false);
                    // Persist only after MediaEnded. A partial batch can retry without
                    // repeating the titles whose speech already completed successfully.
                    journal.Record(item);
                }
            }, async (result, token) =>
            {
                await monitor.AcknowledgeAsync(result, token).ConfigureAwait(false);
                if (result.Failures.Count == 0) journal?.Clear();
                else journal?.AcknowledgeDelivered(result.NewItems);
            }, timeout.Token).ConfigureAwait(false);
    }

    private static bool Enabled(AppSettings settings, MonitorKind kind, bool background) =>
        VoiceNotificationPolicy.Interval(settings, kind) != 0 && (!background || settings.VoiceBackgroundChecksEnabled);

    public void Dispose() => Scheduler.Dispose();
}
