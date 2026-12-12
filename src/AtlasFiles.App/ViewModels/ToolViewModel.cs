using AtlasFiles.Core;
using AtlasFiles.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AtlasFiles.ViewModels;

public abstract partial class ToolViewModel : ObservableObject
{
    private CancellationTokenSource? _run;

    protected ToolViewModel(IUserDialogs dialogs, string title, string description)
    {
        Dialogs = dialogs;
        Title = title;
        Description = description;
    }

    protected IUserDialogs Dialogs { get; }
    public string Title { get; }
    public string Description { get; }

    [ObservableProperty] private double progress;
    [ObservableProperty] private string status = "Ready.";
    [ObservableProperty] private bool statusIsError;
    [ObservableProperty] private bool isBusy;
    [ObservableProperty] private string? outputDirectory;

    protected bool CanOpenOutput() => !string.IsNullOrWhiteSpace(OutputDirectory) && Directory.Exists(OutputDirectory);
    private bool CanCancel() => IsBusy;

    [RelayCommand(CanExecute = nameof(CanOpenOutput))]
    private void OpenOutput()
    {
        if (OutputDirectory is not null)
        {
            Dialogs.OpenFolder(OutputDirectory);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _run?.Cancel();

    partial void OnOutputDirectoryChanged(string? value) => OpenOutputCommand.NotifyCanExecuteChanged();
    partial void OnIsBusyChanged(bool value) => CancelCommand.NotifyCanExecuteChanged();

    protected async Task<T?> RunAsync<T>(Func<CancellationToken, IProgress<ProgressReport>, T> work) where T : class
    {
        if (IsBusy)
        {
            return null;
        }

        IsBusy = true;
        StatusIsError = false;
        Progress = 0;
        _run = new CancellationTokenSource();
        var progress = new Progress<ProgressReport>(update =>
        {
            Progress = Math.Clamp(update.Percent, 0, 100);
            if (!string.IsNullOrWhiteSpace(update.Status))
            {
                Status = update.Status;
            }
        });

        try
        {
            return await Task.Run(() => work(_run.Token, progress), _run.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            Status = "Cancelled.";
            StatusIsError = false;
            return null;
        }
        catch (Exception ex)
        {
            Status = ex.Message;
            StatusIsError = true;
            return null;
        }
        finally
        {
            IsBusy = false;
            _run.Dispose();
            _run = null;
            OpenOutputCommand.NotifyCanExecuteChanged();
        }
    }

    protected static string? First(string[]? paths) => paths is { Length: > 0 } ? paths[0] : null;

    protected void Remember(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        OutputDirectory = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
    }

    protected void Fail(string message)
    {
        Status = message;
        StatusIsError = true;
    }
}
