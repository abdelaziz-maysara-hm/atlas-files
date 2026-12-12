using System.Windows;
using AtlasFiles.Services;
using AtlasFiles.ViewModels;

namespace AtlasFiles;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "Atlas Files", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        var dark = ThemeSettings.LoadDark();
        ThemeManager.Apply(dark);
        var dialogs = new WindowsDialogs();
        var shell = new ShellViewModel(dialogs, dark);
        var window = new MainWindow { DataContext = shell };
        MainWindow = window;
        window.Show();
    }
}
