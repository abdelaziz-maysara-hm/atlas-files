namespace AtlasFiles.Core.EmptyFolders;

public static class EmptyFolderFinder
{
    public static IReadOnlyList<string> Find(string root, CancellationToken cancellationToken = default)
    {
        var full = Path.GetFullPath(root);
        if (!Directory.Exists(full))
        {
            throw new DirectoryNotFoundException("Folder was not found: " + full);
        }

        var empty = new List<string>();
        if (IsEmpty(full, empty, cancellationToken))
        {
            empty.Add(full);
        }

        empty.Sort(StringComparer.OrdinalIgnoreCase);
        return empty;
    }

    public static int Delete(IReadOnlyList<string> folders, CancellationToken cancellationToken = default)
    {
        var ordered = folders
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(path => path.Length)
            .ToList();
        var deleted = 0;
        foreach (var folder in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(folder))
            {
                continue;
            }

            Directory.Delete(folder, recursive: false);
            deleted++;
        }

        return deleted;
    }

    private static bool IsEmpty(string directory, List<string> empty, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IEnumerable<string> entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        var folderIsEmpty = true;
        foreach (var entry in entries)
        {
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(entry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            if ((attributes & FileAttributes.Directory) == 0)
            {
                folderIsEmpty = false;
                continue;
            }

            if (IsEmpty(entry, empty, cancellationToken))
            {
                empty.Add(entry);
            }
            else
            {
                folderIsEmpty = false;
            }
        }

        return folderIsEmpty;
    }
}
