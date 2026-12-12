namespace AtlasFiles.Core.DiskUsage;

public sealed class DiskUsageNode
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public bool IsFile { get; init; }
    public long SizeBytes { get; set; }
    public long FileCount { get; set; }
    public int ChildFolderCount { get; set; }
    public double Percent { get; set; }
    public List<DiskUsageNode> Children { get; } = [];
}

public sealed record LargestFile(string FullPath, long SizeBytes);

public sealed record DiskUsageReport(DiskUsageNode Root, IReadOnlyList<LargestFile> LargestFiles, int InaccessibleDirectories);

public static class DiskUsageEngine
{
    public static DiskUsageReport Analyze(string root, IProgress<ProgressReport>? progress = null, CancellationToken cancellationToken = default, int largestCount = 20)
    {
        var full = Path.GetFullPath(root);
        if (!Directory.Exists(full))
        {
            throw new DirectoryNotFoundException("Folder was not found: " + full);
        }

        var context = new ScanContext(Math.Clamp(largestCount, 1, 500));
        progress?.Report(new ProgressReport(0, "Scanning " + full));
        var name = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrEmpty(name))
        {
            name = full;
        }

        var node = Scan(full, name, context, cancellationToken, parallel: true);
        node.Percent = 100;
        AssignPercents(node);
        progress?.Report(new ProgressReport(100, $"Scanned {node.FileCount:N0} files, {ByteSize.Format(node.SizeBytes)}."));
        return new DiskUsageReport(node, context.Largest.Snapshot(), context.Inaccessible);
    }

    private static DiskUsageNode Scan(string path, string name, ScanContext context, CancellationToken cancellationToken, bool parallel)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var node = new DiskUsageNode { Name = name, FullPath = path };
        var files = new List<string>();
        var directories = new List<string>();
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(path))
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(entry);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Interlocked.Increment(ref context.Inaccessible);
                    continue;
                }

                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    directories.Add(entry);
                }
                else
                {
                    files.Add(entry);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Interlocked.Increment(ref context.Inaccessible);
            return node;
        }

        long fileBytes = 0;
        foreach (var file in files)
        {
            long length;
            try
            {
                length = new FileInfo(file).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Interlocked.Increment(ref context.Inaccessible);
                continue;
            }

            fileBytes += length;
            node.FileCount++;
            context.Largest.Consider(file, length);
            node.Children.Add(new DiskUsageNode
            {
                Name = Path.GetFileName(file),
                FullPath = file,
                IsFile = true,
                SizeBytes = length,
            });
        }

        DiskUsageNode[] children;
        if (parallel && directories.Count > 1)
        {
            children = new DiskUsageNode[directories.Count];
            Parallel.For(0, directories.Count, new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount),
            }, index =>
            {
                children[index] = Scan(directories[index], Path.GetFileName(directories[index]), context, cancellationToken, parallel: false);
            });
        }
        else
        {
            children = new DiskUsageNode[directories.Count];
            for (var i = 0; i < directories.Count; i++)
            {
                children[i] = Scan(directories[i], Path.GetFileName(directories[i]), context, cancellationToken, parallel: false);
            }
        }

        foreach (var child in children)
        {
            node.Children.Add(child);
            node.SizeBytes += child.SizeBytes;
            node.FileCount += child.FileCount;
        }

        node.SizeBytes += fileBytes;
        node.ChildFolderCount = directories.Count;
        node.Children.Sort((left, right) => right.SizeBytes.CompareTo(left.SizeBytes));
        return node;
    }

    private static void AssignPercents(DiskUsageNode node)
    {
        foreach (var child in node.Children)
        {
            child.Percent = node.SizeBytes <= 0 ? 0 : Math.Round(child.SizeBytes * 100.0 / node.SizeBytes, 1);
            if (!child.IsFile)
            {
                AssignPercents(child);
            }
        }
    }

    private sealed class ScanContext(int largestCount)
    {
        public int Inaccessible;
        public LargestCollector Largest { get; } = new(largestCount);
    }

    private sealed class LargestCollector(int capacity)
    {
        private readonly List<LargestFile> _items = [];
        private readonly Lock _gate = new();

        public void Consider(string path, long size)
        {
            lock (_gate)
            {
                if (_items.Count >= capacity && size <= _items[^1].SizeBytes)
                {
                    return;
                }

                _items.Add(new LargestFile(path, size));
                _items.Sort((left, right) => right.SizeBytes.CompareTo(left.SizeBytes));
                if (_items.Count > capacity)
                {
                    _items.RemoveAt(_items.Count - 1);
                }
            }
        }

        public IReadOnlyList<LargestFile> Snapshot()
        {
            lock (_gate)
            {
                return _items.ToList();
            }
        }
    }
}
