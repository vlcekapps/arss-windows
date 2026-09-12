using Microsoft.UI.Xaml;
using System.Collections.Concurrent;
using ARSS.Core.Monitoring;
using ARSS.Services;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using UiDispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using Windows.System;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace ARSS;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : Application
{
    private readonly ConcurrentDictionary<string, byte> _handledNotificationTokens =
        new(StringComparer.Ordinal);
    private readonly UiDispatcherQueue _dispatcherQueue;
    private MainWindow? _window;
    private CancellationTokenSource? _notificationActivationFallback;
    private int _notificationInvocationReceived;
    private bool _notificationManagerRegistered;
    private bool _servicesDisposed;

    internal Window MainWindow => _window
        ?? throw new InvalidOperationException("The main window has not been created yet.");

    /// <summary>
    /// Initializes the singleton application object.  This is the first line of authored code
    /// executed, and as such is the logical equivalent of main() or WinMain().
    /// </summary>
    public App()
    {
        UnhandledException += (_, args) => StartupDiagnostics.Record("Unhandled XAML exception", args.Exception);
        AppLanguage.ApplySavedLanguage();
        InitializeComponent();
        _dispatcherQueue = UiDispatcherQueue.GetForCurrentThread();
    }

    internal Task<bool> TryHandleRedirectedActivationAsync(
        bool isNotification,
        string? notificationToken)
    {
        var completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcherQueue.TryEnqueue(() =>
        {
            if (_servicesDisposed || _window is null)
            {
                completion.TrySetResult(false);
                return;
            }

            try
            {
                if (isNotification)
                {
                    HandleNotificationToken(notificationToken);
                }
                else
                {
                    ActivateMainWindow();
                }

                completion.TrySetResult(true);
            }
            catch (Exception error)
            {
                completion.TrySetException(error);
            }
        }))
        {
            completion.TrySetResult(false);
        }

        return completion.Task;
    }

    /// <summary>
    /// Invoked when the application is launched.
    /// </summary>
    /// <param name="args">Details about the launch request and process.</param>
    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Closed += Window_Closed;
        _window.Activated += Window_Activated;

        AppActivationArguments? activation = null;
        try
        {
            AppNotificationManager.Default.NotificationInvoked += OnNotificationInvoked;
            _notificationManagerRegistered = AppServices.Current.Notifications.Register();
            AppServices.Current.SetNotificationActivationAvailable(
                _notificationManagerRegistered);
            if (!_notificationManagerRegistered)
            {
                AppNotificationManager.Default.NotificationInvoked -= OnNotificationInvoked;
            }
        }
        catch (Exception error)
        {
            StartupDiagnostics.Record("Notification registration", error);
            AppNotificationManager.Default.NotificationInvoked -= OnNotificationInvoked;
            AppServices.Current.Notifications.Unregister();
            _notificationManagerRegistered = false;
            AppServices.Current.SetNotificationActivationAvailable(false);
        }

        try
        {
            activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        }
        catch (Exception error)
        {
            // Failure to retrieve one activation must not undo a successful
            // notification registration. Command-line activation has a fallback.
            StartupDiagnostics.Record("Activation lookup", error);
        }

        if (activation is
            {
                Kind: ExtendedActivationKind.AppNotification,
                Data: AppNotificationActivatedEventArgs notificationArgs,
            })
        {
            HandleNotification(notificationArgs);
            return;
        }

        if (Program.InitialNotificationToken is { } forwardedToken)
        {
            HandleNotificationToken(forwardedToken);
            return;
        }

        if (Program.IsInitialNotificationActivation)
        {
            StartNotificationActivationFallback();
            return;
        }

        ActivateMainWindow();
        _window.FocusInitialPage();
    }

    private void OnNotificationInvoked(
        AppNotificationManager sender,
        AppNotificationActivatedEventArgs args) => HandleNotification(args);

    private void HandleNotification(AppNotificationActivatedEventArgs args)
    {
        Interlocked.Exchange(ref _notificationInvocationReceived, 1);
        CancelNotificationActivationFallback();
        args.Arguments.TryGetValue("token", out var token);
        HandleNotificationToken(token);
    }

    private void StartNotificationActivationFallback()
    {
        if (Volatile.Read(ref _notificationInvocationReceived) != 0)
        {
            return;
        }

        var fallback = new CancellationTokenSource();
        var fallbackToken = fallback.Token;
        if (Interlocked.CompareExchange(
                ref _notificationActivationFallback,
                fallback,
                null) is not null)
        {
            fallback.Dispose();
            return;
        }

        _ = ShowNotificationActivationFallbackAsync(fallback, fallbackToken);
    }

    private async Task ShowNotificationActivationFallbackAsync(
        CancellationTokenSource fallback,
        CancellationToken fallbackToken)
    {
        try
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), fallbackToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (Volatile.Read(ref _notificationInvocationReceived) != 0)
            {
                return;
            }

            _dispatcherQueue.TryEnqueue(() =>
            {
                if (Volatile.Read(ref _notificationInvocationReceived) != 0)
                {
                    return;
                }

                ActivateMainWindow();
                _window?.ShowNotificationUnavailable();
            });
        }
        finally
        {
            if (ReferenceEquals(
                    Interlocked.CompareExchange(
                        ref _notificationActivationFallback,
                        null,
                        fallback),
                    fallback))
            {
                fallback.Dispose();
            }
        }
    }

    private void CancelNotificationActivationFallback()
    {
        var fallback = Interlocked.Exchange(
            ref _notificationActivationFallback,
            null);
        if (fallback is null)
        {
            return;
        }

        try
        {
            fallback.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // A normal timeout can finish cleanup concurrently.
        }
        finally
        {
            fallback.Dispose();
        }
    }

    private void HandleNotificationToken(string? token)
    {
        if (token is null || !OpaqueNotificationToken.IsValid(token))
        {
            _dispatcherQueue.TryEnqueue(() =>
            {
                ActivateMainWindow();
                _window?.ShowNotificationUnavailable();
            });
            return;
        }

        if (!_handledNotificationTokens.TryAdd(token, 0))
        {
            return;
        }

        _ = ResolveAndOpenNotificationAsync(token);
    }

    private async Task ResolveAndOpenNotificationAsync(string token)
    {
        try
        {
            var target = await AppServices.Current.NotificationTargets.ResolveAsync(token);
            if (_servicesDisposed || _window is null)
            {
                return;
            }

            await InvokeOnUiThreadAsync(
                () => OpenNotificationOnUiThreadAsync(target));
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(
                $"Opening a notification target failed: {error}");
            await ShowAccessibleErrorSafelyAsync(
                "NotificationUnavailableTitle",
                "NotificationUnavailableBody",
                activateWindow: true);
        }
    }

    private async Task OpenNotificationOnUiThreadAsync(NotificationTarget? target)
    {
        if (_servicesDisposed || _window is null)
        {
            return;
        }

        if (target is { Kind: NotificationTargetKind.Rss, ItemUrl: { } articleUrl })
        {
            var opened = false;
            try
            {
                opened = await Launcher.LaunchUriAsync(articleUrl);
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"The default browser could not open an RSS notification target: {error}");
            }

            if (!opened)
            {
                ActivateMainWindow();
                _window?.ShowAccessibleError(
                    Strings.Get("NotificationRssOpenFailedTitle"),
                    Strings.Get("NotificationRssOpenFailedBody"));
            }
            else if (!_window.Visible)
            {
                Exit();
            }

            return;
        }

        ActivateMainWindow();
        if (target is null)
        {
            _window.ShowNotificationUnavailable();
        }
        else
        {
            _window.OpenNotificationTarget(target);
        }
    }

    private async Task InvokeOnUiThreadAsync(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_dispatcherQueue.HasThreadAccess)
        {
            await action();
            return;
        }

        var completion = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    await action();
                    completion.TrySetResult(true);
                }
                catch (Exception error)
                {
                    completion.TrySetException(error);
                }
            }))
        {
            completion.TrySetException(new InvalidOperationException(
                "The UI dispatcher is no longer available."));
        }

        await completion.Task;
    }

    private async Task ShowAccessibleErrorSafelyAsync(
        string titleResourceKey,
        string messageResourceKey,
        bool activateWindow)
    {
        if (_servicesDisposed || _window is null)
        {
            return;
        }

        try
        {
            await InvokeOnUiThreadAsync(() =>
            {
                if (_servicesDisposed || _window is null)
                {
                    return Task.CompletedTask;
                }

                if (activateWindow)
                {
                    _window.Activate();
                }

                _window.ShowAccessibleError(
                    Strings.Get(titleResourceKey),
                    Strings.Get(messageResourceKey));
                return Task.CompletedTask;
            });
        }
        catch (Exception error)
        {
            // The window or dispatcher is already shutting down. The original
            // operation is still fully observed and cannot crash the process.
            System.Diagnostics.Debug.WriteLine(
                $"Displaying an accessible error failed during shutdown: {error}");
        }
    }

    private void ActivateMainWindow()
    {
        _window?.Activate();
        _ = StartFeedMonitoringSafelyAsync();
    }

    private async Task StartFeedMonitoringSafelyAsync()
    {
        try
        {
            await AppServices.Current.StartFeedMonitoringAsync();
        }
        catch (ObjectDisposedException) when (_servicesDisposed)
        {
            // The final window is already closing.
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(
                $"Automatic feed monitoring could not be started: {error}");
            await ShowAccessibleErrorSafelyAsync(
                "MonitoringStartFailedTitle",
                "MonitoringStartFailedBody",
                activateWindow: false);
        }
    }

    private void Window_Closed(object sender, WindowEventArgs args)
    {
        Program.ReleaseMainInstance();
        var disposeServices = !_servicesDisposed;
        _servicesDisposed = true;

        CancelNotificationActivationFallback();

        if (_notificationManagerRegistered)
        {
            try
            {
                AppNotificationManager.Default.NotificationInvoked -= OnNotificationInvoked;
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"Detaching the notification handler during shutdown failed: {error}");
            }

            try
            {
                AppServices.Current.Notifications.Unregister();
            }
            catch (Exception error)
            {
                // Keep teardown moving even if the Windows notification COM server is
                // already unavailable. Dispose performs a safe idempotent cleanup too.
                System.Diagnostics.Debug.WriteLine(
                    $"Unregistering notifications during shutdown failed: {error}");
            }
            finally
            {
                _notificationManagerRegistered = false;
            }
        }

        AppServices.Current.SetNotificationActivationAvailable(false);
        if (disposeServices)
        {
            AppServices.Current.Dispose();
        }

        _window = null;
    }

    private void Window_Activated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            _window?.RefreshNotificationStatus();
        }
    }
}
