using System.Runtime.InteropServices;
using System.Security.Principal;
using ARSS.Core.Monitoring;
using ARSS.Core.Storage;
using Microsoft.Win32;

namespace ARSS.Services;

/// <summary>Explicitly opted-in, per-user Task Scheduler integration. No UI, shell, credentials or elevation.</summary>
public sealed class BackgroundFeedMonitoring
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{69BC88EB-EBFA-4DA7-90D6-4B7370F2ACF3}_is1";
    private readonly string? _executable;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly bool _voice;
    private string _statusResourceKey;

    public BackgroundFeedMonitoring(bool voice = false)
    {
        _voice = voice;
        using var key = Registry.CurrentUser.OpenSubKey(UninstallKey, writable: false);
        var directory = key?.GetValue("InstallLocation") as string;
        var expected = directory is null ? null : Path.Combine(directory, "ARSS.exe");
        CanRegister = key?.GetValue("DisplayName") as string == "ARSS" &&
            key.GetValue("Publisher") as string == "Pavel Vlček" &&
            BackgroundTaskPolicy.IsInstalledExecutable(Environment.ProcessPath, directory) &&
            File.Exists(expected);
        _executable = CanRegister ? Path.GetFullPath(expected!) : null;
        _statusResourceKey = StatusKey(CanRegister ? "Disabled" : "InstalledOnly");
    }

    public bool CanRegister { get; }
    public string StatusResourceKey => Volatile.Read(ref _statusResourceKey);

    public async Task ReconcileAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!CanRegister)
            {
                if (IsEnabled(settings))
                    throw new InvalidOperationException("Background checks require the installed copy of ARSS.");
                return;
            }

            await Task.Run(() => ReconcileCore(settings, cancellationToken), cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _statusResourceKey, StatusKey(!IsEnabled(settings)
                ? "Disabled"
                : Enum.GetValues<MonitorKind>().Any(kind => BackgroundTaskPolicy.ShouldSchedule(settings, kind, _voice))
                    ? "Enabled" : "Manual"));
        }
        catch (Exception error)
        {
            StartupDiagnostics.Record("Background task reconciliation", error);
            Volatile.Write(ref _statusResourceKey, StatusKey("Failed"));
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task RemoveTasksAsync() => ReconcileAsync(new AppSettings());

    private bool IsEnabled(AppSettings settings) => _voice ? settings.VoiceBackgroundChecksEnabled : settings.BackgroundChecksEnabled;
    private string StatusKey(string suffix) => (_voice ? "VoiceBackgroundStatus" : "BackgroundStatus") + suffix;

    private void ReconcileCore(AppSettings settings, CancellationToken cancellationToken)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value ?? throw new InvalidOperationException("The current user SID is unavailable.");
        object? serviceObject = null;
        object? folderObject = null;
        try
        {
            serviceObject = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!);
            dynamic service = serviceObject!;
            service.Connect();
            folderObject = service.GetFolder("\\");
            dynamic folder = folderObject;

            foreach (var kind in Enum.GetValues<MonitorKind>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = BackgroundTaskPolicy.TaskName(kind, sid, _voice);
                object? taskObject = null;
                try
                {
                    try { taskObject = folder.GetTask(name); }
                    // The COM dynamic binder maps ERROR_FILE_NOT_FOUND to a
                    // managed FileNotFoundException on current .NET versions.
                    catch (Exception error) when (error.HResult == unchecked((int)0x80070002)) { }

                    string? existingXml = taskObject is null ? null : (string)((dynamic)taskObject).Xml;
                    if (existingXml is not null && !BackgroundTaskPolicy.IsOwned(existingXml, kind, _executable!, sid, _voice))
                        throw new InvalidOperationException("A scheduled task with the ARSS name is not owned by this installation. It was not changed.");

                    if (!BackgroundTaskPolicy.ShouldSchedule(settings, kind, _voice))
                    {
                        if (taskObject is not null) folder.DeleteTask(name, 0);
                        continue;
                    }

                    var interval = BackgroundTaskPolicy.Interval(settings, kind, _voice);
                    if (existingXml is not null && IsCurrentSchedule(existingXml, interval)) continue;
                    var xml = BackgroundTaskPolicy.CreateXml(kind, interval, _executable!, sid,
                        DateTimeOffset.Now.AddMinutes(interval), _voice);
                    // TASK_CREATE_OR_UPDATE, TASK_LOGON_INTERACTIVE_TOKEN; the account
                    // is already signed in. Never request or store a password.
                    object registered = folder.RegisterTask(name, xml, 6, sid, null, 3, null);
                    Release(registered);
                }
                finally { Release(taskObject); }
            }
        }
        finally
        {
            Release(folderObject);
            Release(serviceObject);
        }
    }

    private static bool IsCurrentSchedule(string xml, int interval) =>
        BackgroundTaskPolicy.IsCurrentSchedule(xml, interval);

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value);
    }
}
