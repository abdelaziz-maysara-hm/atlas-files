using System.Runtime.InteropServices;

namespace AtlasFiles.Core.Duplicates;

public enum KeepPolicy
{
    Oldest,
    Newest,
    ShortestPath,
}

public sealed class DuplicateRequest
{
    public required string Root { get; init; }
    public long MinimumBytes { get; init; } = 1;
    public KeepPolicy Keep { get; init; } = KeepPolicy.Oldest;
}

public sealed record DuplicateFile(string Path, long Size, DateTime LastWriteUtc, bool SuggestedDelete);

public sealed record DuplicateGroup(long Size, string Sha256, string KeeperPath, IReadOnlyList<DuplicateFile> Files);

public sealed record DuplicateReport(IReadOnlyList<DuplicateGroup> Groups, int FilesConsidered, IReadOnlyList<string> Warnings);

public sealed record DeleteResult(int Deleted, IReadOnlyList<string> Errors);

public static class DuplicateFinder
{
    public static DuplicateReport Find(DuplicateRequest request, IProgress<ProgressReport>? progress = null, CancellationToken cancellationToken = default)
    {
        var root = Path.GetFullPath(request.Root);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException("Folder was not found: " + root);
        }

        progress?.Report(new ProgressReport(0, "Grouping files by size…"));
        var warnings = new List<string>();
        var files = new List<FileRef>();
        foreach (var path in FileTree.EnumerateFiles(root, cancellationToken))
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Length < request.MinimumBytes)
                {
                    continue;
                }

                files.Add(new FileRef(path, info.Length, info.LastWriteTimeUtc));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add(path + ": " + ex.Message);
            }
        }

        var sizeGroups = files.GroupBy(file => file.Size).Where(group => group.Count() > 1).ToList();
        var partialCandidates = sizeGroups.SelectMany(group => group).ToList();
        progress?.Report(new ProgressReport(25, $"Hashing headers of {partialCandidates.Count:N0} same-size files…"));
        var partials = HashMany(partialCandidates, file => Sha256Hash.PartialFile(file.Path), progress, 25, 60, cancellationToken, warnings);
        var partialGroups = partials.GroupBy(item => item.Hash).Where(group => group.Count() > 1).SelectMany(group => group.Select(item => item.File)).ToList();

        progress?.Report(new ProgressReport(60, $"Full SHA-256 of {partialGroups.Count:N0} candidates…"));
        var full = HashMany(partialGroups, file => Sha256Hash.OfFile(file.Path, cancellationToken), progress, 60, 95, cancellationToken, warnings);
        var groups = new List<DuplicateGroup>();
        foreach (var hashGroup in full.GroupBy(item => item.Hash).Where(group => group.Count() > 1))
        {
            var members = hashGroup.Select(item => item.File).ToList();
            var keeper = ChooseKeeper(members, request.Keep);
            groups.Add(new DuplicateGroup(
                members[0].Size,
                hashGroup.Key,
                keeper.Path,
                members.Select(file => new DuplicateFile(file.Path, file.Size, file.LastWriteUtc, !string.Equals(file.Path, keeper.Path, StringComparison.OrdinalIgnoreCase))).ToList()));
        }

        groups.Sort((left, right) => right.Size.CompareTo(left.Size));
        progress?.Report(new ProgressReport(100, $"Found {groups.Count:N0} duplicate groups."));
        return new DuplicateReport(groups, files.Count, warnings);
    }

    public static DeleteResult Delete(IReadOnlyList<string> paths, bool recycle, CancellationToken cancellationToken = default)
    {
        var errors = new List<string>();
        var deleted = 0;
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!File.Exists(path))
                {
                    errors.Add(path + " is already gone.");
                    continue;
                }

                FileDisposal.DeleteFile(path, recycle);
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or InvalidOperationException)
            {
                errors.Add(path + ": " + ex.Message);
            }
        }

        return new DeleteResult(deleted, errors);
    }

    private static FileRef ChooseKeeper(List<FileRef> files, KeepPolicy policy) => policy switch
    {
        KeepPolicy.Newest => files.OrderByDescending(file => file.LastWriteUtc).ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase).First(),
        KeepPolicy.ShortestPath => files.OrderBy(file => file.Path.Length).ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase).First(),
        _ => files.OrderBy(file => file.LastWriteUtc).ThenBy(file => file.Path.Length).ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase).First(),
    };

    private static List<(FileRef File, string Hash)> HashMany(List<FileRef> files, Func<FileRef, string> hash, IProgress<ProgressReport>? progress, double from, double to, CancellationToken cancellationToken, List<string> warnings)
    {
        var results = new (FileRef File, string Hash)[files.Count];
        var done = 0;
        var gate = new Lock();
        Parallel.For(0, files.Count, new ParallelOptions
        {
            CancellationToken = cancellationToken,
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount),
        }, index =>
        {
            try
            {
                results[index] = (files[index], hash(files[index]));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lock (gate)
                {
                    warnings.Add(files[index].Path + ": " + ex.Message);
                }

                results[index] = (files[index], "unreadable:" + files[index].Path);
            }

            var count = Interlocked.Increment(ref done);
            if (count % 20 == 0 || count == files.Count)
            {
                var percent = from + ((to - from) * count / Math.Max(1, files.Count));
                progress?.Report(new ProgressReport(Math.Round(percent, 1), $"Hashed {count:N0} of {files.Count:N0}"));
            }
        });

        return results.Where(item => !item.Hash.StartsWith("unreadable:", StringComparison.Ordinal)).ToList();
    }

    private sealed record FileRef(string Path, long Size, DateTime LastWriteUtc);
}

public static class FileDisposal
{
    public static void DeleteFile(string path, bool recycle)
    {
        if (!recycle)
        {
            File.Delete(path);
            return;
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("The Recycle Bin is only available on Windows. Choose permanent delete on this system.");
        }

        Recycle(path);
        if (File.Exists(path))
        {
            throw new IOException("Windows did not move the file to the Recycle Bin.");
        }
    }

    private static void Recycle(string path)
    {
        var operation = new Native.ShFileOp
        {
            Function = Native.Delete,
            From = path + "\0\0",
            Flags = Native.AllowUndo | Native.NoConfirmation | Native.Silent | Native.NoErrorUi,
        };
        var result = Native.SHFileOperation(ref operation);
        if (result != 0 || operation.Aborted)
        {
            throw new IOException("Recycle Bin returned code " + result + ".");
        }
    }

    private static class Native
    {
        public const uint Delete = 3;
        public const ushort AllowUndo = 0x40;
        public const ushort NoConfirmation = 0x10;
        public const ushort Silent = 0x4;
        public const ushort NoErrorUi = 0x400;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct ShFileOp
        {
            public IntPtr Window;
            public uint Function;
            public string? From;
            public string? To;
            public ushort Flags;
            [MarshalAs(UnmanagedType.Bool)]
            public bool Aborted;
            public IntPtr NameMappings;
            public string? Title;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
        public static extern int SHFileOperation(ref ShFileOp operation);
    }
}
