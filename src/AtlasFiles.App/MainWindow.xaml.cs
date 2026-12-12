using System.Windows;

namespace AtlasFiles;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private void StopNavScroll(object sender, RequestBringIntoViewEventArgs e)
    {
        // Selecting a tool must not jump the sidebar back to the top.
        e.Handled = true;
    }
}
