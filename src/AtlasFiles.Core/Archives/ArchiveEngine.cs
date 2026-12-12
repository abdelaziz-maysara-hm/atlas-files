using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Compressors;
using SharpCompress.Compressors.BZip2;
using SharpCompress.Compressors.Deflate;
using SharpCompress.Readers;
using SharpCompress.Writers;

namespace AtlasFiles.Core.Archives;

public enum ArchiveCreateFormat
{
    Zip,
    Tar,
    GZip,
    BZip2,
}

public sealed record ArchiveEntryInfo(string Path, long Size, long CompressedSize, bool IsDirectory, DateTime? ModifiedUtc, string? LinkTarget);

public sealed record ArchiveListing(string ArchivePath, string Format, IReadOnlyList<ArchiveEntryInfo> Entries);

public sealed record ArchiveCreateResult(string OutputPath, int FileCount, string Format);

public sealed record ArchiveExtractResult(string OutputDirectory, int FileCount, IReadOnlyList<string> Warnings);

public sealed class ZipSlipException : IOException
{
    public ZipSlipException(string entryName)
        : base("Blocked a path-traversal archive entry (Zip Slip): " + entryName)
    {
        EntryName = entryName;
    }

    public string EntryName { get; }
}

public static class ZipSlipGuard
{
    public static string Resolve(string destinationRoot, string entryName)
    {
        if (string.IsNullOrWhiteSpace(entryName))
        {
            throw new ZipSlipException(entryName ?? "");
        }

        if (entryName.Contains('\0'))
        {
            throw new ZipSlipException(entryName);
        }

        var normalized = entryName.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.StartsWith("//", StringComparison.Ordinal))
        {
            throw new ZipSlipException(entryName);
        }

        if (normalized.Length >= 2 && normalized[1] == ':')
        {
            throw new ZipSlipException(entryName);
        }

        if (normalized.Contains(':'))
        {
            throw new ZipSlipException(entryName);
        }

        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var stack = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            if (part is "." or "")
            {
                continue;
            }

            if (part == "..")
            {
                if (stack.Count == 0)
                {
                    throw new ZipSlipException(entryName);
                }

                stack.RemoveAt(stack.Count - 1);
                continue;
            }

            stack.Add(part);
        }

        var root = Path.GetFullPath(destinationRoot);
        var combined = root;
        foreach (var part in stack)
        {
            combined = Path.Combine(combined, part);
        }

        var full = Path.GetFullPath(combined);
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
        {
            throw new ZipSlipException(entryName);
        }

        return full;
    }
}

public static class ArchiveEngine
{
    public static ArchiveListing List(string archivePath, CancellationToken cancellationToken = default)
    {
        var full = Path.GetFullPath(archivePath);
        if (!File.Exists(full))
        {
            throw new FileNotFoundException("Archive was not found.", full);
        }

        if (IsRawBzip2(full))
        {
            return new ArchiveListing(full, "BZip2", [RawBzipEntry(full)]);
        }

        try
        {
            using var archive = ArchiveFactory.OpenArchive(full, new ReaderOptions());
            var entries = ReadArchiveEntries(archive, cancellationToken);
            return new ArchiveListing(full, archive.Type.ToString(), entries);
        }
        catch (Exception ex) when (IsFormatMiss(ex))
        {
            var entries = ReadReaderEntries(full, out var format, cancellationToken);
            return new ArchiveListing(full, format, entries);
        }
    }

    public static ArchiveExtractResult Extract(string archivePath, string destinationDirectory, IProgress<ProgressReport>? progress = null, CancellationToken cancellationToken = default)
    {
        var listing = List(archivePath, cancellationToken);
        var destination = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(destination);

        var warnings = new List<string>();
        var writable = new List<(ArchiveEntryInfo Entry, string Target)>();
        foreach (var entry in listing.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(entry.Path))
            {
                continue;
            }

            if (!string.IsNullOrEmpty(entry.LinkTarget))
            {
                warnings.Add("Skipped symbolic link: " + entry.Path);
                continue;
            }

            var target = ZipSlipGuard.Resolve(destination, entry.Path);
            writable.Add((entry, target));
        }

        progress?.Report(new ProgressReport(0, "Extracting " + Path.GetFileName(listing.ArchivePath)));
        var written = 0;
        if (IsRawBzip2(listing.ArchivePath))
        {
            var target = writable[0].Target;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            ExtractRawBzip2(listing.ArchivePath, target, cancellationToken);
            written = 1;
        }
        else if (TryExtractArchive(listing.ArchivePath, writable, progress, cancellationToken, ref written))
        {
            // random-access formats
        }
        else
        {
            written = ExtractWithReader(listing.ArchivePath, destination, writable.Select(item => item.Entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase), progress, cancellationToken);
        }

        progress?.Report(new ProgressReport(100, $"Extracted {written} file{(written == 1 ? "" : "s")}."));
        return new ArchiveExtractResult(destination, written, warnings);
    }

    public static ArchiveCreateResult Create(string sourcePath, string outputFile, ArchiveCreateFormat format, IProgress<ProgressReport>? progress = null, CancellationToken cancellationToken = default)
    {
        var source = Path.GetFullPath(sourcePath);
        var output = Path.GetFullPath(outputFile);
        if (!File.Exists(source) && !Directory.Exists(source))
        {
            throw new FileNotFoundException("Nothing to archive at that path.", source);
        }

        var directory = Path.GetDirectoryName(output);
        if (string.IsNullOrEmpty(directory))
        {
            throw new InvalidOperationException("The archive path needs a folder.");
        }

        Directory.CreateDirectory(directory);
        if (File.Exists(output))
        {
            File.Delete(output);
        }

        try
        {
            var count = format switch
            {
                ArchiveCreateFormat.Zip => WriteZipOrTar(source, output, ArchiveType.Zip, WriterOptions.ForZip(CompressionType.Deflate), progress, cancellationToken),
                ArchiveCreateFormat.Tar => WriteZipOrTar(source, output, ArchiveType.Tar, WriterOptions.ForTar(CompressionType.None), progress, cancellationToken),
                ArchiveCreateFormat.GZip => WriteGzip(source, output, progress, cancellationToken),
                ArchiveCreateFormat.BZip2 => WriteBzip2(source, output, progress, cancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(format), format, "That archive format cannot be created."),
            };
            progress?.Report(new ProgressReport(100, "Archive created."));
            return new ArchiveCreateResult(output, count, Describe(format, Directory.Exists(source)));
        }
        catch
        {
            TryDelete(output);
            throw;
        }
    }

    public static string SuggestOutputName(string sourcePath, ArchiveCreateFormat format)
    {
        var source = Path.GetFullPath(sourcePath);
        var directorySource = Directory.Exists(source);
        var name = directorySource ? new DirectoryInfo(source).Name : Path.GetFileName(source);
        return format switch
        {
            ArchiveCreateFormat.Zip => name + ".zip",
            ArchiveCreateFormat.Tar => name + ".tar",
            ArchiveCreateFormat.GZip => directorySource ? name + ".tar.gz" : name + ".gz",
            ArchiveCreateFormat.BZip2 => directorySource ? name + ".tar.bz2" : name + ".bz2",
            _ => name + ".zip",
        };
    }

    private static int WriteZipOrTar(string source, string output, ArchiveType type, WriterOptions options, IProgress<ProgressReport>? progress, CancellationToken cancellationToken)
    {
        var files = Collect(source, output, cancellationToken);
        using var stream = File.Create(output);
        using var writer = WriterFactory.OpenWriter(stream, type, options);
        WriteEntries(writer, source, files, progress, cancellationToken);
        return files.Count;
    }

    private static int WriteGzip(string source, string output, IProgress<ProgressReport>? progress, CancellationToken cancellationToken)
    {
        if (Directory.Exists(source))
        {
            return WriteCompressedTar(source, output, CompressionType.GZip, progress, cancellationToken);
        }

        progress?.Report(new ProgressReport(10, "Compressing " + Path.GetFileName(source)));
        using var input = File.OpenRead(source);
        using var outputStream = File.Create(output);
        using var gzip = new GZipStream(outputStream, CompressionMode.Compress);
        gzip.FileName = Path.GetFileName(source);
        input.CopyTo(gzip);
        cancellationToken.ThrowIfCancellationRequested();
        return 1;
    }

    private static int WriteBzip2(string source, string output, IProgress<ProgressReport>? progress, CancellationToken cancellationToken)
    {
        if (Directory.Exists(source))
        {
            return WriteCompressedTar(source, output, CompressionType.BZip2, progress, cancellationToken);
        }

        progress?.Report(new ProgressReport(10, "Compressing " + Path.GetFileName(source)));
        using var input = File.OpenRead(source);
        using var outputStream = File.Create(output);
        using var bzip = BZip2Stream.Create(outputStream, CompressionMode.Compress, decompressConcatenated: false);
        input.CopyTo(bzip);
        bzip.Finish();
        cancellationToken.ThrowIfCancellationRequested();
        return 1;
    }

    private static int WriteCompressedTar(string source, string output, CompressionType compression, IProgress<ProgressReport>? progress, CancellationToken cancellationToken)
    {
        var files = Collect(source, output, cancellationToken);
        using var stream = File.Create(output);
        using var writer = WriterFactory.OpenWriter(stream, ArchiveType.Tar, WriterOptions.ForTar(compression));
        WriteEntries(writer, source, files, progress, cancellationToken);
        return files.Count;
    }

    private static void WriteEntries(IWriter writer, string source, IReadOnlyList<string> files, IProgress<ProgressReport>? progress, CancellationToken cancellationToken)
    {
        var root = Directory.Exists(source) ? source : Path.GetDirectoryName(source)!;
        for (var i = 0; i < files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = FileTree.Relative(root, files[i]);
            progress?.Report(ProgressReport.Of(i, files.Count, "Adding " + relative));
            writer.Write(relative, files[i]);
        }
    }

    private static List<string> Collect(string source, string output, CancellationToken cancellationToken)
    {
        if (File.Exists(source))
        {
            return [source];
        }

        return FileTree.EnumerateFiles(source, cancellationToken)
            .Where(path => !string.Equals(Path.GetFullPath(path), output, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private static List<ArchiveEntryInfo> ReadArchiveEntries(IArchive archive, CancellationToken cancellationToken)
    {
        if (archive.IsEncrypted)
        {
            throw new InvalidOperationException("This archive is encrypted. Atlas Files does not store or crack passwords.");
        }

        var entries = new List<ArchiveEntryInfo>();
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            entries.Add(ToInfo(entry));
        }

        return entries;
    }

    private static List<ArchiveEntryInfo> ReadReaderEntries(string path, out string format, CancellationToken cancellationToken)
    {
        using var stream = File.OpenRead(path);
        using var reader = ReaderFactory.OpenReader(stream, new ReaderOptions());
        format = reader.Type.ToString();
        var entries = new List<ArchiveEntryInfo>();
        while (reader.MoveToNextEntry())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.Entry.IsEncrypted)
            {
                throw new InvalidOperationException("This archive is encrypted. Atlas Files does not store or crack passwords.");
            }

            entries.Add(ToInfo(reader.Entry));
        }

        return entries;
    }

    private static bool TryExtractArchive(string path, List<(ArchiveEntryInfo Entry, string Target)> writable, IProgress<ProgressReport>? progress, CancellationToken cancellationToken, ref int written)
    {
        IArchive archive;
        try
        {
            archive = ArchiveFactory.OpenArchive(path, new ReaderOptions());
        }
        catch (Exception ex) when (IsFormatMiss(ex))
        {
            return false;
        }

        using (archive)
        {
            var byKey = archive.Entries.ToDictionary(entry => entry.Key ?? "", entry => entry, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < writable.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (info, target) = writable[i];
                progress?.Report(ProgressReport.Of(i, writable.Count, "Extracting " + info.Path));
                if (info.IsDirectory)
                {
                    Directory.CreateDirectory(target);
                    continue;
                }

                if (!byKey.TryGetValue(info.Path, out var entry))
                {
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var source = entry.OpenEntryStream();
                using var destination = File.Create(target);
                source.CopyTo(destination);
                written++;
            }
        }

        return true;
    }

    private static int ExtractWithReader(string path, string destination, HashSet<string> allowed, IProgress<ProgressReport>? progress, CancellationToken cancellationToken)
    {
        using var stream = File.OpenRead(path);
        using var reader = ReaderFactory.OpenReader(stream, new ReaderOptions());
        var written = 0;
        var index = 0;
        var total = Math.Max(1, allowed.Count);
        while (reader.MoveToNextEntry())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = reader.Entry;
            index++;
            if (string.IsNullOrWhiteSpace(entry.Key) || !allowed.Contains(entry.Key))
            {
                continue;
            }

            var target = ZipSlipGuard.Resolve(destination, entry.Key);
            progress?.Report(ProgressReport.Of(index, total, "Extracting " + entry.Key));
            if (entry.IsDirectory)
            {
                Directory.CreateDirectory(target);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var destinationStream = File.Create(target);
            reader.WriteEntryTo(destinationStream);
            written++;
        }

        return written;
    }

    private static ArchiveEntryInfo ToInfo(IEntry entry) =>
        new(entry.Key ?? "", entry.Size < 0 ? 0 : entry.Size, entry.CompressedSize < 0 ? 0 : entry.CompressedSize, entry.IsDirectory, entry.LastModifiedTime, string.IsNullOrEmpty(entry.LinkTarget) ? null : entry.LinkTarget);

    private static bool IsRawBzip2(string path)
    {
        var name = Path.GetFileName(path);
        if (name.EndsWith(".tar.bz2", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".tbz2", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".tbz", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!name.EndsWith(".bz2", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".bzip2", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Span<byte> magic = stackalloc byte[3];
        using var stream = File.OpenRead(path);
        return stream.Read(magic) == 3 && magic[0] == (byte)'B' && magic[1] == (byte)'Z' && magic[2] == (byte)'h';
    }

    private static ArchiveEntryInfo RawBzipEntry(string path)
    {
        var name = Path.GetFileName(path);
        var inner = name.EndsWith(".bz2", StringComparison.OrdinalIgnoreCase)
            ? name[..^4]
            : name.EndsWith(".bzip2", StringComparison.OrdinalIgnoreCase) ? name[..^6] : name + ".out";
        if (string.IsNullOrWhiteSpace(inner))
        {
            inner = "file";
        }

        return new ArchiveEntryInfo(inner, 0, new FileInfo(path).Length, false, File.GetLastWriteTimeUtc(path), null);
    }

    private static void ExtractRawBzip2(string path, string target, CancellationToken cancellationToken)
    {
        using var input = File.OpenRead(path);
        using var bzip = BZip2Stream.Create(input, CompressionMode.Decompress, decompressConcatenated: false);
        using var output = File.Create(target);
        var buffer = new byte[1024 * 64];
        int read;
        while ((read = bzip.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            output.Write(buffer, 0, read);
        }
    }

    private static bool IsFormatMiss(Exception ex) =>
        ex is not OperationCanceledException
        && ex is not ZipSlipException
        && (ex is InvalidOperationException or InvalidDataException
            || ex.GetType().Name.Contains("InvalidFormat", StringComparison.Ordinal)
            || ex.GetType().Name.Contains("Archive", StringComparison.Ordinal));

    private static string Describe(ArchiveCreateFormat format, bool directory) => format switch
    {
        ArchiveCreateFormat.GZip when directory => "TAR.GZIP",
        ArchiveCreateFormat.BZip2 when directory => "TAR.BZIP2",
        _ => format.ToString().ToUpperInvariant(),
    };

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // The failed archive is left for the user only when the OS refuses the delete.
        }
    }
}
