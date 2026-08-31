using Microsoft.Windows.ApplicationModel.Resources;

namespace ARSS.Services;

internal static class Strings
{
    private static readonly ResourceLoader Loader = new();

    public static string Get(string key) => Loader.GetString(key);

    public static string Format(string key, params object?[] values) => string.Format(Loader.GetString(key), values);
}
