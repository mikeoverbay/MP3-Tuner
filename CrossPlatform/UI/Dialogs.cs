// Small modal message box (Avalonia has none built in).

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Mp3Tuner.UI;

public static class Dialogs
{
    /// <summary>Show a message with buttons; returns the clicked button's text, or null if closed.</summary>
    public static async Task<string?> Ask(Window owner, string message, params string[] buttons)
    {
        if (buttons.Length == 0) buttons = ["OK"];
        string? result = null;
        var dlg = new Window
        {
            Title = "mp3_tuner",
            Icon = Palette.AppIcon(),
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Background = Palette.Brush(Palette.Back),
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        for (int i = 0; i < buttons.Length; i++)
        {
            string text = buttons[i];
            var b = Palette.Button(text, () => { result = text; dlg.Close(); });
            b.MinWidth = 90;
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            if (i == 0) { Palette.MakeAccent(b); b.IsDefault = true; }
            row.Children.Add(b);
        }
        dlg.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 18,
            MaxWidth = 520,
            Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Brush(Palette.TextColor) }, row },
        };
        await dlg.ShowDialog(owner);
        return result;
    }
}
