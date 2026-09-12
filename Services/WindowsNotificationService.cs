using System.Text;
using ARSS.Core.Monitoring;
using ARSS.Core.Storage;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace ARSS.Services;

/// <summary>
/// Publishes feed-monitor results through Windows app notifications. Notification
/// activation data contains only a validated opaque lookup token; destination URLs
/// remain in <see cref="JsonNotificationTargetStore"/> inside local application data.
/// </summary>
public sealed class WindowsNotificationService : IDisposable
{
    public const string ActivationTokenArgumentName = "token";

    private const int MaximumTitleCodePoints = 256;
    private const int MaximumBodyCodePoints = 512;

    private readonly FeedNotificationPlanner _planner;
    private readonly AppNotificationManager _manager;
    private readonly object _registrationGate = new();
    private bool _isRegistered;

    public WindowsNotificationService(string localDataDirectory)
        : this(new FeedNotificationPlanner(
            new JsonNotificationTargetStore(localDataDirectory)))
    {
    }

    public WindowsNotificationService(FeedNotificationPlanner planner)
    {
        ArgumentNullException.ThrowIfNull(planner);
        _planner = planner;
        _manager = AppNotificationManager.Default;
    }

    public bool IsSupported => AppNotificationManager.IsSupported();

    public Func<MonitorKind, string> SoundPreference { get; set; } = _ => "system";

    public bool PreviewSound(MonitorKind kind)
    {
        if (!CanNotify(kind)) return false;
        var builder = new AppNotificationBuilder()
            .AddText(Strings.Get("PreferencesSoundPreviewTitle"))
            .AddText(Strings.Get("PreferencesSoundPreviewBody"));
        ApplySound(builder, SoundPreference(kind));
        lock (_registrationGate)
        {
            if (!_isRegistered || _manager.Setting != AppNotificationSetting.Enabled) return false;
            var notification = builder.BuildNotification();
            notification.Expiration = DateTimeOffset.Now.AddMinutes(1);
            _manager.Show(notification);
        }
        return true;
    }

    public bool IsRegistered
    {
        get
        {
            lock (_registrationGate)
            {
                return _isRegistered;
            }
        }
    }

    /// <summary>
    /// True only after <see cref="Register"/> succeeds and Windows currently permits
    /// notifications for ARSS. This method also matches <see cref="NotificationAvailability"/>.
    /// </summary>
    public bool CanNotify(MonitorKind kind)
    {
        ValidateMonitorKind(kind);
        lock (_registrationGate)
        {
            return _isRegistered &&
                IsSupported &&
                _manager.Setting == AppNotificationSetting.Enabled;
        }
    }

    /// <summary>
    /// Registers the Windows notification manager. The application should attach its
    /// activation handler to AppNotificationManager.Default before calling this method.
    /// </summary>
    public bool Register()
    {
        if (!IsSupported)
        {
            return false;
        }

        lock (_registrationGate)
        {
            if (_isRegistered)
            {
                return true;
            }

            _manager.Register();
            _isRegistered = true;
            return true;
        }
    }

    public void Unregister()
    {
        lock (_registrationGate)
        {
            if (!_isRegistered)
            {
                return;
            }

            try
            {
                _manager.Unregister();
            }
            catch (Exception error)
            {
                // Windows releases the registration with the process. During shutdown
                // its COM server may already be unavailable, so cleanup stays idempotent.
                System.Diagnostics.Debug.WriteLine(
                    $"Unregistering Windows app notifications failed: {error}");
            }
            finally
            {
                _isRegistered = false;
            }
        }
    }

    /// <summary>
    /// Creates a bounded notification plan, persists its local targets, and publishes
    /// it. If Windows notifications are unavailable, no targets are persisted.
    /// </summary>
    public async Task<FeedNotificationPlan> PublishAsync(
        FeedMonitorResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ValidateMonitorKind(result.Kind);
        var items = result.NewItems ?? throw new ArgumentException(
            "A monitor result must contain a new-item collection.",
            nameof(result));
        cancellationToken.ThrowIfCancellationRequested();

        if (!CanNotify(result.Kind))
        {
            return new FeedNotificationPlan(
                result.Kind,
                items.Count,
                Array.Empty<PlannedFeedNotification>());
        }

        var plan = await _planner.CreateAsync(result, cancellationToken)
            .ConfigureAwait(false);
        foreach (var notification in plan.Notifications)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var nativeNotification = BuildNotification(notification);

            lock (_registrationGate)
            {
                if (!_isRegistered ||
                    _manager.Setting != AppNotificationSetting.Enabled)
                {
                    throw new InvalidOperationException(
                        "Windows notifications became unavailable while publishing.");
                }

                _manager.Show(nativeNotification);
            }
        }

        return plan;
    }

    public void Dispose() => Unregister();

    private AppNotification BuildNotification(
        PlannedFeedNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (!OpaqueNotificationToken.IsValid(notification.ActivationArgument))
        {
            throw new InvalidDataException(
                "A Windows notification requires a valid opaque activation token.");
        }

        var (title, body) = NotificationText(notification);
        var builder = new AppNotificationBuilder()
            .AddArgument(
                ActivationTokenArgumentName,
                notification.ActivationArgument)
            .AddText(title)
            .AddText(body);

        if (notification.UseSound)
        {
            ApplySound(builder, SoundPreference(notification.MonitorKind));
        }
        else
        {
            builder.MuteAudio();
        }

        return builder.BuildNotification();
    }

    private static void ApplySound(AppNotificationBuilder builder, string sound)
    {
        if (AppSettings.NormalizeSound(sound) == "silent")
        {
            builder.MuteAudio();
            return;
        }
        builder.SetAudioEvent(sound switch
        {
            "im" => AppNotificationSoundEvent.IM,
            "mail" => AppNotificationSoundEvent.Mail,
            "reminder" => AppNotificationSoundEvent.Reminder,
            "sms" => AppNotificationSoundEvent.SMS,
            _ => AppNotificationSoundEvent.Default,
        });
    }

    private static (string Title, string Body) NotificationText(
        PlannedFeedNotification notification)
    {
        ValidateMonitorKind(notification.MonitorKind);
        if (!Enum.IsDefined(notification.NotificationKind))
        {
            throw new ArgumentOutOfRangeException(nameof(notification));
        }

        if (notification.NotificationKind == PlannedNotificationKind.Summary)
        {
            if (notification.ItemCount < 1)
            {
                throw new ArgumentException(
                    "A summary notification requires a positive item count.",
                    nameof(notification));
            }

            return notification.MonitorKind switch
            {
                MonitorKind.Rss => (
                    Strings.Get("NotificationRssSummaryTitle"),
                    Strings.Format("NotificationRssSummaryBody", notification.ItemCount)),
                MonitorKind.Podcast => (
                    Strings.Get("NotificationPodcastSummaryTitle"),
                    Strings.Format("NotificationPodcastSummaryBody", notification.ItemCount)),
                _ => throw new ArgumentOutOfRangeException(nameof(notification)),
            };
        }

        var fallbackTitleKey = notification.MonitorKind == MonitorKind.Rss
            ? "NotificationRssDetailTitle"
            : "NotificationPodcastDetailTitle";
        var fallbackBodyKey = notification.MonitorKind == MonitorKind.Rss
            ? "NotificationRssDetailBody"
            : "NotificationPodcastDetailBody";

        return (
            BoundedText(
                notification.SubscriptionTitle,
                Strings.Get(fallbackTitleKey),
                MaximumTitleCodePoints),
            BoundedText(
                notification.ItemTitle,
                Strings.Get(fallbackBodyKey),
                MaximumBodyCodePoints));
    }

    private static string BoundedText(
        string? value,
        string fallback,
        int maximumCodePoints)
    {
        var normalized = string.IsNullOrWhiteSpace(value)
            ? fallback
            : value.Trim();
        var output = new StringBuilder(Math.Min(normalized.Length, maximumCodePoints));
        var count = 0;
        foreach (var rune in normalized.EnumerateRunes())
        {
            if (count++ == maximumCodePoints)
            {
                break;
            }

            output.Append(rune);
        }

        return output.ToString();
    }

    private static void ValidateMonitorKind(MonitorKind kind)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }
}
