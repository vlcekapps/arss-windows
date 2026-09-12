using System.Reflection;

namespace ARSS.Services;

internal static class StartupDiagnostics
{
    private static readonly object Gate = new();

    internal static void Record(string operation, Exception error)
    {
        try
        {
            lock (Gate)
            {
                // Keep diagnostics separate: creating the actual data directory
                // before migration would make it look like an existing store.
                var directory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "vlcekapps", "ARSS-diagnostics");
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, "startup.log");
                if (File.Exists(path) && new FileInfo(path).Length > 64 * 1024)
                {
                    File.Move(path, Path.Combine(directory, "startup.previous.log"), overwrite: true);
                }

                var version = Assembly.GetExecutingAssembly().GetName().Version;
                File.AppendAllText(path,
                    $"{DateTimeOffset.UtcNow:O} ARSS {version} {operation}: " +
                    $"{error.GetType().FullName} 0x{error.HResult:X8}{Environment.NewLine}{error}{Environment.NewLine}");
            }
        }
        catch (Exception)
        {
            // Never turn an unavailable diagnostics location into another crash.
        }
    }
}
