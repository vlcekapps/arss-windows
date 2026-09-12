using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;

namespace ARSS;

public static class Program
{
    private const string MainInstanceKey = "arss-main-instance";
    private static readonly TimeSpan RedirectedActivationTimeout = TimeSpan.FromSeconds(10);
    private const int MaximumInstanceLookupAttempts = 40;
    private const int MaximumRedirectAttempts = 3;

    private static readonly object ActivationGate = new();
    private static readonly Queue<PendingActivation> PendingActivations = new();
    private static App? _application;
    private static AppInstance? _mainInstance;
    private static bool _acceptingRedirectedActivations;

    internal static bool IsInitialNotificationActivation { get; private set; }
    internal static string? InitialNotificationToken { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        // Inno Setup checks this mutex before replacing/removing executable files.
        // Keep it alive in redirected instances too, until their activation completes.
        using var installerMutex = new Mutex(
            false, @"Local\ARSS.Installer.69BC88EB-EBFA-4DA7-90D6-4B7370F2ACF3");
        try
        {
            Run(args);
        }
        catch (Exception error)
        {
            ARSS.Services.StartupDiagnostics.Record("Application startup", error);
            if (args.Any(argument => argument.StartsWith("--background-", StringComparison.Ordinal)) ||
                args.Contains("--remove-background-tasks", StringComparer.Ordinal))
            {
                // Scheduled checks must never interrupt NVDA or display a surprise
                // error window. The next settings view exposes registration errors.
                Environment.ExitCode = 1;
                return;
            }
            // ResourceLoader and the WinUI dispatcher may not exist after a startup
            // failure. A native message box still exposes the error to screen readers.
            var czech = System.Globalization.CultureInfo.CurrentUICulture
                .TwoLetterISOLanguageName.Equals("cs", StringComparison.OrdinalIgnoreCase);
            var message = czech
                ? "ARSS se nepodařilo spustit. Uživatelská data nebyla odstraněna."
                : "ARSS could not start. User data has not been removed.";
            MessageBoxW(IntPtr.Zero, $"{message}\n\n{error.Message}", "ARSS", 0x10);
            Environment.ExitCode = 1;
        }
    }

    private static void Run(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        if (ARSS.Core.Monitoring.BackgroundTaskPolicy.TryParseArguments(args, out var voiceKind, voice: true))
        {
            ARSS.Services.AppLanguage.ApplySavedLanguage();
            Environment.ExitCode = ARSS.Services.BackgroundFeedWorker.RunVoiceAsync(voiceKind).GetAwaiter().GetResult();
            return;
        }
        if (ARSS.Core.Monitoring.BackgroundTaskPolicy.TryParseArguments(args, out var monitorKind))
        {
            ARSS.Services.AppLanguage.ApplySavedLanguage();
            Environment.ExitCode = ARSS.Services.BackgroundFeedWorker.RunAsync(monitorKind).GetAwaiter().GetResult();
            return;
        }
        if (args.Length == 1 && args[0] == "--remove-background-tasks")
        {
            new ARSS.Services.BackgroundFeedMonitoring().RemoveTasksAsync().GetAwaiter().GetResult();
            new ARSS.Services.BackgroundFeedMonitoring(voice: true).RemoveTasksAsync().GetAwaiter().GetResult();
            return;
        }
        if (args.Any(argument => argument.StartsWith("--background-", StringComparison.Ordinal)))
        {
            Environment.ExitCode = 2;
            return;
        }
        IsInitialNotificationActivation = IsNotificationCommandLine(args);
        InitialNotificationToken = ARSS.Core.Monitoring.BackgroundNotificationActivation.ParseArguments(args);

        var mainInstance = FindMainInstance();
        if (mainInstance is null)
        {
            return;
        }

        if (!mainInstance.IsCurrent)
        {
            mainInstance = RedirectActivation(mainInstance, args);
            if (mainInstance is null)
            {
                return;
            }
        }

        StartMainInstance(mainInstance);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);

    /// <summary>
    /// Stops advertising this process as the single-instance target before its UI
    /// dispatcher and final window disappear. A process whose activation could not be
    /// accepted can then acquire the key and handle that activation itself.
    /// </summary>
    internal static void ReleaseMainInstance()
    {
        AppInstance? instance;
        lock (ActivationGate)
        {
            if (!_acceptingRedirectedActivations)
            {
                return;
            }

            _acceptingRedirectedActivations = false;
            instance = _mainInstance;
            _mainInstance = null;
        }

        try
        {
            instance?.UnregisterKey();
        }
        catch (Exception error)
        {
            // Process termination releases the registration even if WinAppSDK can no
            // longer service this COM call while the dispatcher is shutting down.
            System.Diagnostics.Debug.WriteLine(
                $"Releasing the single-instance key failed during shutdown: {error}");
        }
    }

    private static AppInstance? FindMainInstance()
    {
        // FindOrRegisterForKey can transiently return null if the former owner releases
        // the key between the internal registration attempt and instance lookup.
        for (var attempt = 0; attempt < MaximumInstanceLookupAttempts; attempt++)
        {
            var instance = AppInstance.FindOrRegisterForKey(MainInstanceKey);
            if (instance is not null)
            {
                return instance;
            }

            Thread.Sleep(25);
        }

        return null;
    }

    private static void StartMainInstance(AppInstance mainInstance)
    {
        lock (ActivationGate)
        {
            _mainInstance = mainInstance;
            _acceptingRedirectedActivations = true;
        }

        mainInstance.Activated += MainInstance_Activated;
        Application.Start(initialization =>
        {
            var context = new DispatcherQueueSynchronizationContext(
                DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            var application = new App();
            List<PendingActivation> pendingActivations;
            lock (ActivationGate)
            {
                _application = application;
                pendingActivations = [.. PendingActivations];
                PendingActivations.Clear();
            }

            foreach (var pending in pendingActivations)
            {
                _ = CompletePendingActivationAsync(application, pending);
            }
        });
    }

    private static AppInstance? RedirectActivation(
        AppInstance mainInstance,
        string[] commandLineArguments)
    {
        var notificationManager = AppNotificationManager.Default;
        var notificationHandlerAttached = false;
        var notificationManagerRegistered = false;
        var isNotificationActivation = IsNotificationCommandLine(commandLineArguments);

        try
        {
            if (isNotificationActivation && AppNotificationManager.IsSupported())
            {
                notificationManager.NotificationInvoked += IgnoreNotificationInvocation;
                notificationHandlerAttached = true;
                notificationManager.Register();
                notificationManagerRegistered = true;
            }

            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            var target = mainInstance;
            for (var attempt = 0; attempt < MaximumRedirectAttempts; attempt++)
            {
                var targetProcessId = target.ProcessId;
                var redirected = false;
                var timedOut = false;
                try
                {
                    RedirectActivationAndWait(target, activation);
                    redirected = true;
                }
                catch (TimeoutException)
                {
                    timedOut = true;
                }
                catch (Exception error) when (
                    error is COMException or InvalidOperationException)
                {
                    // The target can disappear after arbitration, or reject a request
                    // while it is shutting down. Re-arbitrate instead of losing it.
                }

                var next = FindMainInstance();
                if (next is null)
                {
                    return null;
                }

                if (next.IsCurrent)
                {
                    return next;
                }

                if ((redirected || timedOut) && next.ProcessId == targetProcessId)
                {
                    // On timeout the original RedirectActivationToAsync is still in
                    // flight. Retrying that same process could deliver it twice.
                    return null;
                }

                target = next;
            }

            return null;
        }
        finally
        {
            if (notificationManagerRegistered)
            {
                try
                {
                    notificationManager.Unregister();
                }
                catch (Exception error)
                {
                    // A successful redirect must not be changed into a process crash
                    // merely because COM teardown can no longer unregister this client.
                    System.Diagnostics.Debug.WriteLine(
                        $"Unregistering the temporary notification manager failed: {error}");
                }
            }

            if (notificationHandlerAttached)
            {
                try
                {
                    notificationManager.NotificationInvoked -= IgnoreNotificationInvocation;
                }
                catch (Exception error)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"Detaching the temporary notification handler failed: {error}");
                }
            }
        }
    }

    private static void IgnoreNotificationInvocation(
        AppNotificationManager sender,
        AppNotificationActivatedEventArgs args)
    {
    }

    private static void RedirectActivationAndWait(
        AppInstance mainInstance,
        AppActivationArguments activation)
    {
        var redirectTask = Task.Run(async () =>
            await mainInstance.RedirectActivationToAsync(activation));
        var completed = Task.WhenAny(
            redirectTask,
            Task.Delay(RedirectedActivationTimeout));
        WaitForTask(completed);
        if (!ReferenceEquals(completed.GetAwaiter().GetResult(), redirectTask))
        {
            ObserveLateRedirectFailure(redirectTask);
            throw new TimeoutException("Activation redirection did not complete in time.");
        }

        redirectTask.GetAwaiter().GetResult();
    }

    private static void ObserveLateRedirectFailure(Task redirectTask)
    {
        _ = redirectTask.ContinueWith(
            static task =>
            {
                System.Diagnostics.Debug.WriteLine(
                    $"A timed-out activation redirection later failed: {task.Exception}");
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted |
                TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static void WaitForTask(Task task)
    {
        using var completion = ((IAsyncResult)task).AsyncWaitHandle;
        var handles = new[] { completion.SafeWaitHandle.DangerousGetHandle() };
        var result = CoWaitForMultipleHandles(
            0,
            uint.MaxValue,
            (uint)handles.Length,
            handles,
            out _);
        Marshal.ThrowExceptionForHR(result);
        GC.KeepAlive(completion);
    }

    private static void MainInstance_Activated(object? sender, AppActivationArguments args)
    {
        var handled = false;
        try
        {
            var activation = CopyActivation(args);
            Task<bool> handling;
            lock (ActivationGate)
            {
                if (!_acceptingRedirectedActivations)
                {
                    handling = Task.FromResult(false);
                }
                else if (_application is null)
                {
                    var completion = new TaskCompletionSource<bool>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    PendingActivations.Enqueue(new PendingActivation(activation, completion));
                    handling = completion.Task;
                }
                else
                {
                    handling = _application.TryHandleRedirectedActivationAsync(
                        activation.IsNotification,
                        activation.NotificationToken);
                }
            }

            using var handlingWaitHandle = ((IAsyncResult)handling).AsyncWaitHandle;
            if (!handlingWaitHandle.WaitOne(RedirectedActivationTimeout))
            {
                // A busy UI is still the authoritative instance. Do not create a second
                // owner merely because it did not service the queue within the deadline.
                ObserveLateActivationFailure(handling);
                return;
            }

            handled = handling.GetAwaiter().GetResult();
        }
        catch (Exception error)
        {
            // Activation can race the WinUI dispatcher and COM window teardown. No
            // exception may leave this WinAppSDK event callback and terminate the app.
            System.Diagnostics.Debug.WriteLine(
                $"Handling a redirected activation failed: {error}");
        }

        if (!handled)
        {
            ReleaseMainInstance();
        }
    }

    private static void ObserveLateActivationFailure(Task handling)
    {
        _ = handling.ContinueWith(
            static task =>
            {
                System.Diagnostics.Debug.WriteLine(
                    $"A timed-out UI activation later failed: {task.Exception}");
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted |
                TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static async Task CompletePendingActivationAsync(
        App application,
        PendingActivation pending)
    {
        var handled = false;
        try
        {
            handled = await application.TryHandleRedirectedActivationAsync(
                pending.Activation.IsNotification,
                pending.Activation.NotificationToken);
        }
        catch (Exception error)
        {
            // The UI dispatcher or its COM window can already be shutting down. Always
            // acknowledge the pending redirect so the source process can re-arbitrate.
            System.Diagnostics.Debug.WriteLine(
                $"Handling a queued redirected activation failed: {error}");
        }
        finally
        {
            pending.Completion?.TrySetResult(handled);
        }

        if (!handled)
        {
            ReleaseMainInstance();
        }
    }

    private static RedirectedActivation CopyActivation(AppActivationArguments args)
    {
        if (args.Kind == ExtendedActivationKind.Launch &&
            args.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch)
        {
            var forwarded = ARSS.Core.Monitoring.BackgroundNotificationActivation.ParseCommandLine(
                launch.Arguments, Environment.ProcessPath ?? string.Empty);
            if (forwarded is not null) return new RedirectedActivation(true, forwarded);
        }
        if (args.Kind != ExtendedActivationKind.AppNotification)
        {
            return new RedirectedActivation(false, null);
        }

        string? token = null;
        if (args.Data is AppNotificationActivatedEventArgs notificationArgs)
        {
            notificationArgs.Arguments.TryGetValue("token", out token);
        }

        return new RedirectedActivation(true, token);
    }

    private static bool IsNotificationCommandLine(IEnumerable<string> arguments) =>
        arguments.Any(argument => argument.StartsWith(
            "----AppNotificationActivated:",
            StringComparison.Ordinal));

    private readonly record struct RedirectedActivation(
        bool IsNotification,
        string? NotificationToken);

    private sealed record PendingActivation(
        RedirectedActivation Activation,
        TaskCompletionSource<bool>? Completion);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoWaitForMultipleHandles(
        uint flags,
        uint timeoutMilliseconds,
        uint handleCount,
        [In]
        IntPtr[] handles,
        out uint index);
}
