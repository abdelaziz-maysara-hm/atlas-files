using System.Buffers;
using System.Security.Cryptography;

namespace AtlasFiles.Core;

public readonly record struct ProgressReport(double Percent, string Status)
{
    public static ProgressReport Of(int done, int total, string status) =>
        new(total <= 0 ? 100 : Math.Round(done * 100.0 / total, 1), status);

    public static ProgressReport OfBytes(long done, long total, string status) =>
        new(total <= 0 ? 100 : Math.Round(done * 100.0 / total, 1), status);
}

public static class ByteSize
{
    public static string Format(long bytes)
    {
        if (bytes < 0)
        {
            return "0 B";
        }

        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{value:0.##} {units[unit]}";
    }

    public static bool TryParseMegabytes(string? text, out long bytes)
    {
        bytes = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (!double.TryParse(text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var mb) || mb <= 0)
        {
            return false;
        }

        bytes = (long)Math.Round(mb * 1024d * 1024d);
        return bytes > 0;
    }
}

public static class Sha256Hash
{
    public static string OfFile(string path, CancellationToken cancellationToken, int bufferSize = 1024 * 128)
    {
        using var stream = OpenRead(path, bufferSize);
        return OfStream(stream, cancellationToken, bufferSize);
    }

    public static string OfStream(Stream stream, CancellationToken cancellationToken, int bufferSize = 1024 * 128)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
        try
        {
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hasher.AppendData(buffer.AsSpan(0, read));
            }

            return ToHex(hasher.GetHashAndReset());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public static string PartialFile(string path, int window = 64 * 1024)
    {
        using var stream = OpenRead(path, window);
        var length = stream.Length;
        var headLength = (int)Math.Min(window, length);
        var head = new byte[headLength];
        stream.ReadExactly(head);

        byte[] tail;
        if (length <= headLength)
        {
            tail = [];
        }
        else
        {
            var tailLength = (int)Math.Min(window, length - headLength);
            tail = new byte[tailLength];
            stream.Seek(-tailLength, SeekOrigin.End);
            stream.ReadExactly(tail);
        }

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hasher.AppendData(head);
        hasher.AppendData(tail);
        hasher.AppendData(BitConverter.GetBytes(length));
        return ToHex(hasher.GetHashAndReset());
    }

    public static string ToHex(byte[] hash) => Convert.ToHexString(hash).ToLowerInvariant();

    public static FileStream OpenRead(string path, int bufferSize) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize, FileOptions.SequentialScan);
}

public static class FileTree
{
    public static List<string> EnumerateFiles(string root, CancellationToken cancellationToken)
    {
        var files = new List<string>();
        Walk(Path.GetFullPath(root), files, cancellationToken);
        return files;
    }

    public static string Relative(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative.Replace('\\', '/');
    }

    private static void Walk(string directory, List<string> files, CancellationToken cancellationToken)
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

            if ((attributes & FileAttributes.Directory) != 0)
            {
                Walk(entry, files, cancellationToken);
            }
            else
            {
                files.Add(entry);
            }
        }
    }
}

public static class TextMatch
{
    public static bool IsWildcardMatch(string pattern, string value)
    {
        if (string.IsNullOrEmpty(pattern) || pattern == "*")
        {
            return true;
        }

        var expression = "^" + RegexEscapeWildcard(pattern) + "$";
        return RegexMatch(expression, value);
    }

    public static bool IsRegexMatch(string pattern, string value)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            return true;
        }

        return RegexMatch(pattern, value);
    }

    private static bool RegexMatch(string pattern, string value)
    {
        try
        {
            return System.Text.RegularExpressions.Regex.IsMatch(
                value,
                pattern,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(500));
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static string RegexEscapeWildcard(string pattern)
    {
        var escaped = System.Text.RegularExpressions.Regex.Escape(pattern);
        return escaped.Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal);
    }
}
