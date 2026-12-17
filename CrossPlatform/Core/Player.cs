// Playback through miniaudio: a single file, or two same-length clips with instant A/B switching.
// Everything played goes through the live equalizer and a "tap" that feeds the spectrum view.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Mp3Tuner.Core;

public sealed unsafe class Player : IDisposable
{
    private sealed class Session
    {
        public IntPtr Device;
        public GCHandle Handle;
        public readonly List<AudioFileSource> Readers = [];
        public ABSource? AB;
        public TapSource Tap = null!;
        public double SongOffset;            // song time where playback started
        public string? LaneFile;             // which file the playhead belongs to (null for the tone test)
        public long FramesPlayed;            // written by the audio thread
        public volatile bool Ended;          // the source ran out
        public float[] Scratch = [];

        public void Fill(float* output, uint frames)
        {
            int ch = Tap.Channels, count = (int)frames * ch;
            if (Scratch.Length < count) Scratch = new float[count];
            int n = 0;
            if (!Ended)
            {
                try
                {
                    n = Tap.ReadFully(Scratch, 0, count);
                }
                catch
                {
                    n = 0;                   // a read error just ends playback
                }
                if (n < count) Ended = true;
            }
            new ReadOnlySpan<float>(Scratch, 0, n).CopyTo(new Span<float>(output, n));
            new Span<float>(output + n, count - n).Clear();
            Interlocked.Add(ref FramesPlayed, n / ch);
        }

        public void Dispose()
        {
            if (Device != IntPtr.Zero) Native.tn_player_close(Device);    // waits for the audio thread
            Device = IntPtr.Zero;
            if (Handle.IsAllocated) Handle.Free();
            foreach (var r in Readers) r.Dispose();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void FillCallback(float* output, uint frames, IntPtr user)
    {
        try
        {
            if (GCHandle.FromIntPtr(user).Target is Session s) s.Fill(output, frames);
        }
        catch
        {
            // never let an exception reach the audio thread
        }
    }

    private readonly EqualizerSettings eq;
    private Session? current;

    public Player(EqualizerSettings eq) => this.eq = eq;

    /// <summary>Index into ListOutputDevices(), or -1 for the system default device.</summary>
    public int DeviceIndex { get; set; } = -1;

    /// <summary>Active playback devices, in the order the system lists them.</summary>
    public static List<string> ListOutputDevices()
    {
        var list = new List<string>();
        try
        {
            int n = Native.tn_device_count();
            var buf = new byte[512];
            for (int i = 0; i < n; i++)
                fixed (byte* p = buf)
                {
                    Native.tn_device_name(i, p, buf.Length);
                    list.Add(Marshal.PtrToStringUTF8((IntPtr)p) ?? $"Device {i + 1}");
                }
        }
        catch (DllNotFoundException) { }
        return list;
    }

    public bool IsPlaying => current != null && !current.Ended;
    public bool IsAB => current?.AB != null;
    /// <summary>The file whose waveform lane the playhead should follow.</summary>
    public string? LaneFile => current?.LaneFile;

    public bool UseB
    {
        get => current?.AB?.UseB ?? false;
        set { if (current?.AB != null) current.AB.UseB = value; }
    }

    /// <summary>Seconds into the song (for A/B clips: clip start + elapsed). -1 when stopped.</summary>
    public double Position => current == null ? -1
        : current.SongOffset + Interlocked.Read(ref current.FramesPlayed) / (double)current.Tap.SampleRate;

    public int SampleRate => current?.Tap.SampleRate ?? 44100;

    /// <summary>Why playback last stopped by itself, if it was an error.</summary>
    public string? LastError { get; set; }

    /// <summary>
    /// Call from a UI timer: if the sound ran out, stop and return true (then the caller decides
    /// whether to loop or show "finished").
    /// </summary>
    public bool CheckFinished()
    {
        if (current == null || !current.Ended) return false;
        StopPlayback();
        return true;
    }

    public void PlayFile(string path, double startSec)
    {
        StopPlayback();
        var s = new Session { LaneFile = path };
        try
        {
            var r = new AudioFileSource(path);
            s.Readers.Add(r);
            startSec = Math.Clamp(startSec, 0, Math.Max(0, r.Duration.TotalSeconds - 0.05));
            r.SeekSeconds(startSec);
            s.SongOffset = startSec;
            Start(s, r);
        }
        catch
        {
            s.Dispose();
            throw;
        }
    }

    public void PlayAB(string fileA, string fileB, double clipStartInSong, string? laneFile, bool useB)
    {
        StopPlayback();
        var s = new Session { LaneFile = laneFile, SongOffset = clipStartInSong };
        try
        {
            var ra = new AudioFileSource(fileA);
            s.Readers.Add(ra);
            var rb = new AudioFileSource(fileB);
            s.Readers.Add(rb);
            s.AB = new ABSource(ra, rb) { UseB = useB };
            Start(s, s.AB);
        }
        catch
        {
            s.Dispose();
            throw;
        }
    }

    private void Start(Session s, ISampleSource source)
    {
        s.Tap = new TapSource(new EqualizerSource(source, eq));
        s.Handle = GCHandle.Alloc(s);
        s.Device = Native.tn_player_open(DeviceIndex, s.Tap.SampleRate, s.Tap.Channels, &FillCallback, GCHandle.ToIntPtr(s.Handle));
        if (s.Device == IntPtr.Zero && DeviceIndex >= 0)       // chosen device gone: use the default
            s.Device = Native.tn_player_open(-1, s.Tap.SampleRate, s.Tap.Channels, &FillCallback, GCHandle.ToIntPtr(s.Handle));
        if (s.Device == IntPtr.Zero) throw new InvalidOperationException("No sound output device is available.");
        if (Native.tn_player_start(s.Device) != 0) throw new InvalidOperationException("The sound device could not be started.");
        current = s;
    }

    public void StopPlayback()
    {
        var s = current;
        current = null;
        s?.Dispose();
    }

    /// <summary>The most recent mono samples heard (for the spectrum), or null.</summary>
    public float[]? RecentSamples(int count) => IsPlaying ? current!.Tap.Snapshot(count) : null;

    public void Dispose() => StopPlayback();
}

/// <summary>Reads two clips in lockstep and outputs one of them, so A/B switching is instant and in sync.</summary>
public sealed class ABSource : ISampleSource
{
    private readonly ISampleSource a, b;
    private float[] scratch = [];
    public volatile bool UseBField;
    public bool UseB { get => UseBField; set => UseBField = value; }

    public ABSource(ISampleSource a, ISampleSource b)
    {
        if (a.SampleRate != b.SampleRate || a.Channels != b.Channels)
            throw new ArgumentException("A and B clips must have the same format.");
        this.a = a;
        this.b = b;
    }

    public int SampleRate => a.SampleRate;
    public int Channels => a.Channels;

    public int Read(float[] buffer, int offset, int count)
    {
        if (scratch.Length < count) scratch = new float[count];
        int na = a.ReadFully(buffer, offset, count);
        int nb = b.ReadFully(scratch, 0, count);
        int n = Math.Max(na, nb);
        if (UseB)
        {
            Array.Copy(scratch, 0, buffer, offset, nb);
            Array.Clear(buffer, offset + nb, n - nb);
        }
        else Array.Clear(buffer, offset + na, n - na);
        return n;
    }
}

/// <summary>Passes audio through unchanged and keeps the latest mono samples for the spectrum view.</summary>
public sealed class TapSource(ISampleSource source) : ISampleSource
{
    private const int RingSize = 16384;
    private readonly float[] ring = new float[RingSize];
    private int writePos;
    private readonly object gate = new();
    public int SampleRate => source.SampleRate;
    public int Channels => source.Channels;

    public int Read(float[] buffer, int offset, int count)
    {
        int n = source.Read(buffer, offset, count), ch = source.Channels;
        lock (gate)
        {
            for (int i = 0; i + ch <= n; i += ch)
            {
                float sum = 0;
                for (int c = 0; c < ch; c++) sum += buffer[offset + i + c];
                ring[writePos] = sum / ch;
                writePos = (writePos + 1) % RingSize;
            }
        }
        return n;
    }

    public float[] Snapshot(int count)
    {
        count = Math.Min(count, RingSize);
        var result = new float[count];
        lock (gate)
        {
            int start = (writePos - count + RingSize) % RingSize;
            for (int i = 0; i < count; i++) result[i] = ring[(start + i) % RingSize];
        }
        return result;
    }
}
