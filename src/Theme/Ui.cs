using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ClassroomBroadcast.Theme;

/// <summary>以程式碼建立畫面時使用的小工具（套用馬卡龍配色）。</summary>
public static class Ui
{
    public static Brush B(string key) => (Brush)Application.Current.Resources[key];

    public static TextBlock Text(string s, double size = 14, bool bold = false, string color = "Ink") => new()
    {
        Text = s, FontSize = size, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
        Foreground = B(color), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4),
    };

    public static Button Btn(string s, string color, RoutedEventHandler click)
    {
        var b = new Button { Content = s, Background = B(color) };
        b.Click += click;
        return b;
    }

    public static Window Window(string title, double w, double h)
    {
        var win = new Window { Title = title, Width = w, Height = h, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        win.SetResourceReference(FrameworkElement.StyleProperty, "MacaronWindow");
        return win;
    }

    public static StackPanel Row(params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }
}
