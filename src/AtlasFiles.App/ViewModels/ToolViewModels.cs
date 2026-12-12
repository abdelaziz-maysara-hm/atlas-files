using System.Collections.ObjectModel;
using System.Globalization;
using AtlasFiles.Core;
using AtlasFiles.Core.Archives;
using AtlasFiles.Core.Checksums;
using AtlasFiles.Core.Compare;
using AtlasFiles.Core.ContentSearch;
using AtlasFiles.Core.Copy;
using AtlasFiles.Core.DiskUsage;
using AtlasFiles.Core.Duplicates;
using AtlasFiles.Core.EmptyFolders;
using AtlasFiles.Core.Locks;
using AtlasFiles.Core.Magic;
using AtlasFiles.Core.Rename;
using AtlasFiles.Core.Search;
using AtlasFiles.Core.SplitJoin;
using AtlasFiles.Core.Sync;
using AtlasFiles.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AtlasFiles.ViewModels;

public partial class ArchiveToolViewModel : ToolViewModel
{
    public ArchiveToolViewModel(IUserDialogs dialogs) : base(dialogs, "Archive Manager", "Create ZIP, TAR, GZIP, and BZIP2 archives. Browse and extract those plus 7Z and RAR. RAR is never created, and 7-Zip is never linked. Path traversal (Zip Slip) is blocked before anything is written.")
    {
    }

    public ObservableCollection<string> Formats { get; } = ["ZIP", "TAR", "GZIP", "BZIP2"];
    public ObservableCollection<ArchiveEntryInfo> Entries { get; } = [];
    [ObservableProperty] private string format = "ZIP";
    [ObservableProperty] private string source = "";
    [ObservableProperty] private string outputFolder = "";
    [ObservableProperty] private string extractFolder = "";

    [RelayCommand] private void BrowseFile() => Set(Dialogs.PickFile("Choose a file or archive", "All files|*.*"));
    [RelayCommand] private void BrowseFolder() => Set(Dialogs.PickFolder("Choose a folder to archive"));
    [RelayCommand] private void BrowseOutput() => OutputFolder = Dialogs.PickFolder("Choose where to create the archive") ?? OutputFolder;
    [RelayCommand] private void BrowseExtract() => ExtractFolder = Dialogs.PickFolder("Choose the extract folder") ?? ExtractFolder;
    [RelayCommand] private void Drop(string[]? paths) => Set(First(paths));

    [RelayCommand]
    private async Task ListAsync()
    {
        if (!File.Exists(Source))
        {
            Fail("Choose an archive file to browse.");
            return;
        }

        var listing = await RunAsync<ArchiveListing>((token, _) => ArchiveEngine.List(Source, token));
        if (listing is null)
        {
            return;
        }

        Entries.Clear();
        foreach (var entry in listing.Entries)
        {
            Entries.Add(entry);
        }

        Status = listing.Format + " · " + listing.Entries.Count.ToString("N0", CultureInfo.InvariantCulture) + " entries.";
        Remember(Source);
    }

    [RelayCommand]
    private async Task CreateAsync()
    {
        if (!File.Exists(Source) && !Directory.Exists(Source))
        {
            Fail("Choose a file or folder to archive.");
            return;
        }

        var folder = string.IsNullOrWhiteSpace(OutputFolder) ? Path.GetDirectoryName(Path.GetFullPath(Source)) ?? Source : OutputFolder;
        var output = Path.Combine(folder, ArchiveEngine.SuggestOutputName(Source, Parsed()));
        var result = await RunAsync<ArchiveCreateResult>((token, progress) => ArchiveEngine.Create(Source, output, Parsed(), progress, token));
        if (result is null)
        {
            return;
        }

        Remember(result.OutputPath);
    }

    [RelayCommand]
    private async Task ExtractAsync()
    {
        if (!File.Exists(Source))
        {
            Fail("Choose an archive to extract.");
            return;
        }

        var folder = string.IsNullOrWhiteSpace(ExtractFolder)
            ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(Source)) ?? Source, Path.GetFileNameWithoutExtension(Source))
            : ExtractFolder;
        var result = await RunAsync<ArchiveExtractResult>((token, progress) => ArchiveEngine.Extract(Source, folder, progress, token));
        if (result is null)
        {
            return;
        }

        Remember(result.OutputDirectory);
        if (result.Warnings.Count > 0)
        {
            Status += " " + string.Join(" ", result.Warnings);
        }
    }

    private void Set(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            Source = path;
        }
    }

    private ArchiveCreateFormat Parsed() => Format switch
    {
        "TAR" => ArchiveCreateFormat.Tar,
        "GZIP" => ArchiveCreateFormat.GZip,
        "BZIP2" => ArchiveCreateFormat.BZip2,
        _ => ArchiveCreateFormat.Zip,
    };
}

public sealed class DiskRow
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public required string SizeText { get; init; }
    public required string CountText { get; init; }
    public required string Kind { get; init; }
    public double Percent { get; init; }
    public bool IsFile { get; init; }
}

public partial class DiskToolViewModel : ToolViewModel
{
    private DiskUsageNode? _current;
    private readonly Stack<DiskUsageNode> _back = new();

    public DiskToolViewModel(IUserDialogs dialogs) : base(dialogs, "Disk Usage Analyzer", "Parallel folder walk with sizes, share of the parent, file counts, the largest files, and drill-down. Reparse points are skipped.")
    {
    }

    public ObservableCollection<DiskRow> Rows { get; } = [];
    public ObservableCollection<LargestFile> Largest { get; } = [];
    [ObservableProperty] private string root = "";
    [ObservableProperty] private string breadcrumb = "";

    [RelayCommand] private void Browse() => Root = Dialogs.PickFolder("Choose a folder to measure") ?? Root;
    [RelayCommand] private void Drop(string[]? paths) => Root = Directory.Exists(First(paths)) ? First(paths)! : Root;

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (!Directory.Exists(Root))
        {
            Fail("Choose a folder to scan.");
            return;
        }

        var report = await RunAsync<DiskUsageReport>((token, progress) => DiskUsageEngine.Analyze(Root, progress, token));
        if (report is null)
        {
            return;
        }

        _back.Clear();
        _current = report.Root;
        Show(report.Root);
        Largest.Clear();
        foreach (var file in report.LargestFiles)
        {
            Largest.Add(file);
        }

        Remember(Root);
        if (report.InaccessibleDirectories > 0)
        {
            Status += $" {report.InaccessibleDirectories} folders could not be read.";
        }
    }

    [RelayCommand]
    private void OpenRow(DiskRow? row)
    {
        if (row is null || _current is null)
        {
            return;
        }

        if (row.IsFile)
        {
            Dialogs.Reveal(row.FullPath);
            return;
        }

        var next = _current.Children.FirstOrDefault(child => string.Equals(child.FullPath, row.FullPath, StringComparison.OrdinalIgnoreCase));
        if (next is null)
        {
            return;
        }

        _back.Push(_current);
        _current = next;
        Show(next);
    }

    [RelayCommand]
    private void Back()
    {
        if (_back.Count == 0)
        {
            return;
        }

        _current = _back.Pop();
        Show(_current);
    }

    [RelayCommand]
    private void RevealCurrent()
    {
        if (_current is not null)
        {
            Dialogs.Reveal(_current.FullPath);
        }
    }

    [RelayCommand]
    private void RevealLargest(LargestFile? file)
    {
        if (file is not null)
        {
            Dialogs.Reveal(file.FullPath);
        }
    }

    private void Show(DiskUsageNode node)
    {
        Rows.Clear();
        foreach (var child in node.Children)
        {
            Rows.Add(new DiskRow
            {
                Name = child.Name,
                FullPath = child.FullPath,
                SizeText = ByteSize.Format(child.SizeBytes),
                CountText = child.IsFile ? "" : child.FileCount.ToString("N0", CultureInfo.InvariantCulture),
                Kind = child.IsFile ? "File" : "Folder",
                Percent = child.Percent,
                IsFile = child.IsFile,
            });
        }

        var trail = _back.Reverse().Select(item => item.Name).Append(node.Name);
        Breadcrumb = string.Join("  /  ", trail);
    }
}

public partial class NameSearchToolViewModel : ToolViewModel
{
    private readonly FileNameSearchEngine _engine = new();

    public NameSearchToolViewModel(IUserDialogs dialogs) : base(dialogs, "Instant File Name Search", "Wildcard or regular-expression name search. On an elevated NTFS volume this reads the USN journal. Otherwise it says so and uses a fast parallel directory walk.")
    {
    }

    public ObservableCollection<FileNameHit> Hits { get; } = [];
    [ObservableProperty] private string root = "";
    [ObservableProperty] private string pattern = "";
    [ObservableProperty] private bool useRegex;
    [ObservableProperty] private bool matchPath;
    [ObservableProperty] private string mode = "Mode appears when the search runs.";
    [ObservableProperty] private string modeDetail = "Elevated NTFS uses the USN journal. A standard user, or any non-NTFS volume, uses parallel directory enumeration. The active mode is shown here.";

    [RelayCommand] private void Browse() => Root = Dialogs.PickFolder("Folder to search") ?? Root;
    [RelayCommand] private void Drop(string[]? paths) => Root = Directory.Exists(First(paths)) ? First(paths)! : Root;
    [RelayCommand] private void Reveal(FileNameHit? hit) { if (hit is not null) Dialogs.Reveal(hit.FullPath); }

    [RelayCommand]
    private async Task SearchAsync()
    {
        if (!Directory.Exists(Root))
        {
            Fail("Choose a folder to search.");
            return;
        }

        var request = new FileNameSearchRequest { Root = Root, Pattern = Pattern, UseRegex = UseRegex, MatchFullPath = MatchPath };
        var result = await RunAsync<FileNameSearchResult>((token, progress) => _engine.Search(request, progress, token));
        if (result is null)
        {
            return;
        }

        Hits.Clear();
        foreach (var hit in result.Hits)
        {
            Hits.Add(hit);
        }

        Mode = result.Mode;
        ModeDetail = result.ModeDetail + (result.Truncated ? " Results are capped." : "");
        Remember(Root);
    }
}

public partial class ContentSearchToolViewModel : ToolViewModel
{
    public ContentSearchToolViewModel(IUserDialogs dialogs) : base(dialogs, "Search Inside Files", "Multi-threaded text and regex search with line numbers, highlighted snippets, extension filters, automatic binary skipping, and a max file size.")
    {
    }

    public ObservableCollection<ContentHit> Hits { get; } = [];
    [ObservableProperty] private string root = "";
    [ObservableProperty] private string query = "";
    [ObservableProperty] private string extensions = "";
    [ObservableProperty] private string maxMegabytes = "32";
    [ObservableProperty] private bool useRegex;

    [RelayCommand] private void Browse() => Root = Dialogs.PickFolder("Folder to search inside") ?? Root;
    [RelayCommand] private void Drop(string[]? paths) => Root = Directory.Exists(First(paths)) ? First(paths)! : Root;
    [RelayCommand] private void Reveal(ContentHit? hit) { if (hit is not null) Dialogs.Reveal(hit.Path); }

    [RelayCommand]
    private async Task SearchAsync()
    {
        if (!Directory.Exists(Root))
        {
            Fail("Choose a folder.");
            return;
        }

        if (!double.TryParse(MaxMegabytes, NumberStyles.Float, CultureInfo.InvariantCulture, out var megabytes) || megabytes <= 0)
        {
            Fail("Max file size must be a positive number of megabytes.");
            return;
        }

        var request = new ContentSearchRequest
        {
            Root = Root,
            Query = Query,
            UseRegex = UseRegex,
            Extensions = Extensions,
            MaxFileBytes = (long)(megabytes * 1024d * 1024d),
        };
        var result = await RunAsync<ContentSearchResult>((token, progress) => ContentSearchEngine.Search(request, progress, token));
        if (result is null)
        {
            return;
        }

        Hits.Clear();
        foreach (var hit in result.Hits)
        {
            Hits.Add(hit);
        }

        Status = $"Found {result.Hits.Count:N0} matches. Scanned {result.FilesScanned:N0}, skipped {result.BinarySkipped:N0} binary and {result.TooLargeSkipped:N0} over the size cap.";
        Remember(Root);
    }
}

public partial class RenameToolViewModel : ToolViewModel
{
    private readonly List<string> _files = [];
    private RenamePlan? _plan;

    public RenameToolViewModel(IUserDialogs dialogs) : base(dialogs, "Batch Rename", "Preview every new name before anything is renamed. Collisions block the batch. Undo restores the last batch, including swaps.")
    {
    }

    public ObservableCollection<RenameRow> Rows { get; } = [];
    public ObservableCollection<string> Cases { get; } = ["Unchanged", "lower", "UPPER", "Title Case"];
    [ObservableProperty] private string template = "{name}{ext}";
    [ObservableProperty] private string find = "";
    [ObservableProperty] private string replace = "";
    [ObservableProperty] private string prefix = "";
    [ObservableProperty] private string suffix = "";
    [ObservableProperty] private string caseMode = "Unchanged";
    [ObservableProperty] private string numberStart = "1";
    [ObservableProperty] private string numberPad = "3";
    [ObservableProperty] private bool findIsRegex;
    [ObservableProperty] private bool numbering;

    [RelayCommand]
    private void AddFiles()
    {
        var file = Dialogs.PickFile("Add a file", "All files|*.*");
        if (file is not null)
        {
            Add([file]);
        }
    }

    [RelayCommand]
    private void AddFolder()
    {
        var folder = Dialogs.PickFolder("Add every file in a folder");
        if (folder is null)
        {
            return;
        }

        Add(FileTree.EnumerateFiles(folder, CancellationToken.None));
    }

    [RelayCommand] private void Drop(string[]? paths) => Add(Expand(paths));

    [RelayCommand]
    private void Preview()
    {
        _plan = BatchRenameEngine.Preview(_files, Options());
        Rows.Clear();
        foreach (var row in _plan.Rows)
        {
            Rows.Add(row);
        }

        Status = _plan.HasBlockingIssues
            ? "Preview blocked: resolve collisions and invalid names before applying."
            : $"Preview ready. {_plan.ChangeCount} file(s) will be renamed.";
        StatusIsError = _plan.HasBlockingIssues;
    }

    [RelayCommand]
    private async Task ApplyAsync()
    {
        if (_plan is null)
        {
            Preview();
        }

        if (_plan is null || _plan.HasBlockingIssues)
        {
            Fail("The preview still has collisions or invalid names.");
            return;
        }

        var plan = _plan;
        var result = await RunAsync<RenameApplyResult>((token, _) => BatchRenameEngine.Apply(plan, cancellationToken: token));
        if (result is null)
        {
            return;
        }

        Status = result.Message;
        _files.Clear();
        foreach (var row in plan.Rows.Where(row => row.Status == RenameStatus.Ok))
        {
            _files.Add(row.NewPath);
        }

        foreach (var row in plan.Rows.Where(row => row.Status != RenameStatus.Ok))
        {
            _files.Add(row.OriginalPath);
        }

        _plan = null;
        Preview();
        if (plan.Rows.Count > 0)
        {
            Remember(plan.Rows[0].OriginalPath);
        }
    }

    [RelayCommand]
    private async Task UndoAsync()
    {
        var result = await RunAsync<RenameApplyResult>((token, _) => BatchRenameEngine.Undo(cancellationToken: token));
        if (result is not null)
        {
            Status = result.Message;
        }
    }

    private void Add(IEnumerable<string>? paths)
    {
        if (paths is null)
        {
            return;
        }

        foreach (var path in paths.Where(File.Exists))
        {
            var full = Path.GetFullPath(path);
            if (_files.Any(existing => string.Equals(existing, full, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            _files.Add(full);
        }

        Preview();
    }

    private static IEnumerable<string> Expand(string[]? paths)
    {
        if (paths is null)
        {
            yield break;
        }

        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                foreach (var file in FileTree.EnumerateFiles(path, CancellationToken.None))
                {
                    yield return file;
                }
            }
            else if (File.Exists(path))
            {
                yield return path;
            }
        }
    }

    private RenameOptions Options()
    {
        var template = string.IsNullOrWhiteSpace(Template) ? "{name}{ext}" : Template;
        if (Numbering && !template.Contains("{n}", StringComparison.OrdinalIgnoreCase))
        {
            template = template.Contains("{ext}", StringComparison.Ordinal)
                ? template.Replace("{ext}", "_{n}{ext}", StringComparison.Ordinal)
                : template + "_{n}";
        }

        _ = int.TryParse(NumberStart, out var start);
        _ = int.TryParse(NumberPad, out var pad);
        return new RenameOptions
        {
            Template = template,
            Find = Find,
            Replace = Replace,
            FindIsRegex = FindIsRegex,
            Prefix = Prefix,
            Suffix = Suffix,
            CaseMode = CaseMode switch
            {
                "lower" => RenameCaseMode.Lower,
                "UPPER" => RenameCaseMode.Upper,
                "Title Case" => RenameCaseMode.Title,
                _ => RenameCaseMode.Unchanged,
            },
            NumberStart = start == 0 ? 1 : start,
            NumberPadding = pad <= 0 ? 1 : pad,
        };
    }
}

public partial class DuplicateRow : ObservableObject
{
    public DuplicateRow(bool suggested) => IsChecked = suggested;
    [ObservableProperty] private bool isChecked;
    public required string Path { get; init; }
    public required string Name { get; init; }
    public required string SizeText { get; init; }
    public required string Role { get; init; }
    public required string Hash { get; init; }
}

public partial class DuplicateToolViewModel : ToolViewModel
{
    public DuplicateToolViewModel(IUserDialogs dialogs) : base(dialogs, "Duplicate Files Finder", "Groups by exact size, then a header and tail hash, then a full SHA-256. Keep the oldest, newest, or shortest path. Only ticked files are removed, and only after you confirm.")
    {
    }

    public ObservableCollection<DuplicateRow> Rows { get; } = [];
    public ObservableCollection<string> Policies { get; } = ["Keep oldest", "Keep newest", "Keep shortest path"];
    [ObservableProperty] private string root = "";
    [ObservableProperty] private string minimumBytes = "1";
    [ObservableProperty] private string policy = "Keep oldest";

    [RelayCommand] private void Browse() => Root = Dialogs.PickFolder("Folder to scan for duplicates") ?? Root;
    [RelayCommand] private void Drop(string[]? paths) => Root = Directory.Exists(First(paths)) ? First(paths)! : Root;
    [RelayCommand] private void Reveal(DuplicateRow? row) { if (row is not null) Dialogs.Reveal(row.Path); }

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (!Directory.Exists(Root))
        {
            Fail("Choose a folder.");
            return;
        }

        if (!long.TryParse(MinimumBytes, out var minimum) || minimum < 0)
        {
            Fail("Minimum size must be a number of bytes. Use 0 to include empty files.");
            return;
        }

        var request = new DuplicateRequest
        {
            Root = Root,
            MinimumBytes = minimum,
            Keep = Policy switch
            {
                "Keep newest" => KeepPolicy.Newest,
                "Keep shortest path" => KeepPolicy.ShortestPath,
                _ => KeepPolicy.Oldest,
            },
        };
        var report = await RunAsync<DuplicateReport>((token, progress) => DuplicateFinder.Find(request, progress, token));
        if (report is null)
        {
            return;
        }

        Rows.Clear();
        foreach (var group in report.Groups)
        {
            foreach (var file in group.Files)
            {
                Rows.Add(new DuplicateRow(file.SuggestedDelete)
                {
                    Path = file.Path,
                    Name = Path.GetFileName(file.Path),
                    SizeText = ByteSize.Format(file.Size),
                    Role = file.SuggestedDelete ? "Duplicate" : "Keep",
                    Hash = group.Sha256[..12],
                });
            }
        }

        Remember(Root);
    }

    [RelayCommand] private Task RecycleAsync() => RemoveAsync(recycle: true);
    [RelayCommand] private Task DeleteAsync() => RemoveAsync(recycle: false);

    private async Task RemoveAsync(bool recycle)
    {
        var picked = Rows.Where(row => row.IsChecked).Select(row => row.Path).ToList();
        if (picked.Count == 0)
        {
            Fail("Tick the files to remove. Keepers are unticked by default.");
            return;
        }

        var verb = recycle ? "Move" : "Permanently delete";
        if (!Dialogs.Confirm(recycle ? "Recycle Bin" : "Delete files", $"{verb} {picked.Count} ticked file(s)?"))
        {
            return;
        }

        var result = await RunAsync<DeleteResult>((token, _) => DuplicateFinder.Delete(picked, recycle, token));
        if (result is null)
        {
            return;
        }

        Status = $"Removed {result.Deleted}. {result.Errors.Count} error(s).";
        StatusIsError = result.Errors.Count > 0;
        if (result.Errors.Count > 0)
        {
            Status += " " + result.Errors[0];
        }

        foreach (var path in picked.Where(path => !File.Exists(path)))
        {
            var row = Rows.FirstOrDefault(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
            if (row is not null)
            {
                Rows.Remove(row);
            }
        }
    }
}
