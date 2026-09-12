namespace ARSS.Core.Storage;

/// <summary>
/// Keeps an unpackaged installation's user data independent of its installation
/// directory, and preserves the data of the previously shipped MSIX identity.
/// </summary>
public static class AppDataDirectory
{
    // Resolved with Windows PackageFamilyNameFromId for the original manifest's
    // Name and Publisher="CN=AppPublisher". Never match packages by a name prefix:
    // a differently signed package is not an authorized migration source.
    public const string LegacyPackageFamilyName =
        "74C3599B-D810-41BA-8B4C-F4B1F73DA9F4_1z32rh13vfry6";

    public static string GetUnpackagedPath(string localApplicationData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localApplicationData);
        if (!Path.IsPathFullyQualified(localApplicationData))
        {
            throw new ArgumentException("Local application data must be an absolute path.", nameof(localApplicationData));
        }

        return Path.Combine(Path.GetFullPath(localApplicationData), "vlcekapps", "ARSS");
    }

    public static string PrepareUnpackaged(string localApplicationData)
    {
        var destination = GetUnpackagedPath(localApplicationData);
        var root = Path.GetFullPath(localApplicationData);
        var parent = Path.GetDirectoryName(destination)!;
        RequireOrdinaryDirectoryIfPresent(parent);

        // Any existing destination, even an empty one, is authoritative. Do not
        // merge a second installation's subscriptions or undo the user's removals.
        if (RequireOrdinaryDirectoryIfPresent(destination))
        {
            return destination;
        }

        var packages = Path.Combine(root, "Packages");
        var legacyPackage = Path.Combine(packages, LegacyPackageFamilyName);
        var legacy = Path.Combine(legacyPackage, "LocalState");
        var hasLegacy = RequireOrdinaryDirectoryIfPresent(packages) &&
            RequireOrdinaryDirectoryIfPresent(legacyPackage) &&
            RequireOrdinaryDirectoryIfPresent(legacy);

        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, $".ARSS-migration-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            if (hasLegacy)
            {
                CopyDirectory(legacy, staging);
            }

            try
            {
                // The new store appears only after the complete copy succeeds.
                // A crash cannot make a partial copy look like initialized data.
                Directory.Move(staging, destination);
            }
            catch (IOException) when (RequireOrdinaryDirectoryIfPresent(destination))
            {
                // A concurrent first launch has already committed its whole store.
                // Keep that store unchanged rather than replacing or merging it.
            }

            return destination;
        }
        finally
        {
            DeleteOwnStagingDirectory(staging);
        }
    }

    private static bool RequireOrdinaryDirectoryIfPresent(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0 ||
            (attributes & FileAttributes.Directory) == 0)
        {
            throw new IOException("An ARSS data directory is a file or a symbolic link; automatic migration was stopped.");
        }

        return true;
    }

    private static void CopyDirectory(string source, string destination)
    {
        if (!RequireOrdinaryDirectoryIfPresent(source))
        {
            throw new DirectoryNotFoundException("The previous ARSS data directory disappeared during migration.");
        }

        foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos().OrderBy(item => item.Name, StringComparer.Ordinal))
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("The previous ARSS data contains a symbolic link; automatic migration was stopped.");
            }

            var target = Path.Combine(destination, entry.Name);
            if ((entry.Attributes & FileAttributes.Directory) != 0)
            {
                Directory.CreateDirectory(target);
                CopyDirectory(entry.FullName, target);
                continue;
            }

            // No writer or deletion may overlap copying a file. In particular,
            // active store lock files cause a safe failure instead of data loss.
            using var input = new FileStream(entry.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
            output.Flush(flushToDisk: true);
        }
    }

    private static void DeleteOwnStagingDirectory(string staging)
    {
        try
        {
            if (Directory.Exists(staging))
            {
                // This path is the unique directory created by this invocation;
                // it contains only ordinary copies, never the legacy originals.
                Directory.Delete(staging, recursive: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A leftover staging directory is never mistaken for the real store.
            // Preserve the original migration failure for the launch error dialog.
            System.Diagnostics.Debug.WriteLine($"ARSS migration staging cleanup failed: {error.Message}");
        }
    }
}
