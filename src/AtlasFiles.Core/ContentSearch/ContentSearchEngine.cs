using System.Text;

namespace AtlasFiles.Core.ContentSearch;

public sealed class ContentSearchRequest
{
    public required string Root { get; init; }
    public required string Query { get; init; }
    public bool UseRegex { get; init; }
    public bool IgnoreCase { get; init; } = true;
    public string Extensions { get; init; } = "";
    public long MaxFileBytes { get; init; } = 32L * 1024 * 1024;
    public int MaxHits { get; init; } = 5000;
}

public sealed record ContentHit(string Path, int LineNumber, string Snippet, int HighlightStart, int HighlightLength);

public sealed record ContentSearchResult(IReadOnlyList<ContentHit> Hits, int FilesScanned, int BinarySkipped, int TooLargeSkipped, bool Truncated);

public static class ContentSearchEngine
{
    public static ContentSearchResult Search(ContentSearchRequest request, IProgress<ProgressReport>? progress = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Query))
        {
            throw new InvalidOperationException("Enter text or a regular expression to search for.");
        }

        var root = Path.GetFullPath(request.Root);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException("Folder was not found: " + root);
        }

        var extensions = ParseExtensions(request.Extensions);
        var matcher = new Matcher(request.Query, request.UseRegex, request.IgnoreCase);
        progress?.Report(new ProgressReport(0, "Listing files…"));
        var files = FileTree.EnumerateFiles(root, cancellationToken)
            .Where(path => extensions.Count == 0 || extensions.Contains(Path.GetExtension(path)))
            .ToList();

        var hits = new List<ContentHit>();
        var scanned = 0;
        var binary = 0;
        var tooLarge = 0;
        var truncated = 0;
        var gate = new Lock();
        var max = Math.Max(1, request.MaxHits);
        var done = 0;

        Parallel.ForEach(files, new ParallelOptions
        {
            CancellationToken = cancellationToken,
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount),
        }, file =>
        {
            if (Volatile.Read(ref truncated) != 0)
            {
                return;
            }

            var outcome = ScanFile(file, request.MaxFileBytes, matcher, max, cancellationToken);
            var index = Interlocked.Increment(ref done);
            if (index % 40 == 0 || index == files.Count)
            {
                progress?.Report(ProgressReport.Of(index, files.Count, "Searching " + Path.GetFileName(file)));
            }

            lock (gate)
            {
                switch (outcome.Kind)
                {
                    case ScanKind.Binary:
                        binary++;
                        break;
                    case ScanKind.TooLarge:
                        tooLarge++;
                        break;
                    default:
                        scanned++;
                        break;
                }

                foreach (var hit in outcome.Hits)
                {
                    if (hits.Count >= max)
                    {
                        Volatile.Write(ref truncated, 1);
                        break;
                    }

                    hits.Add(hit);
                }
            }
        });

        progress?.Report(new ProgressReport(100, $"Found {hits.Count:N0} matches in {scanned:N0} files."));
        return new ContentSearchResult(hits, scanned, binary, tooLarge, truncated != 0);
    }

    private static ScanOutcome ScanFile(string path, long maxBytes, Matcher matcher, int maxHits, CancellationToken cancellationToken)
    {
        FileInfo info;
        try
        {
            info = new FileInfo(path);
        }
        catch (IOException)
        {
            return ScanOutcome.Empty;
        }

        if (info.Length > maxBytes)
        {
            return new ScanOutcome(ScanKind.TooLarge, []);
        }

        try
        {
            using var stream = Sha256Hash.OpenRead(path, 64 * 1024);
            var sampleLength = (int)Math.Min(8192, stream.Length);
            var sample = new byte[sampleLength];
            if (sampleLength > 0)
            {
                stream.ReadExactly(sample);
            }

            if (IsBinary(sample))
            {
                return new ScanOutcome(ScanKind.Binary, []);
            }

            stream.Position = 0;
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var hits = new List<ContentHit>();
            var lineNumber = 0;
            while (reader.ReadLine() is { } line)
            {
                cancellationToken.ThrowIfCancellationRequested();
                lineNumber++;
                foreach (var (index, length) in matcher.Find(line))
                {
                    var (snippet, start) = Snippet(line, index, length);
                    hits.Add(new ContentHit(path, lineNumber, snippet, start, length));
                    if (hits.Count >= maxHits)
                    {
                        return new ScanOutcome(ScanKind.Text, hits);
                    }
                }
            }

            return new ScanOutcome(ScanKind.Text, hits);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return ScanOutcome.Empty;
        }
    }

    public static bool IsBinary(ReadOnlySpan<byte> sample)
    {
        if (sample.Length >= 2 && sample[0] == 0xFF && sample[1] == 0xFE)
        {
            return false;
        }

        if (sample.Length >= 2 && sample[0] == 0xFE && sample[1] == 0xFF)
        {
            return false;
        }

        if (sample.Length >= 3 && sample[0] == 0xEF && sample[1] == 0xBB && sample[2] == 0xBF)
        {
            return false;
        }

        var zeros = 0;
        var controls = 0;
        foreach (var value in sample)
        {
            if (value == 0)
            {
                zeros++;
            }
            else if (value < 9 || (value > 13 && value < 32))
            {
                controls++;
            }
        }

        if (zeros > 0)
        {
            return true;
        }

        return sample.Length > 0 && controls * 8 > sample.Length;
    }

    public static (string Snippet, int Start) Snippet(string line, int index, int length, int budget = 180)
    {
        var padding = Math.Max(20, (budget - length) / 2);
        var start = Math.Max(0, index - padding);
        var end = Math.Min(line.Length, index + length + padding);
        var slice = line[start..end].Replace('\t', ' ');
        return (slice, index - start);
    }

    private static HashSet<string> ParseExtensions(string text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in text.Split([',', ';', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var extension = part.StartsWith('.') ? part : "." + part;
            if (extension != ".")
            {
                set.Add(extension);
            }
        }

        return set;
    }

    private enum ScanKind { Text, Binary, TooLarge }

    private readonly record struct ScanOutcome(ScanKind Kind, List<ContentHit> Hits)
    {
        public static ScanOutcome Empty { get; } = new(ScanKind.Text, []);
    }

    private sealed class Matcher
    {
        private readonly string _query;
        private readonly bool _regex;
        private readonly StringComparison _comparison;
        private readonly System.Text.RegularExpressions.Regex? _expression;

        public Matcher(string query, bool regex, bool ignoreCase)
        {
            _query = query;
            _regex = regex;
            _comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (regex)
            {
                var options = System.Text.RegularExpressions.RegexOptions.CultureInvariant;
                if (ignoreCase)
                {
                    options |= System.Text.RegularExpressions.RegexOptions.IgnoreCase;
                }

                _expression = new System.Text.RegularExpressions.Regex(query, options, TimeSpan.FromSeconds(2));
            }
        }

        public IEnumerable<(int Index, int Length)> Find(string line)
        {
            if (_regex)
            {
                System.Text.RegularExpressions.MatchCollection matches;
                try
                {
                    matches = _expression!.Matches(line);
                }
                catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
                {
                    yield break;
                }

                foreach (System.Text.RegularExpressions.Match match in matches)
                {
                    if (match.Length > 0)
                    {
                        yield return (match.Index, match.Length);
                    }
                }

                yield break;
            }

            var from = 0;
            while (from <= line.Length - _query.Length)
            {
                var index = line.IndexOf(_query, from, _comparison);
                if (index < 0)
                {
                    yield break;
                }

                yield return (index, _query.Length);
                from = index + Math.Max(1, _query.Length);
            }
        }
    }
}
