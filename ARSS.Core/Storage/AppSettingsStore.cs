using System.Text.Json;
using ARSS.Core.Guide;
using ARSS.Core.Infrastructure;

namespace ARSS.Core.Storage;

public sealed record AppSettings(
    string Language = "system",
    string GuideMedium = "television",
    string TelevisionStationId = "tv.ct1",
    string RadioStationId = "radio.radiozurnal",
    bool DefaultFeedsInitialized = false);

public sealed class AppSettingsStore
{
    private readonly string _path;

    public AppSettingsStore(string directory)
    {
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "settings.json");
    }

    public AppSettings Load()
    {
        if (!File.Exists(_path))
        {
            return new AppSettings();
        }

        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllBytes(_path)) ?? new AppSettings();
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
    }

    public AppSettings LoadAndMigrate(ContractCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var settings = Load();
        var televisionId = CanonicalStationId(settings.TelevisionStationId, GuideMedium.Television, catalog);
        var radioId = CanonicalStationId(settings.RadioStationId, GuideMedium.Radio, catalog);
        if (televisionId == settings.TelevisionStationId && radioId == settings.RadioStationId)
        {
            return settings;
        }

        var migrated = settings with
        {
            TelevisionStationId = televisionId,
            RadioStationId = radioId,
        };
        Save(migrated);
        return migrated;
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var temporary = _path + $".tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(settings, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static string CanonicalStationId(string value, GuideMedium medium, ContractCatalog catalog) =>
        catalog.Find(value) is { Medium: var foundMedium } station && foundMedium == medium
            ? station.Id
            : value;
}
