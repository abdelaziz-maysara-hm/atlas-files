using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AtlasFiles.Core.Rename;

public enum RenameCaseMode
{
    Unchanged,
    Lower,
    Upper,
    Title,
}

public enum RenameStatus
{
    Ok,
    Unchanged,
    Collision,
    Invalid,
}

public sealed class RenameOptions
{
    public string Template { get; init; } = "{name}{ext}";
    public string Find { get; init; } = "";
    public string Replace { get; init; } = "";
    public bool FindIsRegex { get; init; }
    public bool IgnoreCase { get; init; } = true;
    public string Prefix { get; init; } = "";
    public string Suffix { get; init; } = "";
    public RenameCaseMode CaseMode { get; init; }
    public int NumberStart { get; init; } = 1;
    public int NumberStep { get; init; } = 1;
    public int NumberPadding { get; init; } = 3;
}

public sealed record RenameRow(string OriginalPath, string OriginalName, string NewName, string NewPath, RenameStatus Status, string Detail);

public sealed class RenamePlan
{
    public required IReadOnlyList<RenameRow> Rows { get; init; }

    public bool HasBlockingIssues => Rows.Any(row => row.Status is RenameStatus.Collision or RenameStatus.Invalid);

    public int ChangeCount => Rows.Count(row => row.Status == RenameStatus.Ok);
}

public sealed record RenameApplyResult(int Renamed, string JournalPath, string Message);

public sealed class RenameJournal
{
    public DateTime CreatedUtc { get; set; }
    public List<RenameJournalEntry> Entries { get; set; } = [];
}

public sealed class RenameJournalEntry
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
}

public static class BatchRenameEngine
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string DefaultJournalPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AtlasFiles",
        "last-rename.json");

    public static RenamePlan Preview(IReadOnlyList<string> files, RenameOptions options)
    {
        var ordered = files.Where(path => !string.IsNullOrWhiteSpace(path)).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var rows = new List<RenameRow>(ordered.Count);
        for (var index = 0; index < ordered.Count; index++)
        {
            var path = ordered[index];
            var originalName = Path.GetFileName(path);
            if (!File.Exists(path))
            {
                rows.Add(new RenameRow(path, originalName, originalName, path, RenameStatus.Invalid, "File was not found."));
                continue;
            }

            string newName;
            try
            {
                newName = BuildName(path, originalName, options, options.NumberStart + (index * options.NumberStep));
            }
            catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException or FormatException)
            {
                rows.Add(new RenameRow(path, originalName, originalName, path, RenameStatus.Invalid, ex.Message));
                continue;
            }

            var directory = Path.GetDirectoryName(path) ?? "";
            var newPath = Path.Combine(directory, newName);
            if (string.Equals(newName, originalName, StringComparison.OrdinalIgnoreCase) && string.Equals(newName, originalName, StringComparison.Ordinal))
            {
                rows.Add(new RenameRow(path, originalName, newName, newPath, RenameStatus.Unchanged, "Name stays the same."));
                continue;
            }

            if (string.Equals(newName, originalName, StringComparison.OrdinalIgnoreCase))
            {
                rows.Add(new RenameRow(path, originalName, newName, newPath, RenameStatus.Ok, "Case change only."));
                continue;
            }

            rows.Add(new RenameRow(path, originalName, newName, newPath, RenameStatus.Ok, "Ready."));
        }

        return new RenamePlan { Rows = ApplyCollisions(rows) };
    }

    public static RenameApplyResult Apply(RenamePlan plan, string? journalPath = null, CancellationToken cancellationToken = default)
    {
        if (plan.HasBlockingIssues)
        {
            throw new InvalidOperationException("Rename is blocked until every collision and invalid name is resolved.");
        }

        var moves = plan.Rows.Where(row => row.Status == RenameStatus.Ok).ToList();
        if (moves.Count == 0)
        {
            return new RenameApplyResult(0, journalPath ?? "", "Nothing to rename.");
        }

        var journal = journalPath ?? DefaultJournalPath;
        var directory = Path.GetDirectoryName(journal);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var applied = MoveAll(moves.Select(row => (row.OriginalPath, row.NewPath)).ToList(), cancellationToken);
        var document = new RenameJournal
        {
            CreatedUtc = DateTime.UtcNow,
            Entries = applied.Select(pair => new RenameJournalEntry { From = pair.From, To = pair.To }).ToList(),
        };
        File.WriteAllText(journal, JsonSerializer.Serialize(document, JsonOptions()));
        return new RenameApplyResult(applied.Count, journal, $"Renamed {applied.Count} file{(applied.Count == 1 ? "" : "s")}. Undo is ready.");
    }

    public static RenameApplyResult Undo(string? journalPath = null, CancellationToken cancellationToken = default)
    {
        var journal = journalPath ?? DefaultJournalPath;
        if (!File.Exists(journal))
        {
            throw new FileNotFoundException("There is no rename batch to undo.", journal);
        }

        var document = JsonSerializer.Deserialize<RenameJournal>(File.ReadAllText(journal), JsonOptions())
            ?? throw new InvalidOperationException("The rename journal could not be read.");
        if (document.Entries.Count == 0)
        {
            throw new InvalidOperationException("The last rename batch is empty.");
        }

        var current = document.Entries.Select(entry => Path.GetFullPath(entry.To)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var moves = new List<(string From, string To)>();
        foreach (var entry in document.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(entry.To))
            {
                throw new FileNotFoundException("Undo stopped because a renamed file is missing: " + entry.To, entry.To);
            }

            var original = Path.GetFullPath(entry.From);
            if (File.Exists(original) && !current.Contains(original))
            {
                throw new IOException("Undo stopped because the original name is taken again: " + entry.From);
            }

            moves.Add((entry.To, entry.From));
        }

        var applied = MoveAll(moves, cancellationToken);
        TryDelete(journal);
        return new RenameApplyResult(applied.Count, journal, $"Restored {applied.Count} file{(applied.Count == 1 ? "" : "s")}.");
    }

    public static string BuildName(string path, string originalName, RenameOptions options, int number)
    {
        var stem = Path.GetFileNameWithoutExtension(originalName);
        var extension = Path.GetExtension(originalName);
        var modified = File.GetLastWriteTime(path);
        var created = File.GetCreationTime(path);
        var template = string.IsNullOrWhiteSpace(options.Template) ? "{name}{ext}" : options.Template;
        var name = Expand(template, stem, extension, number, options.NumberPadding, Path.GetFileName(Path.GetDirectoryName(path) ?? ""), modified, created);
        if (!string.IsNullOrEmpty(options.Find))
        {
            name = options.FindIsRegex
                ? RegexReplace(name, options.Find, options.Replace ?? "", options.IgnoreCase)
                : ReplaceLiteral(name, options.Find, options.Replace ?? "", options.IgnoreCase);
        }

        name = options.CaseMode switch
        {
            RenameCaseMode.Lower => name.ToLowerInvariant(),
            RenameCaseMode.Upper => name.ToUpperInvariant(),
            RenameCaseMode.Title => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name.ToLowerInvariant()),
            _ => name,
        };

        if (!string.IsNullOrEmpty(options.Prefix))
        {
            name = options.Prefix + name;
        }

        if (!string.IsNullOrEmpty(options.Suffix))
        {
            if (extension.Length > 0 && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^extension.Length] + options.Suffix + name[^extension.Length..];
            }
            else
            {
                name += options.Suffix;
            }
        }

        ValidateName(name);
        return name;
    }

    private static List<RenameRow> ApplyCollisions(List<RenameRow> rows)
    {
        var sources = rows.ToDictionary(row => row.OriginalPath, row => row, StringComparer.OrdinalIgnoreCase);
        var targets = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Status is RenameStatus.Invalid or RenameStatus.Unchanged)
            {
                continue;
            }

            if (!targets.TryGetValue(rows[i].NewPath, out var list))
            {
                list = [];
                targets[rows[i].NewPath] = list;
            }

            list.Add(i);
        }

        foreach (var (target, indexes) in targets)
        {
            if (indexes.Count > 1)
            {
                foreach (var index in indexes)
                {
                    var row = rows[index];
                    rows[index] = row with { Status = RenameStatus.Collision, Detail = "Another file in this batch uses the same name." };
                }

                continue;
            }

            var only = rows[indexes[0]];
            if (!File.Exists(target) && !Directory.Exists(target))
            {
                continue;
            }

            if (sources.TryGetValue(target, out var occupant))
            {
                var occupantMoves = !string.Equals(occupant.OriginalPath, occupant.NewPath, StringComparison.OrdinalIgnoreCase)
                    && occupant.Status != RenameStatus.Invalid;
                var occupantLeaves = occupantMoves && !string.Equals(occupant.NewPath, target, StringComparison.OrdinalIgnoreCase);
                if (occupantLeaves || string.Equals(occupant.OriginalPath, only.OriginalPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }

            rows[indexes[0]] = only with { Status = RenameStatus.Collision, Detail = "A file already has this name." };
        }

        return rows;
    }

    private static List<(string From, string To)> MoveAll(List<(string From, string To)> moves, CancellationToken cancellationToken)
    {
        var sources = moves.Select(move => Path.GetFullPath(move.From)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var needsTemp = moves.Any(move => sources.Contains(Path.GetFullPath(move.To)));
        if (!needsTemp)
        {
            foreach (var move in moves)
            {
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(move.From, move.To);
            }

            return moves;
        }

        var temps = new List<(string From, string Temp, string To)>();
        foreach (var move in moves)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = Path.GetDirectoryName(move.From) ?? "";
            var temp = Path.Combine(directory, ".atlas-rename-" + Guid.NewGuid().ToString("N") + Path.GetExtension(move.From));
            File.Move(move.From, temp);
            temps.Add((move.From, temp, move.To));
        }

        try
        {
            foreach (var move in temps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(move.Temp, move.To);
            }
        }
        catch
        {
            foreach (var move in temps)
            {
                if (File.Exists(move.Temp) && !File.Exists(move.From))
                {
                    TryMove(move.Temp, move.From);
                }
            }

            throw;
        }

        return moves;
    }

    private static string Expand(string template, string name, string extension, int number, int padding, string parent, DateTime modified, DateTime created)
    {
        var formattedNumber = padding > 1 ? number.ToString("D" + padding, CultureInfo.InvariantCulture) : number.ToString(CultureInfo.InvariantCulture);
        var builder = new System.Text.StringBuilder(template.Length + 16);
        for (var i = 0; i < template.Length; i++)
        {
            if (template[i] != '{')
            {
                builder.Append(template[i]);
                continue;
            }

            var end = template.IndexOf('}', i + 1);
            if (end < 0)
            {
                builder.Append(template[i]);
                continue;
            }

            var token = template[(i + 1)..end];
            builder.Append(Token(token, name, extension, formattedNumber, parent, modified, created));
            i = end;
        }

        return builder.ToString();
    }

    private static string Token(string token, string name, string extension, string number, string parent, DateTime modified, DateTime created)
    {
        var colon = token.IndexOf(':');
        var key = colon >= 0 ? token[..colon] : token;
        var format = colon >= 0 ? token[(colon + 1)..] : "";
        return key.ToLowerInvariant() switch
        {
            "name" => name,
            "ext" => extension,
            "n" => number,
            "parent" => parent,
            "date" => modified.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "created" => created.ToString(string.IsNullOrEmpty(format) ? "yyyy-MM-dd" : format, CultureInfo.InvariantCulture),
            "modified" => modified.ToString(string.IsNullOrEmpty(format) ? "yyyy-MM-dd" : format, CultureInfo.InvariantCulture),
            "yyyy" => modified.ToString("yyyy", CultureInfo.InvariantCulture),
            "mm" when token == "MM" => modified.ToString("MM", CultureInfo.InvariantCulture),
            "mm" => modified.ToString("mm", CultureInfo.InvariantCulture),
            "dd" => modified.ToString("dd", CultureInfo.InvariantCulture),
            "hh" => modified.ToString("HH", CultureInfo.InvariantCulture),
            "ss" => modified.ToString("ss", CultureInfo.InvariantCulture),
            _ => "{" + token + "}",
        };
    }

    private static string ReplaceLiteral(string value, string find, string replace, bool ignoreCase)
    {
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var builder = new System.Text.StringBuilder();
        var index = 0;
        while (index < value.Length)
        {
            var found = value.IndexOf(find, index, comparison);
            if (found < 0)
            {
                builder.Append(value[index..]);
                break;
            }

            builder.Append(value[index..found]);
            builder.Append(replace);
            index = found + find.Length;
        }

        return builder.ToString();
    }

    private static string RegexReplace(string value, string pattern, string replace, bool ignoreCase)
    {
        var options = RegexOptions.CultureInvariant;
        if (ignoreCase)
        {
            options |= RegexOptions.IgnoreCase;
        }

        var regex = new Regex(pattern, options, TimeSpan.FromSeconds(2));
        return regex.Replace(value, replace);
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
        {
            throw new ArgumentException("The new name is empty.");
        }

        if (name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0 || name.Any(char.IsControl))
        {
            throw new ArgumentException("The new name contains a character Windows rejects.");
        }

        if (name.EndsWith(' ') || name.EndsWith('.'))
        {
            throw new ArgumentException("Windows rejects names that end with a space or a dot.");
        }

        var stem = Path.GetFileNameWithoutExtension(name);
        if (Reserved.Contains(stem))
        {
            throw new ArgumentException(stem + " is a reserved Windows device name.");
        }
    }

    private static JsonSerializerOptions JsonOptions() => new() { WriteIndented = true };

    private static void TryMove(string from, string to)
    {
        try
        {
            File.Move(from, to);
        }
        catch (IOException)
        {
            // Best-effort rollback.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // The journal can be removed on the next successful undo.
        }
    }
}
