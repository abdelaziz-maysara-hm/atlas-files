using AtlasFiles.Core;
using AtlasFiles.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AtlasFiles.ViewModels;

public partial class ShellViewModel : ObservableObject
{
    public ShellViewModel(IUserDialogs dialogs, bool dark)
    {
        Dark = dark;
        Archive = new ArchiveToolViewModel(dialogs);
        Disk = new DiskToolViewModel(dialogs);
        Names = new NameSearchToolViewModel(dialogs);
        Content = new ContentSearchToolViewModel(dialogs);
        Rename = new RenameToolViewModel(dialogs);
        Duplicates = new DuplicateToolViewModel(dialogs);
        SplitJoin = new SplitJoinToolViewModel(dialogs);
        Checksums = new ChecksumToolViewModel(dialogs);
        Sync = new SyncToolViewModel(dialogs);
        Empty = new EmptyToolViewModel(dialogs);
        Locks = new LockToolViewModel(dialogs);
        Copy = new CopyToolViewModel(dialogs);
        Types = new FileTypeToolViewModel(dialogs);
        Compare = new CompareToolViewModel(dialogs);
        Current = Archive;
    }

    public ArchiveToolViewModel Archive { get; }
    public DiskToolViewModel Disk { get; }
    public NameSearchToolViewModel Names { get; }
    public ContentSearchToolViewModel Content { get; }
    public RenameToolViewModel Rename { get; }
    public DuplicateToolViewModel Duplicates { get; }
    public SplitJoinToolViewModel SplitJoin { get; }
    public ChecksumToolViewModel Checksums { get; }
    public SyncToolViewModel Sync { get; }
    public EmptyToolViewModel Empty { get; }
    public LockToolViewModel Locks { get; }
    public CopyToolViewModel Copy { get; }
    public FileTypeToolViewModel Types { get; }
    public CompareToolViewModel Compare { get; }

    [ObservableProperty] private ToolViewModel current;
    [ObservableProperty] private bool dark;

    public string ThemeLabel => Dark ? "Light mode" : "Dark mode";
    public string VersionLine => AppInfo.VersionLine;

    [RelayCommand]
    private void SelectTool(ToolViewModel? tool)
    {
        if (tool is not null)
        {
            Current = tool;
        }
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        Dark = !Dark;
        ThemeManager.Apply(Dark);
        ThemeSettings.Save(Dark);
        OnPropertyChanged(nameof(ThemeLabel));
    }
}
