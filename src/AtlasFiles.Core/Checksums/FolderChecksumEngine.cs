namespace AtlasFiles.Core.Checksums;

public enum ChecksumState
{
    Ok,
    Modified,
    Missing,
    Extra,
    Unreadable,
}

public sealed record ChecksumRow(string RelativePath, ChecksumState State, string? ExpectedHash, string? ActualHash);

public sealed record ChecksumGenerateResult(string ManifestPath, int FileCount);

public sealed record ChecksumVerifyResult(string ManifestPath, IReadOnlyList<ChecksumRow> Rows)
{
    public int Ok => Rows.Count(row => row.State == ChecksumState.Ok);
    public int Modified => Rows.Count(row => row.State == ChecksumState.Modified);
    public int Missing => Rows.Count(row => row.State == ChecksumState.Missing);
    public int Extra => Rows.Count(row => row.State == ChecksumState.Extra);
}

public static class FolderChecksumEngine
{
    public const string ManifestName = "SHA256SUMS.txt";

    public static ChecksumGenerateResult Generate(string root, string? manifestPath = null, IProgress<ProgressReport>? progress = null, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetFullPath(root);
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException("Folder was not found: " + directory);
        }

        var output = string.IsNullOrWhiteSpace(manifestPath) ? Path.Combine(directory, ManifestName) : Path.GetFullPath(manifestPath);
        var files = FileTree.EnumerateFiles(directory, cancellationToken)
            .Where(path => !string.Equals(Path.GetFullPath(path), output, StringComparison.OrdinalIgnoreCase))
            .Select(path => FileTree.Relative(directory, path))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        var lines = new List<string>(files.Count);
        for (var i = 0; i < files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = files[i];
            if (relative.Contains('\n') || relative.Contains('\r'))
            {
                throw new InvalidOperationException("Checksum manifests cannot represent a path that contains a newline: " + relative);
            }

            progress?.Report(ProgressReport.Of(i, files.Count, "Hashing " + relative));
            var hash = Sha256Hash.OfFile(Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar)), cancellationToken);
            lines.Add(hash + "  " + relative);
        }

        var folder = Path.GetDirectoryName(output);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        File.WriteAllLines(output, lines);
        progress?.Report(new ProgressReport(100, $"Wrote {files.Count:N0} checksums."));
        return new ChecksumGenerateResult(output, files.Count);
    }

    public static ChecksumVerifyResult Verify(string root, string? manifestPath = null, IProgress<ProgressReport>? progress = null, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetFullPath(root);
        var manifest = string.IsNullOrWhiteSpace(manifestPath) ? Path.Combine(directory, ManifestName) : Path.GetFullPath(manifestPath);
        if (!File.Exists(manifest))
        {
            throw new FileNotFoundException("SHA256SUMS.txt was not found.", manifest);
        }

        var expected = Parse(File.ReadAllLines(manifest));
        var rows = new List<ChecksumRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var (relative, hash) in expected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            index++;
            progress?.Report(ProgressReport.Of(index, expected.Count, "Checking " + relative));
            var path = Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar));
            seen.Add(relative);
            if (!File.Exists(path))
            {
                rows.Add(new ChecksumRow(relative, ChecksumState.Missing, hash, null));
                continue;
            }

            try
            {
                var actual = Sha256Hash.OfFile(path, cancellationToken);
                var state = string.Equals(actual, hash, StringComparison.OrdinalIgnoreCase) ? ChecksumState.Ok : ChecksumState.Modified;
                rows.Add(new ChecksumRow(relative, state, hash, actual));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                rows.Add(new ChecksumRow(relative, ChecksumState.Unreadable, hash, ex.Message));
            }
        }

        foreach (var path in FileTree.EnumerateFiles(directory, cancellationToken))
        {
            if (string.Equals(Path.GetFullPath(path), manifest, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relative = FileTree.Relative(directory, path);
            if (!seen.Contains(relative))
            {
                rows.Add(new ChecksumRow(relative, ChecksumState.Extra, null, null));
            }
        }

        progress?.Report(new ProgressReport(100, "Checksum verification finished."));
        return new ChecksumVerifyResult(manifest, rows.OrderBy(row => row.RelativePath, StringComparer.OrdinalIgnoreCase).ToList());
    }

    public static List<(string Path, string Hash)> Parse(IEnumerable<string> lines)
    {
        var entries = new List<(string, string)>();
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith('\\'))
            {
                line = line[1..];
            }

            if (line.Length < 66 || !IsHex(line[..64]))
            {
                throw new InvalidDataException("Checksum line is not a SHA-256 record: " + raw);
            }

            var marker = line[64..66];
            if (marker is not ("  " or " *"))
            {
                throw new InvalidDataException("Checksum line is missing the path separator: " + raw);
            }

            entries.Add((line[66..], line[..64].ToLowerInvariant()));
        }

        return entries;
    }

    private static bool IsHex(string value) => value.All(character => char.IsAsciiHexDigit(character));
}
