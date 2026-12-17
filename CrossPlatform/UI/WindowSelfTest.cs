// Self-test checks that need the real window: the listening tests loop until stopped, so every way
// of stopping one must work - including with the semitone box focused, and after the loop restarted.
// Runs on the self-test's worker thread; window actions are sent to the UI thread. Silent clips.

using Avalonia;
using Avalonia.Input;
using Avalonia.Threading;
using Mp3Tuner.Core;

namespace Mp3Tuner.UI;

public static class WindowSelfTest
{
    public static void Run(Action<string, bool, string> check, string tmp)
    {
        if (Player.ListOutputDevices().Count == 0)
        {
            check("window stop checks (no output device: SKIP)", true, "");
            return;
        }
        string a = Path.Combine(tmp, "toneA.wav"), b = Path.Combine(tmp, "toneB.wav");
        SelfTest.MakeSignal(a, _ => 0, 2, "float");            // 2 s clips, so a loop restart shows quickly
        SelfTest.MakeSignal(b, _ => 0, 2, "float");
        T UI<T>(Func<T> f) => Dispatcher.UIThread.Invoke(f);
        void Do(Action f) => Dispatcher.UIThread.Invoke(f);
        static void Wait(double s) => Thread.Sleep(TimeSpan.FromSeconds(s));

        var main = UI(() =>
        {
            var w = new MainWindow { ShowInTaskbar = false, WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.Manual };
            w.WindowState = Avalonia.Controls.WindowState.Normal;
            w.Position = new PixelPoint(-6000, -6000);
            w.Show();
            return w;
        });
        try
        {
            Wait(0.5);
            Do(() => main.TestStartTone(a, b));
            Wait(0.4);
            string text = UI(() => main.TestToneButtonText);
            check("tone test plays; its button turns into Stop", UI(() => main.TestIsPlaying) && text.Contains("Stop"), text);
            Do(main.TestClickToneButton);
            Wait(3);                                             // longer than the clip: a loop restart would show
            text = UI(() => main.TestToneButtonText);
            check("clicking the Stop tone test button stops it for good", !UI(() => main.TestIsPlaying) && text.Contains("Tone test"), text);

            Do(() => main.TestStartTone(a, b));
            Wait(0.4);
            Do(() => main.TestPressKey(Key.Space, focusSemitoneBox: true));
            Wait(3);
            check("Space stops it, even with the semitone box focused", !UI(() => main.TestIsPlaying), "");

            Do(() => main.TestStartTone(a, b));
            Wait(0.4);
            Do(() => main.TestPressKey(Key.Escape, focusSemitoneBox: true));
            Wait(3);
            check("Esc stops it", !UI(() => main.TestIsPlaying), "");

            Do(() => main.TestStartTone(a, b));
            Wait(2.8);                                           // the 2 s clip has looped once by now
            bool loopedOk = UI(() => main.TestIsPlaying);
            Do(main.TestClickToneButton);
            Wait(3);
            check("after looping, it still stops", loopedOk && !UI(() => main.TestIsPlaying), "");
        }
        finally
        {
            Do(main.Close);
        }
    }
}
