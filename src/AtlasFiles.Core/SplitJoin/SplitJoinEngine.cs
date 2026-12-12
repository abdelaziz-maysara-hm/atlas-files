using System.Security.Cryptography;
using System.Text.Json;

namespace AtlasFiles.Core.SplitJoin;

public sealed class SplitManifest
{
    public int Version { get; set; } = 1;
    public string OriginalName { get; set; } = "";
    public long OriginalSize { get; set; }
    public long PartSize { get; set; }
    public string Sha256 { get; set; } = "";
    public List<SplitPart> Parts { get; set; } = [];
}

public sealed class SplitPart
{
    public int Index { get; set; }
    public string FileName { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
}

public sealed record SplitResult(string ManifestPath, string Directory, int PartCount, string Sha256);

public sealed record JoinResult(string OutputPath, long Bytes, string Sha256);

public static class SplitJoinEngine
{
    public const long Preset25Mb = 25L * 1024 * 1024;
    public const long Preset100Mb = 100L * 1024 * 1024;

    public static SplitResult Split(string sourceFile, string outputDirectory, long partSize, IProgress<ProgressReport>? progress = null, CancellationToken cancellationToken = default)
    {
        if (partSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(partSize), "Part size must be greater than zero.");
        }

        var source = Path.GetFullPath(sourceFile);
        if (!File.Exists(source))
        {
            throw new FileNotFoundException("File to split was not found.", source);
        }

        var directory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(directory);
        var originalName = Path.GetFileName(source);
        var length = new FileInfo(source).Length;
        var manifest = new SplitManifest
        {
            OriginalName = originalName,
            OriginalSize = length,
            PartSize = partSize,
        };

        using var input = Sha256Hash.OpenRead(source, 1024 * 128);
        using var whole = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 128];
        long remaining = length;
        var index = 1;
        long writtenTotal = 0;
        while (remaining > 0 || (length == 0 && index == 1))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var partName = $"{originalName}.part{index:000}";
            var partPath = Path.Combine(directory, partName);
            var partLimit = length == 0 ? 0 : Math.Min(partSize, remaining);
            using var partHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long partWritten = 0;
            using (var output = File.Create(partPath))
            {
                while (partWritten < partLimit)
                {
                    var chunk = (int)Math.Min(buffer.Length, partLimit - partWritten);
                    var read = input.Read(buffer, 0, chunk);
                    if (read == 0)
                    {
                        break;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                    partHash.AppendData(buffer.AsSpan(0, read));
                    whole.AppendData(buffer.AsSpan(0, read));
                    partWritten += read;
                    writtenTotal += read;
                    progress?.Report(ProgressReport.OfBytes(writtenTotal, Math.Max(1, length), "Writing " + partName));
                }
            }

            manifest.Parts.Add(new SplitPart
            {
                Index = index,
                FileName = partName,
                Size = partWritten,
                Sha256 = Sha256Hash.ToHex(partHash.GetHashAndReset()),
            });
            remaining -= partWritten;
            index++;
            if (length == 0)
            {
                break;
            }
        }

        manifest.Sha256 = Sha256Hash.ToHex(whole.GetHashAndReset());
        var manifestPath = Path.Combine(directory, originalName + ".atlas-split.json");
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, JsonOptions()));
        progress?.Report(new ProgressReport(100, $"Split into {manifest.Parts.Count} parts."));
        return new SplitResult(manifestPath, directory, manifest.Parts.Count, manifest.Sha256);
    }

    public static JoinResult Join(string manifestPath, string? outputFile = null, IProgress<ProgressReport>? progress = null, CancellationToken cancellationToken = default)
    {
        var manifestFull = Path.GetFullPath(manifestPath);
        if (!File.Exists(manifestFull))
        {
            throw new FileNotFoundException("Split manifest was not found.", manifestFull);
        }

        var manifest = JsonSerializer.Deserialize<SplitManifest>(File.ReadAllText(manifestFull), JsonOptions())
            ?? throw new InvalidOperationException("The split manifest is empty.");
        if (manifest.Parts.Count == 0)
        {
            throw new InvalidOperationException("The split manifest lists no parts.");
        }

        var ordered = manifest.Parts.OrderBy(part => part.Index).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].Index != i + 1)
            {
                throw new InvalidOperationException("The manifest part order is not contiguous.");
            }
        }

        var directory = Path.GetDirectoryName(manifestFull)!;
        var output = string.IsNullOrWhiteSpace(outputFile)
            ? Path.Combine(directory, manifest.OriginalName)
            : Path.GetFullPath(outputFile);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var temporary = output + ".atlas-joining";
        TryDelete(temporary);
        long total = ordered.Sum(part => part.Size);
        long written = 0;
        try
        {
            using var whole = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var destination = File.Create(temporary))
            {
                foreach (var part in ordered)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var partPath = Path.Combine(directory, part.FileName);
                    if (!File.Exists(partPath))
                    {
                        throw new FileNotFoundException("Missing split part " + part.FileName, partPath);
                    }

                    using var partHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    using var input = Sha256Hash.OpenRead(partPath, 1024 * 128);
                    var buffer = new byte[1024 * 128];
                    long partWritten = 0;
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        destination.Write(buffer, 0, read);
                        partHash.AppendData(buffer.AsSpan(0, read));
                        whole.AppendData(buffer.AsSpan(0, read));
                        partWritten += read;
                        written += read;
                        progress?.Report(ProgressReport.OfBytes(written, Math.Max(1, total), "Joining " + part.FileName));
                    }

                    var actualPart = Sha256Hash.ToHex(partHash.GetHashAndReset());
                    if (!string.Equals(actualPart, part.Sha256, StringComparison.OrdinalIgnoreCase) || partWritten != part.Size)
                    {
                        throw new InvalidDataException("Part " + part.FileName + " failed its SHA-256 check.");
                    }
                }
            }

            var actual = Sha256Hash.ToHex(whole.GetHashAndReset());
            if (!string.Equals(actual, manifest.Sha256, StringComparison.OrdinalIgnoreCase) || written != manifest.OriginalSize)
            {
                throw new InvalidDataException("Joined file SHA-256 does not match the manifest. The parts were not combined.");
            }

            if (File.Exists(output))
            {
                File.Delete(output);
            }

            File.Move(temporary, output);
            progress?.Report(new ProgressReport(100, "Join verified."));
            return new JoinResult(output, written, actual);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static JsonSerializerOptions JsonOptions() => new() { WriteIndented = true };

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
            // The caller still receives the integrity error.
        }
    }
}
