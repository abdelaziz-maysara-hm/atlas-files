using System.Collections.ObjectModel;
using System.Globalization;
using AtlasFiles.Core;
using AtlasFiles.Core.Checksums;
using AtlasFiles.Core.Compare;
using AtlasFiles.Core.Copy;
using AtlasFiles.Core.EmptyFolders;
using AtlasFiles.Core.Locks;
using AtlasFiles.Core.Magic;
using AtlasFiles.Core.SplitJoin;
using AtlasFiles.Core.Sync;
using AtlasFiles.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AtlasFiles.ViewModels;

public partial class SplitJoinToolViewModel : ToolViewModel
{
    public SplitJoinToolViewModel(IUserDialogs dialogs) : base(dialogs, "Split & Join Files", "Split a large file into fixed-size parts with a JSON manifest of order and SHA-256 hashes. Join checks every part and the final file before it is kept.")
    {
    }

    public ObservableCollection<string> Presets { get; } = ["25 MB", "100 MB", "Custom"];
    [ObservableProperty] private string source = "";
    [ObservableProperty] private string outputFolder = "";
    [ObservableProperty] private string preset = "25 MB";
    [ObservableProperty] private string customMegabytes = "50";
    [ObservableProperty] private string manifest = "";
    [ObservableProperty] private string joinOutput = "";

    [RelayCommand] private void BrowseFile() => Source = Dialogs.PickFile("File to split", "All files|*.*") ?? Source;
    [RelayCommand] private void BrowseOutput() => OutputFolder = Dialogs.PickFolder("Folder for the parts") ?? OutputFolder;
    [RelayCommand] private void BrowseManifest() => Manifest = Dialogs.PickFile("Split manifest", "Atlas split manifest|*.atlas-split.json|JSON|*.json") ?? Manifest;
    [RelayCommand] private void Drop(string[]? paths)
    {
        var path = First(paths);
        if (path is null) return;
        if (path.EndsWith(".atlas-split.json", StringComparison.OrdinalIgnoreCase)) Manifest = path;
        else if (File.Exists(path)) Source = path;
    }

    [RelayCommand]
    private async Task SplitAsync()
    {
        if (!File.Exists(Source))
        {
            Fail("Choose a file to split.");
            return;
        }

        var partSize = Preset switch
        {
            "100 MB" => SplitJoinEngine.Preset100Mb,
            "Custom" => CustomBytes(),
            _ => SplitJoinEngine.Preset25Mb,
        };
        if (partSize <= 0)
        {
            Fail("Custom part size must be a positive number of megabytes.");
            return;
        }

        var folder = string.IsNullOrWhiteSpace(OutputFolder) ? Path.GetDirectoryName(Path.GetFullPath(Source))! : OutputFolder;
        var result = await RunAsync<SplitResult>((token, progress) => SplitJoinEngine.Split(Source, folder, partSize, progress, token));
        if (result is null)
        {
            return;
        }

        Manifest = result.ManifestPath;
        Remember(result.Directory);
    }

    [RelayCommand]
    private async Task JoinAsync()
    {
        if (!File.Exists(Manifest))
        {
            Fail("Choose an .atlas-split.json manifest.");
            return;
        }

        var output = string.IsNullOrWhiteSpace(JoinOutput) ? null : JoinOutput;
        var result = await RunAsync<JoinResult>((token, progress) => SplitJoinEngine.Join(Manifest, output, progress, token));
        if (result is null)
        {
            return;
        }

        Remember(result.OutputPath);
    }

    private long CustomBytes() =>
        double.TryParse(CustomMegabytes, NumberStyles.Float, CultureInfo.InvariantCulture, out var megabytes) && megabytes > 0
            ? (long)Math.Round(megabytes * 1024d * 1024d)
            : 0;
}

public partial class ChecksumToolViewModel : ToolViewModel
{
    public ChecksumToolViewModel(IUserDialogs dialogs) : base(dialogs, "Folder Checksum Manifest", "Write SHA256SUMS.txt for a folder, then verify it. Rows are marked OK, Modified, Missing, or Extra.")
    {
    }

    public ObservableCollection<ChecksumRow> Rows { get; } = [];
    [ObservableProperty] private string root = "";

    [RelayCommand] private void Browse() => Root = Dialogs.PickFolder("Folder for the checksum manifest") ?? Root;
    [RelayCommand] private void Drop(string[]? paths) => Root = Directory.Exists(First(paths)) ? First(paths)! : Root;

    [RelayCommand]
    private async Task GenerateAsync()
    {
        if (!Directory.Exists(Root))
        {
            Fail("Choose a folder.");
            return;
        }

        var result = await RunAsync<ChecksumGenerateResult>((token, progress) => FolderChecksumEngine.Generate(Root, progress: progress, cancellationToken: token));
        if (result is null)
        {
            return;
        }

        Remember(Root);
        await VerifyAsync();
    }

    [RelayCommand]
    private async Task VerifyAsync()
    {
        if (!Directory.Exists(Root))
        {
            Fail("Choose a folder.");
            return;
        }

        var result = await RunAsync<ChecksumVerifyResult>((token, progress) => FolderChecksumEngine.Verify(Root, progress: progress, cancellationToken: token));
        if (result is null)
        {
            return;
        }

        Rows.Clear();
        foreach (var row in result.Rows)
        {
            Rows.Add(row);
        }

        Status = $"OK {result.Ok} · Modified {result.Modified} · Missing {result.Missing} · Extra {result.Extra}";
        StatusIsError = result.Modified + result.Missing + result.Extra > 0;
        Remember(Root);
    }
}

public partial class SyncToolViewModel : ToolViewModel
{
    private SyncPlan? _plan;

    public SyncToolViewModel(IUserDialogs dialogs) : base(dialogs, "Folder Sync (One-Shot)", "Preview Source → Destination, then run it once. Mirror, Update-Newer, or Copy-Missing. Optional SHA-256 check after each copy.")
    {
    }

    public ObservableCollection<string> Modes { get; } = ["Mirror", "Update-Newer", "Copy-Missing"];
    public ObservableCollection<SyncItem> Rows { get; } = [];
    [ObservableProperty] private string source = "";
    [ObservableProperty] private string destination = "";
    [ObservableProperty] private string mode = "Mirror";
    [ObservableProperty] private bool verifyHash = true;

    partial void OnSourceChanged(string value) => Invalidate();
    partial void OnDestinationChanged(string value) => Invalidate();
    partial void OnModeChanged(string value) => Invalidate();

    [RelayCommand] private void BrowseSource() => Source = Dialogs.PickFolder("Source folder") ?? Source;
    [RelayCommand] private void BrowseDestination() => Destination = Dialogs.PickFolder("Destination folder") ?? Destination;
    [RelayCommand] private void Drop(string[]? paths)
    {
        var path = paths is { Length: > 0 } ? paths[0] : null;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(Source))
        {
            Source = path;
        }
        else
        {
            Destination = path;
        }
    }

    [RelayCommand]
    private async Task PreviewAsync()
    {
        if (!Directory.Exists(Source))
        {
            Fail("Choose a source folder.");
            return;
        }

        var request = new SyncRequest { Source = Source, Destination = Destination, Mode = Parsed() };
        var plan = await RunAsync<SyncPlan>((token, _) => FolderSyncEngine.Plan(request, token));
        if (plan is null)
        {
            return;
        }

        _plan = plan;
        Rows.Clear();
        foreach (var item in plan.Items.Where(item => item.Operation != SyncOperation.Skip))
        {
            Rows.Add(item);
        }

        Status = $"Dry run: copy {plan.CopyCount}, remove {plan.DeleteCount}. Nothing has been changed yet.";
        StatusIsError = false;
    }

    [RelayCommand]
    private async Task ExecuteAsync()
    {
        if (_plan is null)
        {
            await PreviewAsync();
        }

        if (_plan is null)
        {
            return;
        }

        var warning = _plan.Mode == SyncMode.Mirror
            ? $"Mirror will copy {_plan.CopyCount} file(s) and remove {_plan.DeleteCount} destination item(s). Continue?"
            : $"Copy {_plan.CopyCount} file(s) to the destination?";
        if (!Dialogs.Confirm("Sync folders", warning))
        {
            return;
        }

        var plan = _plan;
        var verify = VerifyHash;
        var result = await RunAsync<SyncResult>((token, progress) => FolderSyncEngine.Execute(plan, verify, progress, token));
        if (result is null)
        {
            return;
        }

        Status = $"Copied {result.Copied}, removed {result.Deleted}, verified {result.Verified}.";
        if (result.Mismatches.Count > 0)
        {
            Status += " SHA-256 mismatch: " + result.Mismatches[0];
            StatusIsError = true;
        }

        Remember(plan.Destination);
        _plan = null;
    }

    private void Invalidate() => _plan = null;

    private SyncMode Parsed() => Mode switch
    {
        "Update-Newer" => SyncMode.UpdateNewer,
        "Copy-Missing" => SyncMode.CopyMissing,
        _ => SyncMode.Mirror,
    };
}

public partial class EmptyRow : ObservableObject
{
    [ObservableProperty] private bool isChecked = true;
    public required string Path { get; init; }
    public string Name => System.IO.Path.GetFileName(Path.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
}

public partial class EmptyToolViewModel : ToolViewModel
{
    public EmptyToolViewModel(IUserDialogs dialogs) : base(dialogs, "Empty Folders Finder", "Finds folders with no files anywhere inside, including nested empty trees. Only checked folders are deleted.")
    {
    }

    public ObservableCollection<EmptyRow> Rows { get; } = [];
    [ObservableProperty] private string root = "";

    [RelayCommand] private void Browse() => Root = Dialogs.PickFolder("Folder to scan for empty directories") ?? Root;
    [RelayCommand] private void Drop(string[]? paths) => Root = Directory.Exists(First(paths)) ? First(paths)! : Root;
    [RelayCommand] private void SelectAll() { foreach (var row in Rows) row.IsChecked = true; }
    [RelayCommand] private void SelectNone() { foreach (var row in Rows) row.IsChecked = false; }

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (!Directory.Exists(Root))
        {
            Fail("Choose a folder.");
            return;
        }

        var found = await RunAsync<EmptyList>((token, _) => new EmptyList(EmptyFolderFinder.Find(Root, token)));
        if (found is null)
        {
            return;
        }

        Rows.Clear();
        foreach (var path in found.Paths)
        {
            Rows.Add(new EmptyRow { Path = path });
        }

        Status = $"Found {Rows.Count:N0} empty folders.";
        Remember(Root);
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        var picked = Rows.Where(row => row.IsChecked).Select(row => row.Path).ToList();
        if (picked.Count == 0)
        {
            Fail("Tick the empty folders to delete.");
            return;
        }

        if (!Dialogs.Confirm("Delete empty folders", $"Delete {picked.Count} checked empty folder(s)? Folders that still contain something are left alone."))
        {
            return;
        }

        var count = await RunAsync<CountBox>((token, _) => new CountBox(EmptyFolderFinder.Delete(picked, token)));
        if (count is null)
        {
            return;
        }

        Status = $"Deleted {count.Value} folder(s).";
        Rows.Clear();
        foreach (var path in picked.Where(Directory.Exists))
        {
            Rows.Add(new EmptyRow { Path = path, IsChecked = true });
        }
    }

    private sealed record EmptyList(IReadOnlyList<string> Paths);
    private sealed record CountBox(int Value);
}

public partial class LockToolViewModel : ToolViewModel
{
    public LockToolViewModel(IUserDialogs dialogs) : base(dialogs, "Who Has This File Open", "Read-only Restart Manager inspection. It names the locking processes and PIDs. It never closes or kills them.")
    {
    }

    public ObservableCollection<LockingProcess> Processes { get; } = [];
    [ObservableProperty] private string path = "";

    [RelayCommand] private void Browse() => Path = Dialogs.PickFile("File to inspect", "All files|*.*") ?? Path;
    [RelayCommand] private void Drop(string[]? paths) { var path = First(paths); if (path is not null) Path = path; }

    [RelayCommand]
    private async Task InspectAsync()
    {
        if (!File.Exists(Path) && !Directory.Exists(Path))
        {
            Fail("Choose a file or folder.");
            return;
        }

        var result = await RunAsync<LockInspection>((_, _) => LockInspector.Inspect(Path));
        if (result is null)
        {
            return;
        }

        Processes.Clear();
        foreach (var process in result.Processes)
        {
            Processes.Add(process);
        }

        Status = result.Message;
        StatusIsError = !result.Supported && OperatingSystem.IsWindows();
        Remember(Path);
    }
}

public partial class CopyToolViewModel : ToolViewModel
{
    public CopyToolViewModel(IUserDialogs dialogs) : base(dialogs, "Verified Copy", "Copies files or folders with live speed and progress, then compares SHA-256 of the source and the destination. A mismatch is flagged and left in place for you to see.")
    {
    }

    public ObservableCollection<CopyMismatch> Mismatches { get; } = [];
    [ObservableProperty] private string source = "";
    [ObservableProperty] private string destination = "";

    [RelayCommand] private void BrowseSourceFile() => Source = Dialogs.PickFile("File to copy", "All files|*.*") ?? Source;
    [RelayCommand] private void BrowseSourceFolder() => Source = Dialogs.PickFolder("Folder to copy") ?? Source;
    [RelayCommand] private void BrowseDestination() => Destination = Dialogs.PickFolder("Destination folder") ?? Destination;
    [RelayCommand] private void Drop(string[]? paths) { var path = First(paths); if (path is not null) Source = path; }

    [RelayCommand]
    private async Task CopyAsync()
    {
        if (string.IsNullOrWhiteSpace(Source) || string.IsNullOrWhiteSpace(Destination))
        {
            Fail("Choose a source and a destination folder.");
            return;
        }

        var result = await RunAsync<CopyResult>((token, progress) => VerifiedCopyEngine.Copy(Source, Destination, progress, token));
        if (result is null)
        {
            return;
        }

        Mismatches.Clear();
        foreach (var mismatch in result.Mismatches)
        {
            Mismatches.Add(mismatch);
        }

        StatusIsError = result.Mismatches.Count > 0;
        Remember(result.Destination);
    }
}

public partial class FileTypeToolViewModel : ToolViewModel
{
    private readonly List<string> _paths = [];

    public FileTypeToolViewModel(IUserDialogs dialogs) : base(dialogs, "File Type From Contents", "Identifies the real format from signatures — images, archives, audio, video, documents, executables, and more — and flags an extension that does not match.")
    {
    }

    public ObservableCollection<FileTypeResult> Rows { get; } = [];

    [RelayCommand] private void AddFiles() { var file = Dialogs.PickFile("File to identify", "All files|*.*"); if (file is not null) Add([file]); }
    [RelayCommand] private void AddFolder() { var folder = Dialogs.PickFolder("Identify every file in a folder"); if (folder is not null) Add([folder]); }
    [RelayCommand] private void Drop(string[]? paths) => Add(paths);
    [RelayCommand] private void Reveal(FileTypeResult? row) { if (row is not null) Dialogs.Reveal(row.Path); }

    [RelayCommand]
    private async Task IdentifyAsync()
    {
        if (_paths.Count == 0)
        {
            Fail("Drop files or a folder.");
            return;
        }

        var paths = _paths.ToList();
        var results = await RunAsync<TypeList>((token, _) => new TypeList(FileTypeIdentifier.IdentifyMany(paths, token)));
        if (results is null)
        {
            return;
        }

        Rows.Clear();
        foreach (var row in results.Rows)
        {
            Rows.Add(row);
        }

        var mismatches = results.Rows.Count(row => row.Identified && !row.ExtensionMatches);
        Status = $"Identified {results.Rows.Count:N0} files. {mismatches:N0} extension mismatch(es). Signature table: {FileTypeIdentifier.SignatureCount}.";
        StatusIsError = mismatches > 0;
        if (results.Rows.Count > 0)
        {
            Remember(results.Rows[0].Path);
        }
    }

    private void Add(IEnumerable<string>? paths)
    {
        if (paths is null)
        {
            return;
        }

        foreach (var path in paths)
        {
            _paths.Add(path);
        }

        Status = $"{_paths.Count} path(s) ready.";
    }

    private sealed record TypeList(IReadOnlyList<FileTypeResult> Rows);
}

public partial class CompareToolViewModel : ToolViewModel
{
    private CompareReport? _report;

    public CompareToolViewModel(IUserDialogs dialogs) : base(dialogs, "Compare Two Folders", "Side-by-side: only in left, only in right, different, and identical. Comparison is by size, with optional SHA-256. Export CSV or Markdown.")
    {
    }

    public ObservableCollection<CompareRow> Rows { get; } = [];
    [ObservableProperty] private string left = "";
    [ObservableProperty] private string right = "";
    [ObservableProperty] private bool useHash;

    [RelayCommand] private void BrowseLeft() => Left = Dialogs.PickFolder("Left folder") ?? Left;
    [RelayCommand] private void BrowseRight() => Right = Dialogs.PickFolder("Right folder") ?? Right;

    [RelayCommand]
    private async Task CompareAsync()
    {
        if (!Directory.Exists(Left) || !Directory.Exists(Right))
        {
            Fail("Choose both folders.");
            return;
        }

        var useHash = UseHash;
        var report = await RunAsync<CompareReport>((token, progress) => FolderCompareEngine.Compare(Left, Right, useHash, progress, token));
        if (report is null)
        {
            return;
        }

        _report = report;
        Rows.Clear();
        foreach (var row in report.Rows)
        {
            Rows.Add(row);
        }

        Status = $"Only left {report.OnlyLeft} · only right {report.OnlyRight} · different {report.Different} · identical {report.Identical}.";
        Remember(Left);
    }

    [RelayCommand]
    private void ExportCsv() => Export("CSV|*.csv", "compare.csv", report => FolderCompareEngine.ToCsv(report));

    [RelayCommand]
    private void ExportMarkdown() => Export("Markdown|*.md", "compare.md", report => FolderCompareEngine.ToMarkdown(report));

    private void Export(string filter, string name, Func<CompareReport, string> render)
    {
        if (_report is null)
        {
            Fail("Compare the folders before exporting.");
            return;
        }

        var path = Dialogs.PickSave("Save report", filter, name);
        if (path is null)
        {
            return;
        }

        File.WriteAllText(path, render(_report));
        Status = "Saved " + path;
        StatusIsError = false;
        Remember(path);
    }
}
