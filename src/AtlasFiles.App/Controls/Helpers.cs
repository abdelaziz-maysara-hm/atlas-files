using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace AtlasFiles.Controls;

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is bool flag && !flag;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is bool flag && !flag;
}

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool flag && flag ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Visibility visibility && visibility != Visibility.Visible;
}

public class SnippetBlock : TextBlock
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(string), typeof(SnippetBlock), new PropertyMetadata("", Refresh));
    public static readonly DependencyProperty StartProperty = DependencyProperty.Register(nameof(Start), typeof(int), typeof(SnippetBlock), new PropertyMetadata(0, Refresh));
    public static readonly DependencyProperty LengthProperty = DependencyProperty.Register(nameof(Length), typeof(int), typeof(SnippetBlock), new PropertyMetadata(0, Refresh));

    public string Source { get => (string)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public int Start { get => (int)GetValue(StartProperty); set => SetValue(StartProperty, value); }
    public int Length { get => (int)GetValue(LengthProperty); set => SetValue(LengthProperty, value); }

    private static void Refresh(DependencyObject sender, DependencyPropertyChangedEventArgs e) => ((SnippetBlock)sender).Rebuild();

    private void Rebuild()
    {
        Inlines.Clear();
        var text = Source ?? "";
        var start = Math.Clamp(Start, 0, text.Length);
        var length = Math.Clamp(Length, 0, text.Length - start);
        if (length == 0)
        {
            Inlines.Add(new Run(text));
            return;
        }

        Inlines.Add(new Run(text[..start]));
        var mark = new Run(text.Substring(start, length)) { FontWeight = FontWeights.Bold };
        if (TryFindResource("AccentBrush") is Brush brush)
        {
            mark.Foreground = brush;
        }

        Inlines.Add(mark);
        Inlines.Add(new Run(text[(start + length)..]));
    }
}

public class ToolLayout : Control
{
    public static readonly DependencyProperty InputsProperty = DependencyProperty.Register(nameof(Inputs), typeof(object), typeof(ToolLayout));
    public static readonly DependencyProperty BodyProperty = DependencyProperty.Register(nameof(Body), typeof(object), typeof(ToolLayout));
    public static readonly DependencyProperty DropCommandProperty = DependencyProperty.Register(nameof(DropCommand), typeof(ICommand), typeof(ToolLayout));

    public object? Inputs { get => GetValue(InputsProperty); set => SetValue(InputsProperty, value); }
    public object? Body { get => GetValue(BodyProperty); set => SetValue(BodyProperty, value); }
    public ICommand? DropCommand { get => (ICommand?)GetValue(DropCommandProperty); set => SetValue(DropCommandProperty, value); }

    public ToolLayout()
    {
        AllowDrop = true;
        DragOver += (_, args) =>
        {
            args.Effects = args.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            args.Handled = true;
        };
        Drop += (_, args) =>
        {
            if (args.Data.GetData(DataFormats.FileDrop) is string[] paths && DropCommand?.CanExecute(paths) == true)
            {
                DropCommand.Execute(paths);
            }
        };
    }
}
