// Entry point.
//   mp3_tuner                                  -> opens the app
//   mp3_tuner --selftest [--nowindow]          -> runs the accuracy test, prints results, exit code 0 = pass
//   mp3_tuner --snapshot out.png [songs…]      -> renders the window to a PNG (add --eq for the equalizer)

using Avalonia;

namespace Mp3Tuner;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0].Equals("--selftest", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Contains("--nowindow")) return SelfTest.Run(Console.Out);   // core checks only, no GUI needed
            App.RunSelfTest = true;
            args = [];
        }
        if (args.Length > 1 && args[0].Equals("--snapshot", StringComparison.OrdinalIgnoreCase))
        {
            App.SnapshotFile = Path.GetFullPath(args[1]);
            App.SnapshotEqualizer = args.Contains("--eq");
            App.SnapshotPaths = args.Skip(2).Where(a => a != "--eq").ToArray();
            args = [];
        }
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
