// Core pitch-shifting logic for mp3_tuner. No UI code here.
//
//   Reading:   miniaudio (MP3, WAV) - same on Windows and macOS
//   Shifting:  Rubber Band Library, offline mode (R2 engine). Keeps tempo and length exactly.
//              "Tape" mode resamples instead, so speed and pitch change together.
//   Writing:   WAV directly (same bit depth as the original); MP3 with LAME, with the original's
//              ID3 tags and cover art copied over.

using System.Globalization;

namespace Mp3Tuner.Core;

public enum ShiftMode
{
    PitchOnly,  // keep speed, change pitch (Rubber Band)
    Tape,       // speed and pitch change together (resample)
}

public sealed class AudioInfo
{
    public double Duration { get; set; }      // seconds
    public long Frames { get; set; }          // samples per channel
    public int SampleRate { get; set; }       // Hz
    public int Channels { get; set; }
    public int BitRate { get; set; }          // MP3 bits per second, 0 if unknown
    public int BitsPerSample { get; set; }    // WAV: 8/16/24/32
    public bool IsFloat { get; set; }         // WAV stored as 32-bit float
    public bool IsMp3 { get; set; }
}

/// <summary>The shift chosen in the main window, captured when processing starts.</summary>
public sealed class ShiftSettings
{
    public double Cents { get; set; }
    public ShiftMode Mode { get; set; }
    public bool PreserveFormants { get; set; }

    public override string ToString()
    {
        string text = $"{Tuner.DescribeShift(Cents)}  ({Tuner.IntervalName(Tuner.SplitCents(Cents).Semis)})";
        text += Mode == ShiftMode.Tape ? ", tape style (speed changes)" : ", keep speed";
        if (Mode == ShiftMode.PitchOnly && PreserveFormants) text += ", preserve formants";
        return text;
    }
}

public static class Tuner
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const int ChunkFrames = 16384;

    public static readonly string[] SupportedExtensions = [".mp3", ".wav"];
    public static readonly string[] KeyNames = ["C", "C♯/D♭", "D", "E♭", "E", "F", "F♯/G♭", "G", "A♭", "A", "B♭", "B"];
    private static readonly string[] IntervalNames =
        ["unison", "half step (minor 2nd)", "whole step (major 2nd)", "minor 3rd", "major 3rd", "perfect 4th",
         "tritone", "perfect 5th", "minor 6th", "major 6th", "minor 7th", "major 7th"];

    // ------------------------------------------------------------ maths

    public static double CentsToRatio(double cents) => Math.Pow(2.0, cents / 1200.0);

    public static double HzToCents(double targetHz, double referenceHz = 440.0) => 1200.0 * Math.Log2(targetHz / referenceHz);

    /// <summary>Split a total shift into whole semitones and leftover cents (-50..+50).</summary>
    public static (int Semis, double Fine) SplitCents(double cents)
    {
        int semis = (int)Math.Round(cents / 100.0, MidpointRounding.AwayFromZero);
        return (semis, Math.Round(cents - semis * 100.0, 2));
    }

    public static string IntervalName(int semis)
    {
        if (semis == 0) return "No change";
        int octaves = Math.Abs(semis) / 12, rest = Math.Abs(semis) % 12;
        var parts = new List<string>();
        if (octaves == 1) parts.Add("an octave");
        if (octaves > 1) parts.Add($"{octaves} octaves");
        if (rest > 0) parts.Add("a " + IntervalNames[rest]);
        return (semis > 0 ? "Up " : "Down ") + string.Join(" + ", parts);
    }

    public static string DescribeShift(double cents)
    {
        var s = SplitCents(cents);
        string text = $"{s.Semis.ToString("+0;-0;0", Inv)} semitone{(Math.Abs(s.Semis) == 1 ? "" : "s")}";
        if (s.Fine != 0) text += $" {s.Fine.ToString("+0.00;-0.00", Inv)} cents";
        return text;
    }

    public static string? NewKey(string key, int semis)
    {
        int i = Array.IndexOf(KeyNames, key);
        return i < 0 ? null : KeyNames[((i + semis) % 12 + 12) % 12];
    }

    /// <summary>Nearest note name for a frequency, e.g. "A4 +3¢".</summary>
    public static string NoteName(double hz)
    {
        if (hz <= 0) return "";
        double midi = 69 + 12 * Math.Log2(hz / 440.0);
        int n = (int)Math.Round(midi);
        int cents = (int)Math.Round((midi - n) * 100);
        string[] names = ["C", "C♯", "D", "E♭", "E", "F", "F♯", "G", "A♭", "A", "B♭", "B"];
        int octave = (int)Math.Floor(n / 12.0) - 1;
        return $"{names[((n % 12) + 12) % 12]}{octave} {cents.ToString("+0;-0;±0", Inv)}¢";
    }

    // ------------------------------------------------------------ file info

    public static bool IsSupported(string path) => SupportedExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    private static bool IsMp3Path(string path) => Path.GetExtension(path).Equals(".mp3", StringComparison.OrdinalIgnoreCase);

    public static AudioFileSource OpenReader(string path) => new(path);

    public static AudioInfo Probe(string path)
    {
        var info = new AudioInfo { IsMp3 = IsMp3Path(path) };
        using (var r = OpenReader(path))
        {
            info.SampleRate = r.SampleRate;
            info.Channels = r.Channels;
            info.Frames = r.Frames;
            info.Duration = r.Frames / (double)r.SampleRate;
        }
        if (info.IsMp3) info.BitRate = ReadMp3BitRate(path);
        else ReadWavFormat(path, info);
        return info;
    }

    /// <summary>Bitrate of the first MP3 frame (after any ID3v2 tag), in bits per second; 0 if not found.</summary>
    internal static int ReadMp3BitRate(string path)
    {
        int[] mpeg1 = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
        int[] mpeg2 = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
        using var f = File.OpenRead(path);
        var head = new byte[10];
        long start = 0;
        if (f.Read(head, 0, 10) == 10 && head[0] == 'I' && head[1] == 'D' && head[2] == '3')
            start = 10 + Id3Size(head) + ((head[5] & 0x10) != 0 ? 10 : 0);
        f.Position = start;
        var buf = new byte[65536];
        int n = f.Read(buf, 0, buf.Length);
        for (int i = 0; i + 3 < n; i++)
        {
            if (buf[i] != 0xFF || (buf[i + 1] & 0xE0) != 0xE0) continue;
            int version = (buf[i + 1] >> 3) & 3, layer = (buf[i + 1] >> 1) & 3;
            int index = buf[i + 2] >> 4, rateIndex = (buf[i + 2] >> 2) & 3;
            if (version == 1 || layer != 1 || index == 0 || index == 15 || rateIndex == 3) continue;
            return (version == 3 ? mpeg1 : mpeg2)[index] * 1000;
        }
        return 0;
    }

    private static int Id3Size(byte[] h) => (h[6] & 0x7F) << 21 | (h[7] & 0x7F) << 14 | (h[8] & 0x7F) << 7 | (h[9] & 0x7F);

    /// <summary>Bit depth and float-ness from a WAV file's "fmt " chunk.</summary>
    private static void ReadWavFormat(string path, AudioInfo info)
    {
        using var f = File.OpenRead(path);
        using var r = new BinaryReader(f);
        if (f.Length < 12 || new string(r.ReadChars(4)) != "RIFF") return;
        r.ReadInt32();
        if (new string(r.ReadChars(4)) != "WAVE") return;
        while (f.Position + 8 <= f.Length)
        {
            string id = new(r.ReadChars(4));
            int size = r.ReadInt32();
            long next = f.Position + size + (size & 1);
            if (id == "fmt ")
            {
                int tag = r.ReadUInt16();
                r.ReadUInt16(); r.ReadInt32(); r.ReadInt32(); r.ReadUInt16();
                info.BitsPerSample = r.ReadUInt16();
                int subTag = tag;
                if (tag == 0xFFFE && size >= 26)
                {
                    r.ReadUInt16(); r.ReadUInt16(); r.ReadInt32();   // cbSize, valid bits, channel mask
                    subTag = r.ReadUInt16();                          // first 2 bytes of the SubFormat GUID
                }
                info.IsFloat = tag == 3 || subTag == 3;
                return;
            }
            f.Position = next;
        }
    }

    /// <summary>Tape mode shortens/lengthens the song; pitch-only keeps its exact length.</summary>
    public static double OutputDuration(double duration, double cents, ShiftMode mode) =>
        mode == ShiftMode.Tape ? duration / CentsToRatio(cents) : duration;

    /// <summary>Nearest standard MP3 bitrate to the source (320k if unknown).</summary>
    public static int ChooseBitrate(int bitRate)
    {
        int[] standard = [128000, 160000, 192000, 256000, 320000];
        return bitRate <= 0 ? 320000 : standard.OrderBy(s => Math.Abs(s - bitRate)).First();
    }

    public static string ShiftTag(double cents, ShiftMode mode)
    {
        var s = SplitCents(cents);
        string tag = $"{s.Semis.ToString("+0;-0;0", Inv)} st";
        if (s.Fine != 0) tag += $" {s.Fine.ToString("+0.00;-0.00", Inv)}c";
        if (mode == ShiftMode.Tape) tag += " tape";
        return tag;
    }

    /// <summary>Name of the subfolder (beside each song) that processed songs go into by default.</summary>
    public const string TunedFolderName = "Tuned";

    /// <summary>"Music/song.mp3" -> "Music/Tuned/song (+2 st).mp3", or into outputFolder when one is given.</summary>
    public static string DefaultOutputPath(string src, double cents, ShiftMode mode, string? outputFolder = null)
    {
        string folder = string.IsNullOrWhiteSpace(outputFolder)
            ? Path.Combine(Path.GetDirectoryName(src) ?? "", TunedFolderName) : outputFolder;
        return Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(src)} ({ShiftTag(cents, mode)}){Path.GetExtension(src).ToLowerInvariant()}");
    }

    /// <summary>True for a "Tuned" output folder (skipped when searching a folder for songs).</summary>
    public static bool IsTunedFolder(string folder) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)).Equals(TunedFolderName, StringComparison.OrdinalIgnoreCase);

    public static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------ processing

    /// <summary>
    /// Build the processing chain for a song: shift (pitch or tape), optional EQ, exact length.
    /// openSource must return a fresh reader each call (pitch mode reads the song twice: study, then process).
    /// </summary>
    internal static (ISampleSource Source, long Frames, List<IDisposable> Disposables) BuildChain(
        Func<ISampleSource> openSource, long frames, double cents, ShiftMode mode, bool preserveFormants,
        EqualizerSettings? eq, CancellationToken cancel)
    {
        var owned = new List<IDisposable>();
        ISampleSource source;
        long outFrames = frames;
        if (Math.Abs(cents) < 0.000001)
            source = Track(openSource(), owned);
        else if (mode == ShiftMode.Tape)
        {
            var src = Track(openSource(), owned);
            double ratio = CentsToRatio(cents);
            source = new ResamplerSource(src, ratio, src.SampleRate);
            outFrames = (long)Math.Round(frames / ratio);
        }
        else
        {
            var shifter = new PitchShiftSource(openSource, CentsToRatio(cents), preserveFormants, cancel);
            owned.Add(shifter);
            source = shifter;
            outFrames = shifter.SourceFrames;      // exact length, counted while studying
        }
        if (eq != null && eq.IsActive()) source = new EqualizerSource(source, eq);
        return (new ExactLengthSource(source, outFrames), outFrames, owned);
    }

    private static ISampleSource Track(ISampleSource s, List<IDisposable> owned)
    {
        if (s is IDisposable d) owned.Add(d);
        return s;
    }

    /// <summary>Write the shifted song. progress receives 0..1. Throws on failure or cancel.</summary>
    public static void Export(string src, string dst, double cents, ShiftMode mode, AudioInfo info,
                              bool preserveFormants = false, Action<double>? progress = null,
                              CancellationToken cancel = default, EqualizerSettings? eq = null)
    {
        if (SamePath(src, dst)) throw new ArgumentException("Output file must be different from the input file.");
        var chain = BuildChain(() => OpenReader(src), info.Frames, cents, mode, preserveFormants, eq, cancel);
        try
        {
            var counted = new ProgressSource(chain.Source, chain.Frames, progress, cancel);
            string folder = Path.GetDirectoryName(Path.GetFullPath(dst))!;
            Directory.CreateDirectory(folder);                     // e.g. the "Tuned" folder
            string temp = Path.Combine(folder, $"~{Path.GetFileNameWithoutExtension(dst)}.partial{Path.GetExtension(dst)}");
            try
            {
                if (IsMp3Path(dst))
                {
                    WriteMp3(temp, counted, ChooseBitrate(info.BitRate));
                    CopyTags(src, temp, dst);
                    File.Delete(temp);
                }
                else
                {
                    WriteWav(temp, counted, info);
                    File.Move(temp, dst, overwrite: true);
                }
            }
            catch
            {
                TryDelete(temp);
                throw;
            }
        }
        finally
        {
            foreach (var d in chain.Disposables) d.Dispose();
        }
        progress?.Invoke(1.0);
    }

    /// <summary>Write WAV in the original's sample format (16-bit, 24-bit or float).</summary>
    internal static void WriteWav(string path, ISampleSource source, AudioInfo info)
    {
        int bits = info.IsFloat ? 32 : info.BitsPerSample >= 24 ? 24 : 16;
        int ch = source.Channels, bytesPerSample = bits / 8;
        using var f = File.Create(path);
        using var w = new BinaryWriter(f);
        w.Write("RIFF"u8); w.Write(0); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16);
        w.Write((short)(info.IsFloat ? 3 : 1)); w.Write((short)ch); w.Write(source.SampleRate);
        w.Write(source.SampleRate * ch * bytesPerSample); w.Write((short)(ch * bytesPerSample)); w.Write((short)bits);
        w.Write("data"u8); w.Write(0);
        var buf = new float[ChunkFrames * ch];
        var bytes = new byte[buf.Length * bytesPerSample];
        long dataBytes = 0;
        while (true)
        {
            int n = source.Read(buf, 0, buf.Length);
            if (n == 0) break;
            int o = 0;
            for (int i = 0; i < n; i++)
            {
                float s = buf[i];
                if (bits == 32)
                {
                    BitConverter.TryWriteBytes(bytes.AsSpan(o), s);
                    o += 4;
                    continue;
                }
                s = Math.Clamp(s, -1f, 1f);
                if (bits == 24)
                {
                    int v = (int)Math.Round(s * 8388607.0);
                    bytes[o++] = (byte)v; bytes[o++] = (byte)(v >> 8); bytes[o++] = (byte)(v >> 16);
                }
                else
                {
                    short v = (short)Math.Round(s * 32767.0);
                    bytes[o++] = (byte)v; bytes[o++] = (byte)(v >> 8);
                }
            }
            w.Write(bytes, 0, o);
            dataBytes += o;
        }
        if ((dataBytes & 1) != 0) w.Write((byte)0);
        w.Seek(4, SeekOrigin.Begin); w.Write((int)(f.Length - 8));
        w.Seek(40, SeekOrigin.Begin); w.Write((int)dataBytes);
    }

    private static readonly int[] LameRates = [8000, 11025, 12000, 16000, 22050, 24000, 32000, 44100, 48000];

    /// <summary>Encode MP3 with LAME (constant bitrate), lined up exactly with the original.</summary>
    internal static void WriteMp3(string path, ISampleSource source, int bitRate)
    {
        if (source.Channels > 2) source = new FirstTwoChannelsSource(source);
        if (!LameRates.Contains(source.SampleRate)) source = new ResamplerSource(source, source.SampleRate / 44100.0, 44100);
        // Encoding then decoding puts a short silence in front of the audio. Start that much later and add
        // the same amount of silence at the end, so the beat stays exactly where it was.
        int latency = Mp3Latency(source.SampleRate);
        if (latency > 0) source = new OffsetSource(source, latency, latency);
        EncodeMp3Raw(path, source, bitRate);
    }

    private static readonly Dictionary<int, int> latencyCache = [];

    /// <summary>How many frames an MP3 encode + decode delays the audio (measured once per sample rate).</summary>
    internal static int Mp3Latency(int sampleRate)
    {
        lock (latencyCache)
            if (latencyCache.TryGetValue(sampleRate, out int known)) return known;
        int pos = sampleRate / 10;
        var pulse = new float[sampleRate / 2];               // 0.5 s mono, one click at 0.1 s
        pulse[pos] = 0.9f;
        Directory.CreateDirectory(TempFolder);
        string probe = Path.Combine(TempFolder, $"latency_{Guid.NewGuid():N}.mp3");
        int latency;
        try
        {
            EncodeMp3Raw(probe, new ArraySource(pulse, sampleRate, 1), 192000);
            var decoded = DecodeMono(probe).Samples;
            int best = 0;
            for (int i = 1; i < decoded.Length; i++)
                if (Math.Abs(decoded[i]) > Math.Abs(decoded[best])) best = i;
            latency = Math.Clamp(best - pos, 0, pos);
        }
        finally
        {
            TryDelete(probe);
        }
        lock (latencyCache) latencyCache[sampleRate] = latency;
        return latency;
    }

    private static unsafe void EncodeMp3Raw(string path, ISampleSource source, int bitRate)
    {
        IntPtr enc;
        fixed (byte* p = Native.Utf8(path))
            enc = Native.tn_mp3_open(p, source.SampleRate, source.Channels, bitRate / 1000);
        if (enc == IntPtr.Zero) throw new IOException($"Could not start the MP3 encoder for {Path.GetFileName(path)}.");
        bool ok = false;
        try
        {
            var buf = new float[ChunkFrames * source.Channels];
            while (true)
            {
                int n = source.ReadFully(buf, 0, buf.Length);
                int frames = n / source.Channels;
                if (frames > 0)
                {
                    int r;
                    fixed (float* b = buf) r = Native.tn_mp3_write(enc, b, frames);
                    if (r != 0) throw new IOException($"The MP3 encoder failed ({r}).");
                }
                if (n < buf.Length) break;
            }
            ok = true;
        }
        finally
        {
            int r = Native.tn_mp3_close(enc);
            if (ok && r != 0) throw new IOException($"Could not finish the MP3 file ({r}).");
        }
    }

    /// <summary>Final MP3 = original ID3v2 tag (titles, cover art) + new audio + original ID3v1 tag.</summary>
    private static void CopyTags(string original, string encoded, string dst)
    {
        byte[] v2 = [], v1 = [];
        using (var f = File.OpenRead(original))
        {
            var head = new byte[10];
            if (f.Read(head, 0, 10) == 10 && head[0] == 'I' && head[1] == 'D' && head[2] == '3')
            {
                int total = 10 + Id3Size(head) + ((head[5] & 0x10) != 0 ? 10 : 0);
                if (total <= f.Length)
                {
                    v2 = new byte[total];
                    f.Position = 0;
                    f.ReadExactly(v2, 0, total);
                }
            }
            if (f.Length >= 128)
            {
                var tail = new byte[128];
                f.Position = f.Length - 128;
                f.ReadExactly(tail, 0, 128);
                if (tail[0] == 'T' && tail[1] == 'A' && tail[2] == 'G') v1 = tail;
            }
        }
        using var outFile = File.Create(dst);
        outFile.Write(v2);
        using (var enc = File.OpenRead(encoded)) enc.CopyTo(outFile);
        outFile.Write(v1);
    }

    // ------------------------------------------------------------ listening test (temp files)

    public static readonly string TempFolder = Path.Combine(Path.GetTempPath(), "mp3_tuner");

    /// <summary>Render a clip of the song, original and shifted, to temp WAVs for A/B listening.</summary>
    public static (string Original, string Shifted) RenderABClip(string src, AudioInfo info, double startSec, double lengthSec,
                                                                 ShiftSettings settings)
    {
        float[] clip;
        int rate, ch;
        using (var r = OpenReader(src))
        {
            r.SeekSeconds(Math.Max(0, startSec));
            rate = r.SampleRate;
            ch = r.Channels;
            int want = (int)(lengthSec * rate) * ch;
            clip = new float[want];
            int got = r.ReadFully(clip, 0, want);
            if (got < want) Array.Resize(ref clip, got);
        }
        return RenderPair(clip, rate, ch, settings, "ab");
    }

    /// <summary>A sung-note-like A4 tone, and the same tone run through the shift.</summary>
    public static (string Original, string Shifted) RenderToneTest(ShiftSettings settings, double seconds = 6)
    {
        const int rate = 44100;
        int frames = (int)(seconds * rate);
        var tone = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            double t = i / (double)rate;
            double v = 0.35 * Math.Sin(2 * Math.PI * 440 * t) + 0.12 * Math.Sin(2 * Math.PI * 880 * t) +
                       0.06 * Math.Sin(2 * Math.PI * 1320 * t);
            v *= Math.Min(1, t / 0.05) * Math.Min(1, (seconds - t) / 0.05);     // soft start/end
            tone[2 * i] = tone[2 * i + 1] = (float)v;
        }
        return RenderPair(tone, rate, 2, settings, "tone");
    }

    private static (string Original, string Shifted) RenderPair(float[] samples, int rate, int ch, ShiftSettings settings, string name)
    {
        Directory.CreateDirectory(TempFolder);
        string id = Guid.NewGuid().ToString("N")[..8];
        string a = Path.Combine(TempFolder, $"{name}_{id}_A.wav");
        string b = Path.Combine(TempFolder, $"{name}_{id}_B.wav");
        var floatInfo = new AudioInfo { IsFloat = true };
        WriteWav(a, new ArraySource(samples, rate, ch), floatInfo);
        var chain = BuildChain(() => new ArraySource(samples, rate, ch), samples.Length / ch, settings.Cents, settings.Mode,
                               settings.PreserveFormants, null, CancellationToken.None);
        try
        {
            WriteWav(b, chain.Source, floatInfo);
        }
        finally
        {
            foreach (var d in chain.Disposables) d.Dispose();
        }
        return (a, b);
    }

    public static void CleanTempFolder()
    {
        try
        {
            if (Directory.Exists(TempFolder)) Directory.Delete(TempFolder, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // ------------------------------------------------------------ waveform / analysis

    /// <summary>Decode a song to mono float samples at its own sample rate.</summary>
    public static (float[] Samples, int SampleRate) DecodeMono(string path)
    {
        using var r = OpenReader(path);
        int ch = r.Channels;
        var result = new List<float>((int)Math.Min(int.MaxValue, Math.Max(0, r.Frames)));
        var buf = new float[ChunkFrames * ch];
        while (true)
        {
            int n = r.Read(buf, 0, buf.Length);
            if (n == 0) break;
            for (int i = 0; i + ch <= n; i += ch)
            {
                float sum = 0;
                for (int c = 0; c < ch; c++) sum += buf[i + c];
                result.Add(sum / ch);
            }
        }
        return (result.ToArray(), r.SampleRate);
    }

    /// <summary>Min/max pairs for drawing a waveform: result[2*i] = min, result[2*i+1] = max.</summary>
    public static (float[] Peaks, double Duration) ReadPeaks(string path, int bins)
    {
        var peaks = new float[bins * 2];
        using var r = OpenReader(path);
        int ch = r.Channels;
        long total = Math.Max(1L, r.Frames);
        var buf = new float[ChunkFrames * ch];
        long frame = 0;
        while (true)
        {
            int n = r.Read(buf, 0, buf.Length);
            if (n == 0) break;
            for (int i = 0; i + ch <= n; i += ch)
            {
                float sum = 0;
                for (int c = 0; c < ch; c++) sum += buf[i + c];
                float v = sum / ch;
                int b = (int)Math.Min(bins - 1, frame * bins / total);
                if (v < peaks[2 * b]) peaks[2 * b] = v;
                if (v > peaks[2 * b + 1]) peaks[2 * b + 1] = v;
                frame++;
            }
        }
        return (peaks, frame / (double)r.SampleRate);
    }

    internal static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
