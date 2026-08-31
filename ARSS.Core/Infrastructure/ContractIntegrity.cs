using System.Security.Cryptography;
using System.Text.Json;

namespace ARSS.Core.Infrastructure;

public sealed record ContractLock(
    string ContractVersion,
    string SourceRepository,
    string SourceTag,
    string SourceCommit,
    string ManifestSha256);

public static class ContractIntegrity
{
    public const string ExpectedVersion = "1.0.1";
    public const string ExpectedRepository = "https://github.com/vlcekapps/arss-contract";
    public const string ExpectedTag = "v1.0.1";
    public const string ExpectedCommit = "029638197d24cda4de48d212d4fe1471d677cea2";
    public const string ExpectedManifestSha256 = "8fb6964e3d4da28e59d6011937fc5a5a95cb4ff5695c88599dc59f3138d2277b";

    public static string DefaultRoot => Path.Combine(AppContext.BaseDirectory, "Contract");

    public static ContractLock VerifyPinnedSnapshot(string root)
    {
        VerifyManifest(root);
        var contractLock = ReadLock(root)
            ?? throw new InvalidDataException("The ARSS Contract lock is missing.");
        if (contractLock.ContractVersion != ExpectedVersion ||
            contractLock.SourceRepository != ExpectedRepository ||
            contractLock.SourceTag != ExpectedTag ||
            contractLock.SourceCommit != ExpectedCommit ||
            contractLock.ManifestSha256 != ExpectedManifestSha256)
        {
            throw new InvalidDataException("The ARSS Contract lock does not match the pinned v1.0.1 release.");
        }

        using var versionDocument = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "version.json")));
        var version = versionDocument.RootElement.GetProperty("contractVersion").GetString();
        if (version != contractLock.ContractVersion)
        {
            throw new InvalidDataException("The ARSS Contract version does not match its lock.");
        }

        return contractLock;
    }

    public static void VerifyManifest(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var contractRoot = Path.GetFullPath(root);
        var manifestPath = Path.Combine(contractRoot, "manifest.sha256");
        if (!File.Exists(manifestPath))
        {
            throw new InvalidDataException("The ARSS Contract checksum manifest is missing.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in File.ReadLines(manifestPath))
        {
            if (line.Length < 67 || line[64..66] != "  ")
            {
                throw new InvalidDataException("The ARSS Contract checksum manifest is malformed.");
            }

            var expected = line[..64];
            var relative = line[66..];
            if (!expected.All(IsLowerHex) ||
                relative.Contains('\\', StringComparison.Ordinal) ||
                Path.IsPathRooted(relative) ||
                relative.Split('/').Contains("..", StringComparer.Ordinal) ||
                !seen.Add(relative))
            {
                throw new InvalidDataException($"Unsafe ARSS Contract manifest entry: {relative}");
            }

            var path = Path.GetFullPath(Path.Combine(contractRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(contractRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            {
                throw new InvalidDataException($"Missing ARSS Contract file: {relative}");
            }

            var actual = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
            if (!CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.ASCII.GetBytes(actual),
                    System.Text.Encoding.ASCII.GetBytes(expected)))
            {
                throw new InvalidDataException($"ARSS Contract checksum mismatch: {relative}");
            }
        }

        if (seen.Count == 0)
        {
            throw new InvalidDataException("The ARSS Contract checksum manifest is empty.");
        }

        var expectedFiles = new HashSet<string>(seen, StringComparer.Ordinal)
        {
            "manifest.sha256",
            "Contract.lock.json",
        };
        var actualFiles = Directory.EnumerateFiles(contractRoot, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(contractRoot, path).Replace(Path.DirectorySeparatorChar, '/'))
            .ToHashSet(StringComparer.Ordinal);
        if (!expectedFiles.SetEquals(actualFiles))
        {
            var missing = expectedFiles.Except(actualFiles).Order(StringComparer.Ordinal);
            var unexpected = actualFiles.Except(expectedFiles).Order(StringComparer.Ordinal);
            throw new InvalidDataException(
                $"The ARSS Contract manifest coverage is incomplete. " +
                $"Missing: {string.Join(", ", missing)}; unexpected: {string.Join(", ", unexpected)}.");
        }
    }

    public static ContractLock? ReadLock(string root)
    {
        var path = Path.Combine(root, "Contract.lock.json");
        if (!File.Exists(path))
        {
            return null;
        }

        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var value = document.RootElement;
        var result = new ContractLock(
            value.GetProperty("contractVersion").GetString() ?? string.Empty,
            value.GetProperty("sourceRepository").GetString() ?? string.Empty,
            value.GetProperty("sourceTag").GetString() ?? string.Empty,
            value.GetProperty("sourceCommit").GetString() ?? string.Empty,
            value.GetProperty("manifestSHA256").GetString() ?? string.Empty);
        if (!System.Text.RegularExpressions.Regex.IsMatch(result.SourceCommit, "^[0-9a-f]{40}$") ||
            !System.Text.RegularExpressions.Regex.IsMatch(result.ManifestSha256, "^[0-9a-f]{64}$"))
        {
            throw new InvalidDataException("The ARSS Contract lock is invalid.");
        }

        var actualManifestHash = Convert.ToHexStringLower(
            SHA256.HashData(File.ReadAllBytes(Path.Combine(root, "manifest.sha256"))));
        if (!string.Equals(actualManifestHash, result.ManifestSha256, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The ARSS Contract lock does not match manifest.sha256.");
        }

        return result;
    }

    private static bool IsLowerHex(char value) =>
        value is >= '0' and <= '9' or >= 'a' and <= 'f';
}
