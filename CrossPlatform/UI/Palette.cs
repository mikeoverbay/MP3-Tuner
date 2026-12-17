// Dark theme with burnt-orange accents (same palette as the Windows version).

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Mp3Tuner.UI;

public static class Palette
{
    public static readonly Color Back = Color.FromRgb(30, 31, 36);
    public static readonly Color Surface = Color.FromRgb(37, 39, 45);
    public static readonly Color Raised = Color.FromRgb(48, 50, 58);
    public static readonly Color Border = Color.FromRgb(64, 67, 78);
    public static readonly Color TextColor = Color.FromRgb(228, 229, 233);
    public static readonly Color Muted = Color.FromRgb(150, 153, 163);
    public static readonly Color Accent = Color.FromRgb(204, 85, 0);
    public static readonly Color AccentLight = Color.FromRgb(240, 128, 40);
    public static readonly Color SelectionBack = Color.FromRgb(84, 46, 20);
    public static readonly Color Good = Color.FromRgb(90, 205, 125);
    public static readonly Color Bad = Color.FromRgb(240, 95, 85);
    public static readonly Color VisualBack = Color.FromRgb(22, 24, 30);
    public static readonly Color OriginalBlue = Color.FromRgb(90, 170, 255);
    public static readonly Color ShiftedGreen = Color.FromRgb(80, 210, 120);

    public static IBrush Brush(Color c) => new SolidColorBrush(c);

    public static WindowIcon AppIcon()
    {
        using var s = typeof(Palette).Assembly.GetManifestResourceStream("app.ico")!;
        return new WindowIcon(s);
    }

    public static TextBlock Label(string text, Color? color = null, bool bold = false, double size = 13) => new()
    {
        Text = text,
        Foreground = Brush(color ?? TextColor),
        FontWeight = bold ? FontWeight.Bold : FontWeight.Normal,
        FontSize = size,
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
    };

    public static Button Button(string text, Action onClick, double width = double.NaN)
    {
        var b = new Button { Content = text, Width = width, VerticalAlignment = VerticalAlignment.Center };
        if (!double.IsNaN(width)) b.HorizontalContentAlignment = HorizontalAlignment.Center;
        b.Click += (_, _) => onClick();
        return b;
    }

    public static void MakeAccent(Button b)
    {
        b.Background = Brush(Accent);
        b.Foreground = Brushes.White;
    }

    public static StackPanel Row(params Control[] items)
    {
        var r = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 2) };
        foreach (var c in items) r.Children.Add(c);
        return r;
    }

    /// <summary>A titled box (orange title), like the Windows version's group boxes.</summary>
    public static Control Group(string title, params Control[] rows)
    {
        var inner = new StackPanel { Spacing = 4 };
        inner.Children.Add(Label(title, AccentLight, bold: true, size: 14));
        foreach (var r in rows) inner.Children.Add(r);
        return new Border
        {
            Child = inner,
            BorderBrush = Brush(Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 6, 10, 8),
            Margin = new Thickness(0, 0, 0, 8),
            Background = Brush(Surface),
        };
    }
}
