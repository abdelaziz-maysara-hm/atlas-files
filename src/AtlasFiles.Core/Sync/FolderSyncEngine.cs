namespace AtlasFiles.Core.Sync;

public enum SyncMode
{
    Mirror,
    UpdateNewer,
    CopyMissing,
}

public enum SyncOperation
{
    Copy,
    Delete,
    Skip,
}

public sealed class SyncRequest
{
    public required string Source { get; init; }
    public required string Destination { get; init; }
    public SyncMode Mode { get; init; } = SyncMode.Mirror;
}

public sealed record SyncItem(string RelativePath, SyncOperation Operation, string Reason, long Size, bool IsDirectory);

public sealed class SyncPlan
{
    public required string Source { get; init; }
    public required string Destination { get; init; }
    public required SyncMode Mode { get; init; }
    public required IReadOnlyList<SyncItem> Items { get; init; }

    public int CopyCount => Items.Count(item => item.Operation == SyncOperation.Copy && !item.IsDirectory);
    public int DeleteCount => Items.Count(item => item.Operation == SyncOperation.Delete);
}

public sealed record SyncResult(int Copied, int Deleted, int Verified, IReadOnlyList<string> Mismatches, IReadOnlyList<string> Errors);

public static class FolderSyncEngine
{
    public static SyncPlan Plan(SyncRequest request, CancellationToken cancellationToken = default)
    {
        var source = Path.GetFullPath(request.Source);
        var destination = Path.GetFullPath(request.Destination);
        EnsureDistinct(source, destination);
        if (!Directory.Exists(source))
        {
            throw new DirectoryNotFoundException("Source folder was not found: " + source);
        }

        var sourceFiles = Index(source, cancellationToken);
        var destinationFiles = Directory.Exists(destination) ? Index(destination, cancellationToken) : new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
        var items = new List<SyncItem>();

        foreach (var (relative, stamp) in sourceFiles.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!destinationFiles.TryGetValue(relative, out var existing))
            {
                items.Add(new SyncItem(relative, SyncOperation.Copy, "Missing in destination", stamp.Size, false));
                continue;
            }

            var sameSize = existing.Size == stamp.Size;
            var sameTime = Math.Abs((existing.LastWriteUtc - stamp.LastWriteUtc).TotalSeconds) < 2;
            switch (request.Mode)
            {
                case SyncMode.CopyMissing:
                    items.Add(new SyncItem(relative, SyncOperation.Skip, "Already in destination", stamp.Size, false));
                    break;
                case SyncMode.UpdateNewer when stamp.LastWriteUtc > existing.LastWriteUtc.AddSeconds(2):
                    items.Add(new SyncItem(relative, SyncOperation.Copy, "Source is newer", stamp.Size, false));
                    break;
                case SyncMode.UpdateNewer:
                    items.Add(new SyncItem(relative, SyncOperation.Skip, "Destination is current", stamp.Size, false));
                    break;
                default:
                    if (sameSize && sameTime)
                    {
                        items.Add(new SyncItem(relative, SyncOperation.Skip, "Already matches", stamp.Size, false));
                    }
                    else
                    {
                        items.Add(new SyncItem(relative, SyncOperation.Copy, sameSize ? "Modified time differs" : "Size differs", stamp.Size, false));
                    }

                    break;
            }
        }

        if (request.Mode == SyncMode.Mirror)
        {
            foreach (var relative in destinationFiles.Keys.Except(sourceFiles.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                items.Add(new SyncItem(relative, SyncOperation.Delete, "Not in source", destinationFiles[relative].Size, false));
            }

            if (Directory.Exists(destination))
            {
                foreach (var directory in ExtraDirectories(source, destination, cancellationToken))
                {
                    items.Add(new SyncItem(directory, SyncOperation.Delete, "Folder not in source", 0, true));
                }
            }
        }

        return new SyncPlan { Source = source, Destination = destination, Mode = request.Mode, Items = items };
    }

    public static SyncResult Execute(SyncPlan plan, bool verifyHash, IProgress<ProgressReport>? progress = null, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(plan.Destination);
        var work = plan.Items.Where(item => item.Operation != SyncOperation.Skip).ToList();
        var copied = 0;
        var deleted = 0;
        var verified = 0;
        var mismatches = new List<string>();
        var errors = new List<string>();
        var fileDeletes = work.Where(item => item.Operation == SyncOperation.Delete && !item.IsDirectory).ToList();
        var directoryDeletes = work.Where(item => item.Operation == SyncOperation.Delete && item.IsDirectory)
            .OrderByDescending(item => item.RelativePath.Length)
            .ToList();
        var copies = work.Where(item => item.Operation == SyncOperation.Copy).ToList();
        var step = 0;
        var total = Math.Max(1, copies.Count + fileDeletes.Count + directoryDeletes.Count);

        foreach (var item in copies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            step++;
            var from = Path.Combine(plan.Source, item.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            var to = Path.Combine(plan.Destination, item.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            progress?.Report(ProgressReport.Of(step, total, "Copying " + item.RelativePath));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(from, to, overwrite: true);
                File.SetLastWriteTimeUtc(to, File.GetLastWriteTimeUtc(from));
                copied++;
                if (verifyHash)
                {
                    var left = Sha256Hash.OfFile(from, cancellationToken);
                    var right = Sha256Hash.OfFile(to, cancellationToken);
                    if (!string.Equals(left, right, StringComparison.OrdinalIgnoreCase))
                    {
                        mismatches.Add(item.RelativePath);
                    }
                    else
                    {
                        verified++;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add(item.RelativePath + ": " + ex.Message);
            }
        }

        foreach (var item in fileDeletes.Concat(directoryDeletes))
        {
            cancellationToken.ThrowIfCancellationRequested();
            step++;
            var path = Path.Combine(plan.Destination, item.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            progress?.Report(ProgressReport.Of(step, total, "Removing " + item.RelativePath));
            try
            {
                if (item.IsDirectory)
                {
                    if (Directory.Exists(path))
                    {
                        Directory.Delete(path, recursive: false);
                        deleted++;
                    }
                }
                else if (File.Exists(path))
                {
                    File.Delete(path);
                    deleted++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add(item.RelativePath + ": " + ex.Message);
            }
        }

        progress?.Report(new ProgressReport(100, $"Copied {copied}, removed {deleted}."));
        return new SyncResult(copied, deleted, verified, mismatches, errors);
    }

    private static Dictionary<string, FileStamp> Index(string root, CancellationToken cancellationToken)
    {
        var map = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in FileTree.EnumerateFiles(root, cancellationToken))
        {
            var info = new FileInfo(path);
            map[FileTree.Relative(root, path)] = new FileStamp(info.Length, info.LastWriteTimeUtc);
        }

        return map;
    }

    private static List<string> ExtraDirectories(string source, string destination, CancellationToken cancellationToken)
    {
        var extras = new List<string>();
        Walk(destination);
        return extras.OrderByDescending(path => path.Length).ToList();

        void Walk(string current)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateDirectories(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            foreach (var child in children)
            {
                var attributes = File.GetAttributes(child);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                Walk(child);
                var relative = FileTree.Relative(destination, child);
                var sourcePath = Path.Combine(source, relative.Replace('/', Path.DirectorySeparatorChar));
                if (!Directory.Exists(sourcePath))
                {
                    extras.Add(relative);
                }
            }
        }
    }

    private static void EnsureDistinct(string source, string destination)
    {
        var left = source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var right = destination.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase)
            || right.StartsWith(left, StringComparison.OrdinalIgnoreCase)
            || left.StartsWith(right, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Source and destination must be different folders, and neither can sit inside the other.");
        }
    }

    private readonly record struct FileStamp(long Size, DateTime LastWriteUtc);
}
