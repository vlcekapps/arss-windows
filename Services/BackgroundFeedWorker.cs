using ARSS.Core.Monitoring;
using Microsoft.Windows.AppNotifications;

namespace ARSS.Services;

internal static class BackgroundFeedWorker
{
    internal static async Task<int> RunVoiceAsync(MonitorKind kind)
    {
        var services = AppServices.Current;
        try
        {
            if (!services.VoiceMonitoring.Background.CanRegister ||
                !BackgroundTaskPolicy.ShouldSchedule(services.SettingsStore.Load(), kind, voice: true)) return 0;
            using (var foregroundProbe = BackgroundMonitorTransaction.TryAcquireLease(services.ForegroundLeasePath))
            {
                if (foregroundProbe is null) return 0;
            }
            // No AppNotificationManager registration and no activation handler:
            // speech is independent of notification permission and never opens UI.
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var result = await services.VoiceMonitoring.RunOnceAsync(kind, true, timeout.Token).ConfigureAwait(false);
            foreach (var failure in result.Failures)
                StartupDiagnostics.Record("Background voice feed check", failure.Error);
            return result.Failures.Count == 0 ? 0 : 1;
        }
        finally { services.Dispose(); }
    }

    internal static async Task<int> RunAsync(MonitorKind kind)
    {
        var services = AppServices.Current;
        if (!services.BackgroundMonitoring.CanRegister ||
            !BackgroundTaskPolicy.ShouldSchedule(services.SettingsStore.Load(), kind)) return 0;

        // A running reader owns foreground scheduling. The check/publish transaction
        // also has its own cross-process lease to cover launch/close races.
        using (var foregroundProbe = BackgroundMonitorTransaction.TryAcquireLease(services.ForegroundLeasePath))
        {
            if (foregroundProbe is null) return 0;
        }

        AppNotificationManager.Default.NotificationInvoked += ForwardInvocation;
        try
        {
            if (!services.Notifications.Register()) return 0;
            services.SetNotificationActivationAvailable(true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var result = await services.RunBackgroundMonitoringTransactionAsync(kind, timeout.Token).ConfigureAwait(false);
            foreach (var failure in result.Failures)
                StartupDiagnostics.Record("Background feed check", failure.Error);
            return result.Failures.Count == 0 ? 0 : 1;
        }
        finally
        {
            AppNotificationManager.Default.NotificationInvoked -= ForwardInvocation;
            services.SetNotificationActivationAvailable(false);
            services.Dispose();
        }
    }

    // Notification actions are activated in a normal ARSS instance by Windows; a
    // short-lived worker must never open a reader window or steal keyboard focus.
    private static void ForwardInvocation(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        if (!args.Arguments.TryGetValue("token", out var token) || !OpaqueNotificationToken.IsValid(token)) return;
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) {
                UseShellExecute = false, CreateNoWindow = true,
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
            };
            start.ArgumentList.Add("--open-notification");
            start.ArgumentList.Add(token);
            System.Diagnostics.Process.Start(start)?.Dispose();
        }
        catch (Exception error) { StartupDiagnostics.Record("Background notification activation", error); }
    }
}
