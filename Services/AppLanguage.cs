using System.Globalization;
using Microsoft.Windows.Globalization;

namespace ARSS.Services;

internal static class AppLanguage
{
    // Apply before creating ResourceLoader or loading any XAML. Language changes
    // are intentionally activated on next start so one window never mixes locales.
    public static void ApplySavedLanguage()
    {
        var language = new ARSS.Core.Storage.AppSettingsStore(AppServices.ResolveDataDirectory()).Load().Language;
        // Unpackaged overrides are process-local. No reset is needed in a new
        // process following Windows, and no application service should be created
        // before the XAML Application has finished initialization.
        if (language != "system") ApplicationLanguages.PrimaryLanguageOverride = language;
        var culture = language == "system"
            ? CultureInfo.CurrentUICulture
            : CultureInfo.GetCultureInfo(language == "cs" ? "cs-CZ" : "en-US");
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        if (language != "system")
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.DefaultThreadCurrentCulture = culture;
        }
    }
}
