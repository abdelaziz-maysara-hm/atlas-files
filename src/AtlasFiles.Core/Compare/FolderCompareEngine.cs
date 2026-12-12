using System.Text;

namespace AtlasFiles.Core.Compare;

public enum CompareKind
{
    OnlyLeft,
    OnlyRight,
    Different,
    Identical,
}

public sealed record CompareRow(string RelativePath, CompareKind Kind, long LeftSize, long RightSize, string? Detail);

public sealed record CompareReport(string Left, string Right, bool UsedHash, IReadOnlyList<CompareRow> Rows)
{
    public int OnlyLeft => Rows.Count(row => row.Kind == CompareKind.OnlyLeft);
    public int OnlyRight => Rows.Count(row => row.Kind == CompareKind.OnlyRight);
    public int Different => Rows.Count(row => row.Kind == CompareKind.Different);
    public int Identical => Rows.Count(row => row.Kind == CompareKind.Identical);
}

public static class FolderCompareEngine
{
    public static CompareReport Compare(string leftRoot, string rightRoot, bool useHash, IProgress<ProgressReport>? progress = null, CancellationToken cancellationToken = default)
    {
        var left = Path.GetFullPath(leftRoot);
        var right = Path.GetFullPath(rightRoot);
        if (!Directory.Exists(left))
        {
            throw new DirectoryNotFoundException("Left folder was not found: " + left);
        }

        if (!Directory.Exists(right))
        {
            throw new DirectoryNotFoundException("Right folder was not found: " + right);
        }

        progress?.Report(new ProgressReport(0, "Indexing both folders…"));
        var leftFiles = Index(left, cancellationToken);
        var rightFiles = Index(right, cancellationToken);
        var names = leftFiles.Keys.Union(rightFiles.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
        var rows = new List<CompareRow>(names.Count);
        for (var i = 0; i < names.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = names[i];
            progress?.Report(ProgressReport.Of(i, names.Count, name));
            var inLeft = leftFiles.TryGetValue(name, out var leftInfo);
            var inRight = rightFiles.TryGetValue(name, out var rightInfo);
            if (inLeft && !inRight)
            {
                rows.Add(new CompareRow(name, CompareKind.OnlyLeft, leftInfo.Size, 0, "Only in left"));
                continue;
            }

            if (!inLeft && inRight)
            {
                rows.Add(new CompareRow(name, CompareKind.OnlyRight, 0, rightInfo.Size, "Only in right"));
                continue;
            }

            if (leftInfo.Size != rightInfo.Size)
            {
                rows.Add(new CompareRow(name, CompareKind.Different, leftInfo.Size, rightInfo.Size, "Size differs"));
                continue;
            }

            if (!useHash)
            {
                rows.Add(new CompareRow(name, CompareKind.Identical, leftInfo.Size, rightInfo.Size, "Same size"));
                continue;
            }

            var leftHash = Sha256Hash.OfFile(leftInfo.Path, cancellationToken);
            var rightHash = Sha256Hash.OfFile(rightInfo.Path, cancellationToken);
            if (string.Equals(leftHash, rightHash, StringComparison.OrdinalIgnoreCase))
            {
                rows.Add(new CompareRow(name, CompareKind.Identical, leftInfo.Size, rightInfo.Size, "SHA-256 matches"));
            }
            else
            {
                rows.Add(new CompareRow(name, CompareKind.Different, leftInfo.Size, rightInfo.Size, "SHA-256 differs"));
            }
        }

        progress?.Report(new ProgressReport(100, "Comparison finished."));
        return new CompareReport(left, right, useHash, rows);
    }

    public static string ToCsv(CompareReport report)
    {
        var builder = new StringBuilder();
        builder.AppendLine("RelativePath,Kind,LeftSize,RightSize,Detail");
        foreach (var row in report.Rows)
        {
            builder.Append(Escape(row.RelativePath)).Append(',')
                .Append(row.Kind).Append(',')
                .Append(row.LeftSize).Append(',')
                .Append(row.RightSize).Append(',')
                .Append(Escape(row.Detail ?? ""))
                .AppendLine();
        }

        return builder.ToString();
    }

    public static string ToMarkdown(CompareReport report)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# Folder comparison");
        builder.AppendLine();
        builder.AppendLine("- Left: `" + report.Left + "`");
        builder.AppendLine("- Right: `" + report.Right + "`");
        builder.AppendLine("- Hash: " + (report.UsedHash ? "SHA-256" : "size only"));
        builder.AppendLine($"- Only in left: {report.OnlyLeft}");
        builder.AppendLine($"- Only in right: {report.OnlyRight}");
        builder.AppendLine($"- Different: {report.Different}");
        builder.AppendLine($"- Identical: {report.Identical}");
        builder.AppendLine();
        builder.AppendLine("| Path | Kind | Left | Right | Detail |");
        builder.AppendLine("| --- | --- | ---: | ---: | --- |");
        foreach (var row in report.Rows)
        {
            builder.Append("| ").Append(row.RelativePath.Replace("|", "\\|", StringComparison.Ordinal))
                .Append(" | ").Append(row.Kind)
                .Append(" | ").Append(row.LeftSize)
                .Append(" | ").Append(row.RightSize)
                .Append(" | ").Append((row.Detail ?? "").Replace("|", "\\|", StringComparison.Ordinal))
                .AppendLine(" |");
        }

        return builder.ToString();
    }

    private static Dictionary<string, IndexedFile> Index(string root, CancellationToken cancellationToken)
    {
        var map = new Dictionary<string, IndexedFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in FileTree.EnumerateFiles(root, cancellationToken))
        {
            map[FileTree.Relative(root, path)] = new IndexedFile(path, new FileInfo(path).Length);
        }

        return map;
    }

    private static string Escape(string value)
    {
        var cleaned = value.Replace("\"", "\"\"", StringComparison.Ordinal);
        return cleaned.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + cleaned + "\"" : cleaned;
    }

    private readonly record struct IndexedFile(string Path, long Size);
}
