// Audio pipeline pieces: everything is interleaved 32-bit float, pulled through ISampleSource.Read.

namespace Mp3Tuner.Core;

/// <summary>A stream of interleaved float samples (like NAudio's ISampleProvider).</summary>
public interface ISampleSource
{
    int SampleRate { get; }
    int Channels { get; }
    /// <summary>Fills up to count samples (not frames). Returns samples written; 0 = end.</summary>
    int Read(float[] buffer, int offset, int count);
}

internal static class SourceExtensions
{
    /// <summary>Read until count samples or the end.</summary>
    public static int ReadFully(this ISampleSource s, float[] buffer, int offset, int count)
    {
        int got = 0;
        while (got < count)
        {
            int n = s.Read(buffer, offset + got, count - got);
            if (n == 0) break;
            got += n;
        }
        return got;
    }
}

/// <summary>An MP3/WAV/FLAC file decoded by miniaudio, at its own sample rate and channel count.</summary>
public sealed unsafe class AudioFileSource : ISampleSource, IDisposable
{
    private IntPtr decoder;
    public int SampleRate { get; }
    public int Channels { get; }
    /// <summary>Length in frames (samples per channel).</summary>
    public long Frames { get; }

    public AudioFileSource(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("File not found.", path);
        int ch, rate;
        long frames;
        fixed (byte* p = Native.Utf8(path))
            decoder = Native.tn_decoder_open(p, out ch, out rate, out frames);
        if (decoder == IntPtr.Zero)
            throw new InvalidDataException($"Could not read {System.IO.Path.GetFileName(path)}: not a supported MP3 or WAV file.");
        Channels = ch;
        SampleRate = rate;
        Frames = frames;
    }

    public TimeSpan Duration => TimeSpan.FromSeconds(Frames / (double)SampleRate);

    public void SeekSeconds(double seconds)
    {
        long frame = Math.Clamp((long)(seconds * SampleRate), 0, Math.Max(0, Frames));
        Native.tn_decoder_seek(decoder, frame);
    }

    public int Read(float[] buffer, int offset, int count)
    {
        if (decoder == IntPtr.Zero) return 0;
        int frames = count / Channels;
        if (frames == 0) return 0;
        fixed (float* p = &buffer[offset])
            return (int)Native.tn_decoder_read(decoder, p, frames) * Channels;
    }

    public void Dispose()
    {
        if (decoder != IntPtr.Zero) Native.tn_decoder_close(decoder);
        decoder = IntPtr.Zero;
    }
}

/// <summary>Plays back an in-memory interleaved float array.</summary>
public sealed class ArraySource : ISampleSource
{
    private readonly float[] samples;
    private int position;
    public int SampleRate { get; }
    public int Channels { get; }

    public ArraySource(float[] samples, int sampleRate, int channels)
    {
        this.samples = samples;
        SampleRate = sampleRate;
        Channels = channels;
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int n = Math.Min(count, samples.Length - position);
        Array.Copy(samples, position, buffer, offset, n);
        position += n;
        return n;
    }
}

/// <summary>Pads with silence or cuts so the output is exactly the expected number of frames.</summary>
public sealed class ExactLengthSource(ISampleSource source, long frames) : ISampleSource
{
    private long remaining = frames * source.Channels;
    private bool sourceDone;
    public int SampleRate => source.SampleRate;
    public int Channels => source.Channels;

    public int Read(float[] buffer, int offset, int count)
    {
        int want = (int)Math.Min(count, remaining);
        if (want <= 0) return 0;
        int got = 0;
        while (got < want && !sourceDone)
        {
            int n = source.Read(buffer, offset + got, want - got);
            if (n == 0) sourceDone = true;
            got += n;
        }
        Array.Clear(buffer, offset + got, want - got);
        remaining -= want;
        return want;
    }
}

/// <summary>Skips frames at the start and adds the same amount of silence at the end.</summary>
public sealed class OffsetSource(ISampleSource source, int skipFrames, int leadOutFrames) : ISampleSource
{
    private int toSkip = skipFrames * source.Channels;
    private int leadOut = leadOutFrames * source.Channels;
    private bool sourceDone;
    public int SampleRate => source.SampleRate;
    public int Channels => source.Channels;

    public int Read(float[] buffer, int offset, int count)
    {
        while (toSkip > 0)
        {
            int n = source.Read(buffer, offset, Math.Min(count, toSkip));
            if (n == 0) { toSkip = 0; sourceDone = true; break; }
            toSkip -= n;
        }
        if (!sourceDone)
        {
            int n = source.Read(buffer, offset, count);
            if (n > 0) return n;
            sourceDone = true;
        }
        int pad = Math.Min(count, leadOut);
        Array.Clear(buffer, offset, pad);
        leadOut -= pad;
        return pad;
    }
}

/// <summary>Counts samples going to the writer for the progress bar, and stops on Cancel.</summary>
public sealed class ProgressSource(ISampleSource source, long frames, Action<double>? progress, CancellationToken cancel) : ISampleSource
{
    private readonly long total = Math.Max(1, frames * source.Channels);
    private long done;
    private double lastReport = -1;
    public int SampleRate => source.SampleRate;
    public int Channels => source.Channels;

    public int Read(float[] buffer, int offset, int count)
    {
        cancel.ThrowIfCancellationRequested();
        int n = source.Read(buffer, offset, count);
        done += n;
        double f = Math.Min(1.0, done / (double)total);
        if (progress != null && f - lastReport >= 0.005)
        {
            lastReport = f;
            progress(f);
        }
        return n;
    }
}

/// <summary>Takes the first two channels of a multichannel source (MP3 holds at most stereo).</summary>
public sealed class FirstTwoChannelsSource(ISampleSource source) : ISampleSource
{
    private float[] scratch = [];
    public int SampleRate => source.SampleRate;
    public int Channels => 2;

    public int Read(float[] buffer, int offset, int count)
    {
        int frames = count / 2, ch = source.Channels;
        if (scratch.Length < frames * ch) scratch = new float[frames * ch];
        int n = source.ReadFully(scratch, 0, frames * ch) / ch;
        for (int i = 0; i < n; i++)
        {
            buffer[offset + 2 * i] = scratch[i * ch];
            buffer[offset + 2 * i + 1] = scratch[i * ch + 1];
        }
        return n * 2;
    }
}

/// <summary>
/// Windowed-sinc (Kaiser) resampler. Each output frame n reads the input at position n * step.
///   Tape mode:   step = pitch ratio, output labelled at the original rate (speed and pitch change together).
///   Rate change: step = inRate / outRate.
/// Anti-aliasing low-pass at min(1, 1/step) of Nyquist; about 120 dB stop band.
/// </summary>
public sealed class ResamplerSource : ISampleSource
{
    private const int ZeroCrossings = 24;       // filter half-length, in zero crossings
    private const int Phases = 512;             // table resolution per zero crossing
    private static readonly float[] Table = BuildTable();

    private readonly ISampleSource source;
    private readonly double step, cutoff;
    private readonly int half;                  // half-length in input frames
    private readonly int ch;
    private float[] window = [];                // input frames [windowStart, windowStart + windowFrames)
    private long windowStart;
    private int windowFrames;
    private bool sourceDone;
    private long outFrame;
    private float[] readBuf = [];
    public int SampleRate { get; }
    public int Channels => ch;

    public ResamplerSource(ISampleSource source, double step, int outputRate)
    {
        this.source = source;
        this.step = step;
        ch = source.Channels;
        SampleRate = outputRate;
        cutoff = Math.Min(1.0, 1.0 / step);
        half = (int)Math.Ceiling(ZeroCrossings / cutoff) + 1;
    }

    private static float[] BuildTable()
    {
        // sinc(x) * kaiser(x / ZeroCrossings), sampled at x = i / Phases for x in [0, ZeroCrossings]
        const double beta = 12.0;
        int n = ZeroCrossings * Phases + 2;
        var t = new float[n];
        double i0b = BesselI0(beta);
        for (int i = 0; i < n; i++)
        {
            double x = i / (double)Phases;
            double sinc = x == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);
            double r = x / ZeroCrossings;
            double w = r >= 1 ? 0 : BesselI0(beta * Math.Sqrt(1 - r * r)) / i0b;
            t[i] = (float)(sinc * w);
        }
        return t;
    }

    private static double BesselI0(double x)
    {
        double sum = 1, term = 1, y = x * x / 4;
        for (int k = 1; k < 50; k++)
        {
            term *= y / (k * k);
            sum += term;
            if (term < 1e-12 * sum) break;
        }
        return sum;
    }

    private static float Kernel(double x)        // x in "zero crossings"
    {
        x = Math.Abs(x);
        if (x >= ZeroCrossings) return 0;
        double pos = x * Phases;
        int i = (int)pos;
        double frac = pos - i;
        return (float)(Table[i] + (Table[i + 1] - Table[i]) * frac);
    }

    private long inputEnd = long.MaxValue;      // number of real input frames, once the source has ended
    private double[] weights = [];

    /// <summary>Make sure input frames [firstNeeded, lastNeeded] are in the window (silence past the end).</summary>
    private void Fill(long firstNeeded, long lastNeeded)
    {
        long drop = Math.Clamp(firstNeeded - windowStart, 0, windowFrames);      // no longer needed
        if (drop > 0)
        {
            Array.Copy(window, (int)drop * ch, window, 0, (windowFrames - (int)drop) * ch);
            windowFrames -= (int)drop;
            windowStart += drop;
        }
        int need = (int)(lastNeeded - windowStart + 1);
        while (windowFrames < need)
        {
            int want = Math.Max(need - windowFrames, 4096);
            if (window.Length < (windowFrames + want) * ch) Array.Resize(ref window, (windowFrames + want) * ch * 2);
            int got = 0;
            if (!sourceDone)
            {
                if (readBuf.Length < want * ch) readBuf = new float[want * ch];
                got = source.ReadFully(readBuf, 0, want * ch) / ch;
                Array.Copy(readBuf, 0, window, windowFrames * ch, got * ch);
                if (got < want)
                {
                    sourceDone = true;
                    inputEnd = windowStart + windowFrames + got;
                }
            }
            Array.Clear(window, (windowFrames + got) * ch, (want - got) * ch);  // past the end: silence
            windowFrames += want;
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int frames = count / ch, written = 0;
        if (weights.Length < 2 * half + 1) weights = new double[2 * half + 1];
        for (int f = 0; f < frames; f++)
        {
            double t = outFrame * step;                 // input position of this output frame
            long centre = (long)Math.Floor(t);
            long first = Math.Max(0, centre - half + 1), last = centre + half;
            Fill(first, last);
            if (t >= inputEnd) break;                   // past the last real input frame: done
            int taps = (int)(last - first + 1);
            for (int k = 0; k < taps; k++) weights[k] = Kernel((t - (first + k)) * cutoff) * cutoff;
            int baseIndex = (int)(first - windowStart) * ch;
            for (int c = 0; c < ch; c++)
            {
                double acc = 0;
                int idx = baseIndex + c;
                for (int k = 0; k < taps; k++, idx += ch) acc += weights[k] * window[idx];
                buffer[offset + written + c] = (float)acc;
            }
            written += ch;
            outFrame++;
        }
        return written;
    }
}
