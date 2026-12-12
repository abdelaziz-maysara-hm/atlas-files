using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace AtlasFiles.Services;

public interface IUserDialogs
{
    string? PickFolder(string title);
    string? PickFile(string title, string filter);
    string? PickSave(string title, string filter, string suggestedName);
    bool Confirm(string title, string message);
    void OpenFolder(string path);
    void Reveal(string path);
}

public sealed class WindowsDialogs : IUserDialogs
{
    public string? PickFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title, Multiselect = false };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    public string? PickFile(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? PickSave(string title, string filter, string suggestedName)
    {
        var dialog = new SaveFileDialog { Title = title, Filter = filter, FileName = suggestedName, AddExtension = true };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public bool Confirm(string title, string message) =>
        MessageBox.Show(message, title, MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;

    public void OpenFolder(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
    }

    public void Reveal(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            OpenFolder(Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path);
            return;
        }

        if (File.Exists(path))
        {
            Process.Start("explorer.exe", "/select,\"" + path + "\"");
            return;
        }

        OpenFolder(path);
    }
}

public static class ThemeSettings
{
    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AtlasFiles", "settings.json");

    public static bool LoadDark()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return true;
            }

            var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath));
            return settings?.Dark ?? true;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public static void Save(bool dark)
    {
        var directory = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(directory);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(new Settings { Dark = dark }));
    }

    private sealed class Settings
    {
        public bool Dark { get; set; } = true;
    }
}

public static class ThemeManager
{
    public static void Apply(bool dark)
    {
        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        var merged = app.Resources.MergedDictionaries;
        var source = dark ? "Themes/Colors.Dark.xaml" : "Themes/Colors.Light.xaml";
        merged[0] = new ResourceDictionary { Source = new Uri(source, UriKind.Relative) };
    }
}
