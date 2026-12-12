using System.Diagnostics;
using System.Security.Cryptography;

namespace AtlasFiles.Core.Copy;

public sealed record CopyMismatch(string RelativePath, string SourceHash, string DestinationHash);

public sealed record CopyResult(string Destination, int FilesCopied, long BytesCopied, double MegabytesPerSecond, IReadOnlyList<CopyMismatch> Mismatches);

public static class VerifiedCopyEngine
{
    public static CopyResult Copy(string source, string destination, IProgress<ProgressReport>? progress = null, CancellationToken cancellationToken = default)
    {
        var from = Path.GetFullPath(source);
        var toRoot = Path.GetFullPath(destination);
        if (File.Exists(from))
        {
            var target = Directory.Exists(toRoot) ? Path.Combine(toRoot, Path.GetFileName(from)) : toRoot;
            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            return CopyFiles([(from, target, Path.GetFileName(from))], progress, cancellationToken, target);
        }

        if (!Directory.Exists(from))
        {
            throw new FileNotFoundException("Nothing to copy at that path.", from);
        }

        var destinationRoot = Directory.Exists(toRoot)
            ? Path.Combine(toRoot, new DirectoryInfo(from).Name)
            : toRoot;
        if (destinationRoot.StartsWith(from.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || string.Equals(destinationRoot, from, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The destination would copy the folder into itself.");
        }

        var pairs = FileTree.EnumerateFiles(from, cancellationToken)
            .Select(path =>
            {
                var relative = FileTree.Relative(from, path);
                var target = Path.Combine(destinationRoot, relative.Replace('/', Path.DirectorySeparatorChar));
                return (path, target, relative);
            })
            .ToList();
        Directory.CreateDirectory(destinationRoot);
        return CopyFiles(pairs, progress, cancellationToken, destinationRoot);
    }

    public static CopyMismatch? CheckDestination(string sourceHash, string destinationPath, string relativePath, CancellationToken cancellationToken)
    {
        var destinationHash = Sha256Hash.OfFile(destinationPath, cancellationToken);
        return string.Equals(sourceHash, destinationHash, StringComparison.OrdinalIgnoreCase)
            ? null
            : new CopyMismatch(relativePath, sourceHash, destinationHash);
    }

    private static CopyResult CopyFiles(List<(string Source, string Destination, string Relative)> pairs, IProgress<ProgressReport>? progress, CancellationToken cancellationToken, string destinationRoot)
    {
        long total = 0;
        foreach (var pair in pairs)
        {
            total += new FileInfo(pair.Source).Length;
        }

        var clock = Stopwatch.StartNew();
        long copiedBytes = 0;
        var mismatches = new List<CopyMismatch>();
        var buffer = new byte[1024 * 128];
        for (var i = 0; i < pairs.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (sourcePath, destinationPath, relative) = pairs[i];
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var input = Sha256Hash.OpenRead(sourcePath, buffer.Length))
            using (var output = File.Create(destinationPath))
            {
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                    hasher.AppendData(buffer.AsSpan(0, read));
                    copiedBytes += read;
                    var speed = Speed(copiedBytes, clock.Elapsed.TotalSeconds);
                    progress?.Report(ProgressReport.OfBytes(copiedBytes, Math.Max(1, total), $"{speed:0.0} MB/s — {relative}"));
                }
            }

            File.SetLastWriteTimeUtc(destinationPath, File.GetLastWriteTimeUtc(sourcePath));
            var sourceHash = Sha256Hash.ToHex(hasher.GetHashAndReset());
            var mismatch = CheckDestination(sourceHash, destinationPath, relative, cancellationToken);
            if (mismatch is not null)
            {
                mismatches.Add(mismatch);
            }
        }

        clock.Stop();
        var finalSpeed = Speed(copiedBytes, clock.Elapsed.TotalSeconds);
        var status = mismatches.Count == 0
            ? $"Copied {pairs.Count} file{(pairs.Count == 1 ? "" : "s")} and verified SHA-256 at {finalSpeed:0.0} MB/s."
            : $"Copied {pairs.Count} file{(pairs.Count == 1 ? "" : "s")} with {mismatches.Count} SHA-256 mismatch{(mismatches.Count == 1 ? "" : "es")}.";
        progress?.Report(new ProgressReport(100, status));
        return new CopyResult(destinationRoot, pairs.Count, copiedBytes, finalSpeed, mismatches);
    }

    private static double Speed(long bytes, double seconds)
    {
        if (seconds < 0.05)
        {
            return 0;
        }

        return bytes / seconds / (1024d * 1024d);
    }
}
