using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace Mp3Tuner;

public sealed class App : Application
{
    /// <summary>Set by "--snapshot out.png [songs or folders…]": render the window to a PNG and quit.</summary>
    public static string? SnapshotFile;
    public static string[] SnapshotPaths = [];
    public static bool SnapshotEqualizer;
    /// <summary>Set by "--selftest": run the self-test (with the window checks) and quit with its exit code.</summary>
    public static bool RunSelfTest;

    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
        // Burnt-orange accent everywhere (check boxes, radio buttons, sliders, focus), like the Windows version.
        var accent = UI.Palette.Accent;
        foreach (var key in new[] { "SystemAccentColor", "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3" })
            Resources[key] = accent;
        foreach (var key in new[] { "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3" })
            Resources[key] = UI.Palette.AccentLight;
        // Selected song: dark burnt-orange band.
        var selection = new Avalonia.Media.SolidColorBrush(UI.Palette.SelectionBack);
        foreach (var key in new[] { "TreeViewItemBackgroundSelected", "TreeViewItemBackgroundSelectedPointerOver",
                                    "TreeViewItemBackgroundSelectedPressed" })
            Resources[key] = selection;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime testDesktop && RunSelfTest)
        {
            testDesktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnExplicitShutdown;
            SelfTest.WindowChecks = UI.WindowSelfTest.Run;
            Task.Run(() =>
            {
                int code = SelfTest.Run(Console.Out);
                Dispatcher.UIThread.Post(() => testDesktop.Shutdown(code));
            });
        }
        else if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new UI.MainWindow();
            desktop.MainWindow = window;
            if (SnapshotFile != null)
                window.Opened += async (_, _) =>
                {
                    window.SnapshotLoad(SnapshotPaths, processAll: false);
                    await Task.Delay(2500);            // let the waveform load
                    Avalonia.Controls.Window target = window;
                    if (SnapshotEqualizer)
                    {
                        window.ShowEqualizerForSnapshot();
                        await Task.Delay(800);
                        target = window.EqualizerWindowForSnapshot!;
                    }
                    var size = new PixelSize((int)target.Bounds.Width, (int)target.Bounds.Height);
                    using var bmp = new RenderTargetBitmap(size);
                    bmp.Render(target);
                    bmp.Save(SnapshotFile);
                    desktop.Shutdown();
                };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
