using System.Runtime.InteropServices;
using AtlasFiles.Core;
using AtlasFiles.Core.SelfTest;

namespace AtlasFiles;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            if (!Cli.IsHeadless(args))
            {
                ConsoleWindow.Hide();
                var app = new App();
                app.InitializeComponent();
                return app.Run();
            }

            return Cli.Run(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}

internal static class Cli
{
    public static bool IsHeadless(string[] args) =>
        args.Any(arg => Is(arg, "--version", "-v", "-V", "--self-test", "--help", "-h", "/?"));

    public static int Run(string[] args)
    {
        if (args.Any(arg => Is(arg, "--version", "-v", "-V")))
        {
            Console.WriteLine(AppInfo.VersionLine);
            return 0;
        }

        if (args.Any(arg => Is(arg, "--help", "-h", "/?")))
        {
            Console.WriteLine(AppInfo.VersionLine);
            Console.WriteLine("Usage:");
            Console.WriteLine("  AtlasFiles.exe              Open the toolkit");
            Console.WriteLine("  AtlasFiles.exe --version    Print the version and exit");
            Console.WriteLine("  AtlasFiles.exe --self-test  Run the headless logic check and exit");
            return 0;
        }

        return ProductSelfTest.Run(Console.Out);
    }

    private static bool Is(string value, params string[] names) =>
        names.Any(name => string.Equals(value, name, StringComparison.OrdinalIgnoreCase));
}

internal static class ConsoleWindow
{
    private const int SwHide = 0;

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    public static void Hide()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var window = GetConsoleWindow();
        if (window != IntPtr.Zero)
        {
            ShowWindow(window, SwHide);
        }
    }
}
