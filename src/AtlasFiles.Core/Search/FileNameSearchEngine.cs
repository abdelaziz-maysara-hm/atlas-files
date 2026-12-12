using System.Security.Principal;

namespace AtlasFiles.Core.Search;

public enum SearchBackend
{
    NtfsUsnJournal,
    ParallelDirectory,
}

public sealed record UsnRecord(ulong FileId, ulong ParentId, string Name, bool IsDirectory);

public sealed record UsnEntry(string FullPath, bool IsDirectory);

public sealed record FileNameHit(string FullPath, string Name, bool IsDirectory, long Size);

public sealed class FileNameSearchRequest
{
    public required string Root { get; init; }
    public string Pattern { get; init; } = "";
    public bool UseRegex { get; init; }
    public bool MatchFullPath { get; init; }
    public int MaxResults { get; init; } = 10000;
}

public sealed record FileNameSearchResult(SearchBackend Backend, string Mode, string ModeDetail, IReadOnlyList<FileNameHit> Hits, bool Truncated);

public interface IUsnCatalog
{
    bool TryEnumerate(string root, CancellationToken cancellationToken, out IReadOnlyList<UsnEntry> entries, out string? failure);
}

public static class SearchBackendChooser
{
    public static SearchBackend Decide(bool windows, bool elevated, string? fileSystem, bool usnAvailable) =>
        windows && elevated && usnAvailable && string.Equals(fileSystem, "NTFS", StringComparison.OrdinalIgnoreCase)
            ? SearchBackend.NtfsUsnJournal
            : SearchBackend.ParallelDirectory;

    public static string Describe(SearchBackend backend, string? reason)
    {
        if (backend == SearchBackend.NtfsUsnJournal)
        {
            return "NTFS USN journal. File names are read from the volume master file table.";
        }

        var detail = string.IsNullOrWhiteSpace(reason)
            ? "This scan is using a fast parallel directory walk."
            : reason.Trim();
        return "Parallel directory enumeration. " + detail;
    }
}

public static class WindowsElevation
{
    public static bool IsElevated()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

public static class UsnPathBuilder
{
    public const ulong NtfsRootId = 5;

    public static IReadOnlyList<UsnEntry> Build(IReadOnlyList<UsnRecord> records, string volumeRoot)
    {
        var map = new Dictionary<ulong, UsnRecord>(records.Count);
        foreach (var record in records)
        {
            if (record.Name is "." or "..")
            {
                continue;
            }

            map[record.FileId] = record;
        }

        var root = volumeRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var results = new List<UsnEntry>(map.Count);
        foreach (var record in map.Values)
        {
            if (!TryPath(record.FileId, map, root, out var path))
            {
                continue;
            }

            results.Add(new UsnEntry(path, record.IsDirectory));
        }

        return results;
    }

    private static bool TryPath(ulong id, Dictionary<ulong, UsnRecord> map, string volumeRoot, out string path)
    {
        var parts = new List<string>();
        var current = id;
        var guard = 0;
        while (current != NtfsRootId && current != 0)
        {
            if (!map.TryGetValue(current, out var record))
            {
                path = "";
                return false;
            }

            parts.Add(record.Name);
            if (record.ParentId == current)
            {
                break;
            }

            current = record.ParentId;
            if (++guard > 512)
            {
                path = "";
                return false;
            }
        }

        parts.Reverse();
        path = parts.Count == 0 ? volumeRoot : Path.Combine(volumeRoot, Path.Combine(parts.ToArray()));
        return true;
    }
}

public static class VolumeInfo
{
    public static string? TryFileSystem(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrWhiteSpace(root))
            {
                return null;
            }

            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.DriveFormat : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}

public sealed class FileNameSearchEngine
{
    private readonly IUsnCatalog _usn;

    public FileNameSearchEngine(IUsnCatalog? usnCatalog = null)
    {
        _usn = usnCatalog ?? new WindowsUsnCatalog();
    }

    public FileNameSearchResult Search(FileNameSearchRequest request, IProgress<ProgressReport>? progress = null, CancellationToken cancellationToken = default)
    {
        var root = Path.GetFullPath(request.Root);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException("Folder was not found: " + root);
        }

        var fileSystem = VolumeInfo.TryFileSystem(root);
        var elevated = WindowsElevation.IsElevated();
        var wantsUsn = SearchBackendChooser.Decide(OperatingSystem.IsWindows(), elevated, fileSystem, usnAvailable: true) == SearchBackend.NtfsUsnJournal;
        IReadOnlyList<UsnEntry>? entries = null;
        string? failure = null;
        if (wantsUsn && _usn.TryEnumerate(root, cancellationToken, out entries, out failure) && entries is not null)
        {
            progress?.Report(new ProgressReport(40, "Filtering USN file names…"));
            var hits = Filter(entries.Where(entry => IsUnder(root, entry.FullPath)), request, cancellationToken, out var truncated);
            var mode = SearchBackendChooser.Describe(SearchBackend.NtfsUsnJournal, null);
            progress?.Report(new ProgressReport(100, $"Found {hits.Count:N0} names via the USN journal."));
            return new FileNameSearchResult(SearchBackend.NtfsUsnJournal, "NTFS USN journal", mode, hits, truncated);
        }

        var reason = BuildFallbackReason(fileSystem, elevated, wantsUsn ? failure : null);
        progress?.Report(new ProgressReport(5, "Enumerating directories…"));
        var found = EnumerateParallel(root, request, cancellationToken, out var directoryTruncated);
        progress?.Report(new ProgressReport(100, $"Found {found.Count:N0} names."));
        return new FileNameSearchResult(
            SearchBackend.ParallelDirectory,
            "Parallel directory enumeration",
            SearchBackendChooser.Describe(SearchBackend.ParallelDirectory, reason),
            found,
            directoryTruncated);
    }

    private static string BuildFallbackReason(string? fileSystem, bool elevated, string? usnFailure)
    {
        if (!OperatingSystem.IsWindows())
        {
            return "USN journal enumeration is a Windows NTFS feature, so this system uses a directory walk.";
        }

        if (!string.Equals(fileSystem, "NTFS", StringComparison.OrdinalIgnoreCase))
        {
            return $"The volume file system is {fileSystem ?? "unknown"}, not NTFS, so the USN journal is not used.";
        }

        if (!elevated)
        {
            return "The USN journal needs an elevated process. Run Atlas Files as administrator for journal mode. This scan is using a fast parallel walk instead.";
        }

        return string.IsNullOrWhiteSpace(usnFailure)
            ? "The USN journal could not be read, so this scan is using a fast parallel walk."
            : usnFailure;
    }

    private static List<FileNameHit> Filter(IEnumerable<UsnEntry> entries, FileNameSearchRequest request, CancellationToken cancellationToken, out bool truncated)
    {
        var hits = new List<FileNameHit>();
        truncated = false;
        var max = Math.Max(1, request.MaxResults);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(entry.FullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!Matches(request, name, entry.FullPath))
            {
                continue;
            }

            if (hits.Count >= max)
            {
                truncated = true;
                break;
            }

            long size = 0;
            if (!entry.IsDirectory)
            {
                try
                {
                    size = new FileInfo(entry.FullPath).Length;
                }
                catch (IOException)
                {
                    size = 0;
                }
            }

            hits.Add(new FileNameHit(entry.FullPath, name, entry.IsDirectory, size));
        }

        return hits;
    }

    private static List<FileNameHit> EnumerateParallel(string root, FileNameSearchRequest request, CancellationToken cancellationToken, out bool truncated)
    {
        var bucket = new HitBucket(Math.Max(1, request.MaxResults));
        var top = new List<string>();
        ScanDirectory(root, request, bucket, top, cancellationToken);
        if (top.Count > 1)
        {
            Parallel.ForEach(top, new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount),
            }, directory => WalkSequential(directory, request, bucket, cancellationToken));
        }
        else
        {
            foreach (var directory in top)
            {
                WalkSequential(directory, request, bucket, cancellationToken);
            }
        }

        truncated = bucket.Truncated;
        return bucket.Hits;
    }

    private static void WalkSequential(string directory, FileNameSearchRequest request, HitBucket bucket, CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count > 0 && !bucket.IsStopped)
        {
            var current = pending.Pop();
            var nested = new List<string>();
            ScanDirectory(current, request, bucket, nested, cancellationToken);
            for (var i = nested.Count - 1; i >= 0; i--)
            {
                pending.Push(nested[i]);
            }
        }
    }

    private static void ScanDirectory(string directory, FileNameSearchRequest request, HitBucket bucket, List<string> childDirectories, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IEnumerable<string> entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (bucket.IsStopped)
            {
                return;
            }

            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(entry);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            var isDirectory = (attributes & FileAttributes.Directory) != 0;
            if (isDirectory)
            {
                childDirectories.Add(entry);
                bucket.Consider(request, entry, true, 0);
            }
            else
            {
                long size = 0;
                try
                {
                    size = new FileInfo(entry).Length;
                }
                catch (IOException)
                {
                    size = 0;
                }

                bucket.Consider(request, entry, false, size);
            }
        }
    }

    private sealed class HitBucket(int max)
    {
        private readonly Lock _gate = new();
        private int _stopped;

        public List<FileNameHit> Hits { get; } = [];
        public bool Truncated { get; private set; }
        public bool IsStopped => Volatile.Read(ref _stopped) != 0;

        public void Consider(FileNameSearchRequest request, string path, bool isDirectory, long size)
        {
            if (IsStopped)
            {
                return;
            }

            var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!Matches(request, name, path))
            {
                return;
            }

            lock (_gate)
            {
                if (Hits.Count >= max)
                {
                    Truncated = true;
                    Volatile.Write(ref _stopped, 1);
                    return;
                }

                Hits.Add(new FileNameHit(path, name, isDirectory, size));
            }
        }
    }

    private static bool Matches(FileNameSearchRequest request, string name, string fullPath)
    {
        var candidate = request.MatchFullPath ? fullPath.Replace('\\', '/') : name;
        var pattern = request.Pattern ?? "";
        if (request.MatchFullPath)
        {
            pattern = pattern.Replace('\\', '/');
        }

        return request.UseRegex ? TextMatch.IsRegexMatch(pattern, candidate) : TextMatch.IsWildcardMatch(pattern, candidate);
    }

    private static bool IsUnder(string root, string path)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path);
        return full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)
            || string.Equals(full, Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase);
    }
}
