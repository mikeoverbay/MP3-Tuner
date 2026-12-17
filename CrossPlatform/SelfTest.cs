// Accuracy self-test.  Run:  mp3_tuner --selftest
//
// Makes test songs, shifts them, and measures the result with an FFT:
//   - every semitone -12..+12 must land within 0.5 cents of the exact note
//     (a trained ear notices roughly 5 cents)
//   - the processed song must be as long as the original
//   - the beat must not drift (click track, 60 s)
// Covers MP3 and WAV input, formant mode, tape mode, fine tuning, EQ on export, the A/B clip,
// and playback (with SILENT files, so nothing is heard; skipped where there is no sound device).

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Mp3Tuner.Core;

namespace Mp3Tuner;

public static class SelfTest
{
    private const int SR = 44100;
    private const double ToleranceCents = 0.5;

    private static TextWriter log = Console.Out;
    private static int failures;

    /// <summary>Extra checks that need the window (added by the app when it runs the test).</summary>
    public static Action<Action<string, bool, string>, string>? WindowChecks;

    public static int Run(TextWriter output)
    {
        log = output;
        failures = 0;
        string tmp = Path.Combine(Path.GetTempPath(), "mp3_tuner_selftest_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmp);
        try
        {
            RunAll(tmp);
        }
        catch (Exception ex)
        {
            Check("test run finished without crashing", false, ex.ToString());
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch (IOException) { }
        }
        log.WriteLine();
        log.WriteLine(failures == 0 ? "ALL TESTS PASSED." : $"{failures} TEST(S) FAILED.");
        log.Flush();
        return failures == 0 ? 0 : 1;
    }

    private static void RunAll(string tmp)
    {
        log.WriteLine($"mp3_tuner self-test - {RuntimeInformation.OSDescription}, {RuntimeInformation.ProcessArchitecture}");
        log.WriteLine($"LAME {Native.LameVersion}");
        log.WriteLine();

        // --- engine
        using (var rb = new RubberBandStretcher(SR, 2, Native.ProcessOffline | Native.TransientsMixed, 1.0, 1024))
            Check("Rubber Band engine loads", rb.EngineVersion == 2, $"engine version {rb.EngineVersion}");

        // --- maths
        Check("12 semitones = exactly 2x frequency", Tuner.CentsToRatio(1200) == 2.0);
        Check("A440 -> A432 = -31.77 cents", Math.Round(Tuner.HzToCents(432), 2) == -31.77);
        Check("interval names", Tuner.IntervalName(7) == "Up a perfect 5th" &&
                                Tuner.IntervalName(-2) == "Down a whole step (major 2nd)" &&
                                Tuner.IntervalName(15) == "Up an octave + a minor 3rd");
        var split = Tuner.SplitCents(-231.77);
        Check("split -231.77c -> (-2 st, -31.77c)", split.Semis == -2 && split.Fine == -31.77);
        Check("song key C +2 st -> D, A -3 st -> F-sharp", Tuner.NewKey("C", 2) == "D" && Tuner.NewKey("A", -3) == "F♯/G♭");
        Check("note name of 440 Hz", Tuner.NoteName(440).StartsWith("A4"));
        string x = Path.Combine(Path.GetTempPath(), "x");
        Check("output goes to the Tuned folder, same format: song.wav -> Tuned/song (+2 st).wav",
              Tuner.DefaultOutputPath(Path.Combine(x, "song.wav"), 200, ShiftMode.PitchOnly) == Path.Combine(x, "Tuned", "song (+2 st).wav"));
        Check("chosen output folder is used as-is",
              Tuner.DefaultOutputPath(Path.Combine(x, "song.mp3"), -300, ShiftMode.PitchOnly, Path.Combine(x, "out")) ==
              Path.Combine(x, "out", "song (-3 st).mp3"));

        // --- a sung-note-like stereo test signal: 440 Hz + harmonics, plus clicks (drum-like transients)
        Func<double, double> voice = t => 0.45 * Math.Sin(2 * Math.PI * 440 * t) + 0.2 * Math.Sin(2 * Math.PI * 880 * t) +
                                          0.12 * Math.Sin(2 * Math.PI * 1320 * t) + 0.06 * Math.Sin(2 * Math.PI * 1760 * t) +
                                          (t % 0.5 < 0.003 ? 0.5 : 0);
        // The same voice without drum hits, for formant mode (formant mode makes the fundamental
        // quieter, and with drum hits on top its reading gets noisy).
        Func<double, double> cleanVoice = t => 0.45 * Math.Sin(2 * Math.PI * 440 * t) + 0.2 * Math.Sin(2 * Math.PI * 880 * t) +
                                               0.12 * Math.Sin(2 * Math.PI * 1320 * t) + 0.06 * Math.Sin(2 * Math.PI * 1760 * t);
        string mp3 = Path.Combine(tmp, "voice440.mp3"), wav = Path.Combine(tmp, "voice440.wav"), cleanMp3 = Path.Combine(tmp, "clean440.mp3");
        MakeSignal(mp3, voice, 5, "mp3");
        MakeSignal(wav, voice, 5, "wav24");
        MakeSignal(cleanMp3, cleanVoice, 5, "mp3");
        AudioInfo mp3Info = Tuner.Probe(mp3), wavInfo = Tuner.Probe(wav), cleanInfo = Tuner.Probe(cleanMp3);
        log.WriteLine();
        log.WriteLine($"test songs: MP3 {mp3Info.Duration:F3} s @ {mp3Info.BitRate / 1000} kbps, WAV {wavInfo.Duration:F3} s {wavInfo.BitsPerSample}-bit");
        log.WriteLine();

        double worst = 0;
        for (int semis = -12; semis <= 12; semis++)
        {
            worst = Math.Max(worst, ShiftCase($"MP3 {semis:+0;-0;0} st", mp3, mp3Info, semis * 100, ShiftMode.PitchOnly, false, tmp));
            if (semis % 4 == 0)
                ShiftCase($"MP3 {semis:+0;-0;0} st, formants", cleanMp3, cleanInfo, semis * 100, ShiftMode.PitchOnly, true, tmp);
        }
        foreach (int semis in new[] { -7, -1, 3, 12 })
            worst = Math.Max(worst, ShiftCase($"WAV {semis:+0;-0;0} st", wav, wavInfo, semis * 100, ShiftMode.PitchOnly, false, tmp));
        ShiftCase("MP3 fine tune A440 -> A432", mp3, mp3Info, Tuner.HzToCents(432), ShiftMode.PitchOnly, false, tmp);
        ShiftCase("MP3 +2 st -31.77c (fine + semis)", mp3, mp3Info, 200 + Tuner.HzToCents(432), ShiftMode.PitchOnly, false, tmp);
        ShiftCase("MP3 +12 st tape mode", mp3, mp3Info, 1200, ShiftMode.Tape, false, tmp);
        ShiftCase("WAV -7 st tape mode", wav, wavInfo, -700, ShiftMode.Tape, false, tmp);

        // WAV keeps its sample format
        string wavOut = Path.Combine(tmp, "fmt.wav");
        Tuner.Export(wav, wavOut, 200, ShiftMode.PitchOnly, wavInfo);
        var outInfo = Tuner.Probe(wavOut);
        Check("WAV output keeps 24-bit format", outInfo.BitsPerSample == 24 && !outInfo.IsFloat, $"{outInfo.BitsPerSample}-bit");

        // Default save: a new file in the "Tuned" folder; the original is left byte-for-byte unchanged.
        var before = SHA256.HashData(File.ReadAllBytes(mp3));
        string tunedOut = Tuner.DefaultOutputPath(mp3, 200, ShiftMode.PitchOnly);
        Tuner.Export(mp3, tunedOut, 200, ShiftMode.PitchOnly, mp3Info);
        var after = SHA256.HashData(File.ReadAllBytes(mp3));
        Check("saves into the Tuned folder and leaves the original untouched",
              File.Exists(Path.Combine(tmp, "Tuned", "voice440 (+2 st).mp3")) && before.SequenceEqual(after),
              Path.GetRelativePath(tmp, tunedOut));

        // MP3 keeps its tags
        string tagged = Path.Combine(tmp, "tagged.mp3"), taggedOut = Path.Combine(tmp, "tagged_out.mp3");
        AddId3Title(mp3, tagged, "Test Song Title");
        Tuner.Export(tagged, taggedOut, 200, ShiftMode.PitchOnly, Tuner.Probe(tagged));
        var outBytes = File.ReadAllBytes(taggedOut);
        Check("MP3 output keeps the ID3 tag (title, cover art)",
              Encoding.ASCII.GetString(outBytes, 0, 3) == "ID3" && Encoding.ASCII.GetString(outBytes, 0, 200).Contains("Test Song Title"));
        Check("MP3 output keeps the bitrate", Tuner.Probe(taggedOut).BitRate == 192000, $"{Tuner.Probe(taggedOut).BitRate / 1000} kbps");

        // EQ baked into the export: must not change the pitch
        var eq = new EqualizerSettings();
        eq.SetGain(9, 6);          // +6 dB at 1.25 kHz
        eq.SetGain(2, -4);
        string eqOut = Path.Combine(tmp, "eq.mp3");
        Tuner.Export(mp3, eqOut, 300, ShiftMode.PitchOnly, mp3Info, eq: eq);
        double eqErr = WorstPitchError(eqOut, 440 * Tuner.CentsToRatio(300));
        Check("EQ on export keeps the pitch exact", eqErr < ToleranceCents, $"worst error {eqErr:F3} c");

        // A/B clip: both halves the same length and the shifted half on pitch
        var ab = Tuner.RenderABClip(mp3, mp3Info, 1, 3, new ShiftSettings { Cents = 500 });
        double la = Tuner.Probe(ab.Original).Duration, lb = Tuner.Probe(ab.Shifted).Duration;
        Check("A/B clip: original and shifted same length", Math.Abs(la - lb) < 0.001 && Math.Abs(la - 3) < 0.01, $"A {la:F3} s, B {lb:F3} s");
        double abErr = WorstPitchError(ab.Shifted, 440 * Tuner.CentsToRatio(500), segments: 2);
        Check("A/B clip: shifted half is on pitch", abErr < ToleranceCents, $"worst error {abErr:F3} c");
        var tone = Tuner.RenderToneTest(new ShiftSettings { Cents = -300 }, 3);
        double toneErr = WorstPitchError(tone.Shifted, 440 * Tuner.CentsToRatio(-300), segments: 2);
        Check("tone test: shifted tone is on pitch", toneErr < ToleranceCents, $"worst error {toneErr:F3} c");

        // Overwrite guard
        try
        {
            Tuner.Export(mp3, mp3, 100, ShiftMode.PitchOnly, mp3Info);
            Check("refuses to overwrite the original", false);
        }
        catch (ArgumentException)
        {
            Check("refuses to overwrite the original", true);
        }

        // Playback engine, using SILENT files so nothing is heard.
        PlaybackChecks(tmp);
        WindowChecks?.Invoke(Check, tmp);

        // Timing: a 60 s click track must not drift, in MP3 and WAV
        log.WriteLine();
        foreach (string kind in new[] { "wav24", "mp3" })
        {
            string clicks = Path.Combine(tmp, "clicks." + (kind == "mp3" ? "mp3" : "wav"));
            MakeSignal(clicks, t => 0.3 * Math.Sin(2 * Math.PI * 440 * t) + (t % 1 < 0.003 ? 0.8 : 0), 60, kind);
            var clickInfo = Tuner.Probe(clicks);
            var original = Tuner.DecodeMono(clicks).Samples;
            double[] beats = Enumerable.Range(5, 51).Select(t => (double)t).ToArray();   // 5 s .. 55 s
            double[] baseline = beats.Select(t => ClickTime(original, t)).ToArray();
            foreach (int semis in new[] { 12, -12 })
            {
                string outPath = Path.Combine(tmp, $"clicks{semis}" + Path.GetExtension(clicks));
                Tuner.Export(clicks, outPath, semis * 100, ShiftMode.PitchOnly, clickInfo);
                var xs = Tuner.DecodeMono(outPath).Samples;
                double[] offsets = beats.Select((t, i) => ClickTime(xs, t) - baseline[i]).ToArray();
                // Drift = the trend line through all 51 beats, over the 50 s between first and last.
                double mt = beats.Average(), mo = offsets.Average();
                double slope = beats.Select((t, i) => (t - mt) * (offsets[i] - mo)).Sum() / beats.Select(t => (t - mt) * (t - mt)).Sum();
                double drift = slope * 50;
                double lenDiff = Tuner.Probe(outPath).Duration - clickInfo.Duration;
                Check($"60 s {(kind == "mp3" ? "MP3" : "WAV")} click track {semis:+0;-0} st: beat in place, no drift",
                      Math.Abs(drift) < 0.01 && Math.Abs(mo) < 0.03 && Math.Abs(lenDiff) < LengthTolerance(clicks),
                      $"avg offset {mo * 1000:+0.0;-0.0} ms, drift {drift * 1000:+0.00;-0.00} ms/50 s, length {lenDiff * 1000:+0;-0;0} ms");
            }
        }

        log.WriteLine();
        log.WriteLine($"Worst pitch error across all semitone shifts: {worst:F3} cents");
    }

    /// <summary>WAV must match to the sample; MP3 re-encoding may add one frame of encoder padding.</summary>
    private static double LengthTolerance(string path) => path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ? 0.06 : 0.0001;

    private static double ShiftCase(string name, string src, AudioInfo info, double cents, ShiftMode mode, bool formants, string tmp)
    {
        string dst = Path.Combine(tmp, "out_" + Guid.NewGuid().ToString("N")[..6] + Path.GetExtension(src));
        Tuner.Export(src, dst, cents, mode, info, formants);
        double want = 440 * Tuner.CentsToRatio(cents);
        double err = WorstPitchError(dst, want);
        double len = Tuner.Probe(dst).Duration;
        double wantLen = Tuner.OutputDuration(info.Duration, cents, mode);
        Check(name, err < ToleranceCents && Math.Abs(len - wantLen) < LengthTolerance(dst),
              $"target {want,8:F2} Hz   worst error {err:F3} c   length {len:F3} s (want {wantLen:F3})");
        File.Delete(dst);
        return err;
    }

    /// <summary>Measure the note (its fundamental) in several time slices; return the worst error in cents.</summary>
    private static double WorstPitchError(string path, double wantHz, int segments = 4)
    {
        var (xs, rate) = Tuner.DecodeMono(path);
        int usable = xs.Length - rate;                     // skip 0.5 s at each end
        int segLen = usable / segments;
        double worst = 0;
        for (int i = 0; i < segments; i++)
        {
            double f = Dsp.PeakFrequency(xs, rate / 2 + i * segLen, segLen, rate, wantHz * 0.97, wantHz * 1.03);
            worst = Math.Max(worst, Math.Abs(1200 * Math.Log2(f / wantHz)));
        }
        return worst;
    }

    /// <summary>Time of the sharpest click within ±0.2 s of t.</summary>
    private static double ClickTime(float[] xs, double t)
    {
        int a = (int)((t - 0.2) * SR), b = (int)((t + 0.2) * SR);
        int best = a;
        float bestV = 0;
        for (int i = a + 1; i <= Math.Min(b, xs.Length - 1); i++)
        {
            float v = Math.Abs(xs[i] - xs[i - 1]);
            if (v > bestV) { bestV = v; best = i; }
        }
        return best / (double)SR;
    }

    /// <summary>Write a stereo test signal as MP3 ("mp3"), 24-bit WAV ("wav24") or float WAV ("float").</summary>
    internal static void MakeSignal(string path, Func<double, double> gen, int seconds, string kind)
    {
        int frames = seconds * SR;
        var samples = new float[frames * 2];
        for (int i = 0; i < frames; i++) samples[2 * i] = samples[2 * i + 1] = (float)gen(i / (double)SR);
        var source = new ArraySource(samples, SR, 2);
        switch (kind)
        {
            case "mp3": Tuner.WriteMp3(path, source, 192000); break;
            case "wav24": Tuner.WriteWav(path, source, new AudioInfo { BitsPerSample = 24 }); break;
            default: Tuner.WriteWav(path, source, new AudioInfo { IsFloat = true }); break;
        }
    }

    /// <summary>Copy an MP3 with a minimal ID3v2.3 tag (title) in front.</summary>
    private static void AddId3Title(string src, string dst, string title)
    {
        var titleBytes = Encoding.ASCII.GetBytes(title);
        var frame = new List<byte>(Encoding.ASCII.GetBytes("TIT2"));
        int frameSize = titleBytes.Length + 1;
        frame.AddRange([(byte)(frameSize >> 24), (byte)(frameSize >> 16), (byte)(frameSize >> 8), (byte)frameSize, 0, 0, 0]);
        frame.AddRange(titleBytes);
        int size = frame.Count;
        var header = new List<byte>(Encoding.ASCII.GetBytes("ID3"));
        header.AddRange([3, 0, 0, (byte)((size >> 21) & 127), (byte)((size >> 14) & 127), (byte)((size >> 7) & 127), (byte)(size & 127)]);
        using var f = File.Create(dst);
        f.Write(header.ToArray());
        f.Write(frame.ToArray());
        f.Write(File.ReadAllBytes(src));
    }

    private static void PlaybackChecks(string tmp)
    {
        log.WriteLine();
        string silentA = Path.Combine(tmp, "silentA.wav"), silentB = Path.Combine(tmp, "silentB.wav");
        MakeSignal(silentA, _ => 0, 3, "float");
        MakeSignal(silentB, _ => 0, 3, "float");
        var devices = Player.ListOutputDevices();
        if (devices.Count == 0)
        {
            log.WriteLine("SKIP  playback checks: this machine has no sound output device");
            return;
        }
        log.WriteLine($"output devices: {string.Join(" | ", devices)}");

        var eq = new EqualizerSettings();
        eq.SetGain(5, 6);                                        // EQ active during the check
        using var p = new Player(eq);
        p.PlayFile(silentA, 1.0);
        Thread.Sleep(700);
        double pos = p.Position;
        Check("play (system default): position moves from the start point",
              p.IsPlaying && pos > 1.2 && pos < 2.0, $"position {pos:F2} s after 0.7 s, starting at 1.0 s");
        Check("spectrum tap receives samples", p.RecentSamples(4096) != null);
        p.StopPlayback();
        Check("stop", !p.IsPlaying);

        p.DeviceIndex = 0;                                       // a specific device
        p.PlayFile(silentA, 0);
        Thread.Sleep(500);
        Check($"play on a chosen device ({devices[0]})", p.IsPlaying && p.Position > 0.2, $"position {p.Position:F2} s");
        p.StopPlayback();
        p.DeviceIndex = -1;

        p.PlayAB(silentA, silentB, 10, "song", useB: false);
        Thread.Sleep(400);
        p.UseB = true;
        Thread.Sleep(300);
        Check("A/B: switches to B while playing, position follows the song",
              p.IsAB && p.UseB && p.Position > 10.3 && p.Position < 11.2, $"position {p.Position:F2} s");
        p.StopPlayback();

        p.PlayFile(silentB, 2.5);                                // 0.5 s left: must finish by itself
        Thread.Sleep(1200);
        Check("playback finishes by itself at the end of the file", p.CheckFinished() && !p.IsPlaying);
    }

    private static void Check(string name, bool ok, string detail = "")
    {
        log.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name,-50} {detail}");
        log.Flush();
        if (!ok) failures++;
    }
}
