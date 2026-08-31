using System.Text.Json;

namespace ARSS.Core.Tests;

internal static class ContractTestData
{
    public static string Root => Path.Combine(AppContext.BaseDirectory, "Contract");

    public static byte[] Fixture(params string[] parts) => File.ReadAllBytes(Path.Combine([Root, "fixtures", .. parts]));

    public static JsonDocument Golden(params string[] parts) =>
        JsonDocument.Parse(File.ReadAllBytes(Path.Combine([Root, "golden", .. parts])));

    public static string? NullableText(JsonElement value, string property) =>
        value.GetProperty(property).ValueKind == JsonValueKind.Null
            ? null
            : value.GetProperty(property).GetString();

    public static long? NullableLong(JsonElement value, string property) =>
        value.GetProperty(property).ValueKind == JsonValueKind.Null
            ? null
            : value.GetProperty(property).GetInt64();
}
