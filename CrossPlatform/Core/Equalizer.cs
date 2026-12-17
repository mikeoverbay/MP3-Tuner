// 16-band graphic equalizer: the settings and the audio effect (used for playback and, optionally, processing).
// Same behaviour as the Windows version: raising a slider brings that band forward by turning
// everything else down by the biggest boost, so nothing clips.

namespace Mp3Tuner.Core;

public sealed class EqualizerSettings
{
    /// <summary>16 bands, 2/3 octave apart (ISO nominal centres).</summary>
    public static readonly double[] Frequencies =
        [20, 31.5, 50, 80, 125, 200, 315, 500, 800, 1250, 2000, 3150, 5000, 8000, 12500, 20000];
    public const double Q = 2.15;           // bandwidth of 2/3 octave
    public const double MaxGainDb = 12;

    public static readonly Dictionary<string, double[]> Presets = new()
    {
        ["Flat"] = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
        ["Bass boost"] = [6, 6, 5, 4, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
        ["Vocal presence"] = [-2, -2, -1, 0, 0, 0, 1, 2, 3, 4, 4, 3, 2, 0, 0, 0],
        ["Reduce vocals"] = [0, 0, 0, 0, 0, -2, -5, -7, -8, -8, -7, -5, -2, 0, 0, 0],
        ["Treble boost"] = [0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 6],
    };

    private readonly double[] gains = new double[16];
    private bool enabled = true;
    private int version;

    /// <summary>Raised on the UI thread whenever a setting changes.</summary>
    public event EventHandler? Changed;

    /// <summary>Bake the EQ into processed files as well as playback.</summary>
    public bool ApplyWhenProcessing { get; set; }

    public int Version => Volatile.Read(ref version);

    public bool Enabled
    {
        get => enabled;
        set { enabled = value; Bump(); }
    }

    public double Gain(int band) => gains[band];

    public void SetGain(int band, double db)
    {
        gains[band] = Math.Clamp(db, -MaxGainDb, MaxGainDb);
        Bump();
    }

    public void LoadPreset(double[] values)
    {
        for (int i = 0; i < 16; i++) gains[i] = values[i];
        Bump();
    }

    /// <summary>A frozen copy, so a batch run isn't affected by EQ changes made while it runs.</summary>
    public EqualizerSettings Snapshot()
    {
        var c = new EqualizerSettings { ApplyWhenProcessing = ApplyWhenProcessing, enabled = enabled };
        Array.Copy(gains, c.gains, 16);
        return c;
    }

    public bool IsActive() => enabled && gains.Any(g => g != 0);

    /// <summary>Pull the overall level down by the biggest boost so boosted bands don't clip.</summary>
    public double HeadroomDb() => Math.Max(0, gains.Max());

    private void Bump()
    {
        Interlocked.Increment(ref version);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>RBJ "cookbook" peaking filter, direct form I (same maths as NAudio's BiQuadFilter).</summary>
internal sealed class BiQuad
{
    private double a0, a1, a2, a3, a4;
    private double x1, x2, y1, y2;

    public void SetPeaking(double sampleRate, double centre, double q, double dbGain)
    {
        double w0 = 2 * Math.PI * centre / sampleRate;
        double cos = Math.Cos(w0), alpha = Math.Sin(w0) / (2 * q);
        double a = Math.Pow(10, dbGain / 40);
        double b0 = 1 + alpha * a, b1 = -2 * cos, b2 = 1 - alpha * a;
        double c0 = 1 + alpha / a, c1 = -2 * cos, c2 = 1 - alpha / a;
        a0 = b0 / c0; a1 = b1 / c0; a2 = b2 / c0; a3 = c1 / c0; a4 = c2 / c0;   // keeps x/y state
    }

    public float Transform(float x)
    {
        double y = a0 * x + a1 * x1 + a2 * x2 - a3 * y1 - a4 * y2;
        x2 = x1; x1 = x;
        y2 = y1; y1 = y;
        return (float)y;
    }
}

/// <summary>Live EQ: one peaking filter per band per channel.</summary>
public sealed class EqualizerSource : ISampleSource
{
    private readonly ISampleSource source;
    private readonly EqualizerSettings settings;
    private readonly BiQuad[,] filters;
    private readonly List<int> activeBands = [];
    private int builtVersion = -1;
    private bool enabled;
    private float level = 1;

    public EqualizerSource(ISampleSource source, EqualizerSettings settings)
    {
        this.source = source;
        this.settings = settings;
        filters = new BiQuad[source.Channels, 16];
        for (int ch = 0; ch < source.Channels; ch++)
            for (int b = 0; b < 16; b++)
            {
                filters[ch, b] = new BiQuad();
                filters[ch, b].SetPeaking(source.SampleRate, Math.Min(EqualizerSettings.Frequencies[b], source.SampleRate * 0.45),
                                          EqualizerSettings.Q, 0);
            }
    }

    public int SampleRate => source.SampleRate;
    public int Channels => source.Channels;

    private void Refresh()
    {
        builtVersion = settings.Version;
        enabled = settings.IsActive();
        level = (float)Math.Pow(10, -settings.HeadroomDb() / 20);
        activeBands.Clear();
        int sr = source.SampleRate;
        for (int b = 0; b < 16; b++)
        {
            double f = EqualizerSettings.Frequencies[b];
            if (settings.Gain(b) != 0 && f < sr * 0.45) activeBands.Add(b);
            for (int ch = 0; ch < source.Channels; ch++)
                filters[ch, b].SetPeaking(sr, Math.Min(f, sr * 0.45), EqualizerSettings.Q, settings.Gain(b));
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int n = source.Read(buffer, offset, count);
        if (settings.Version != builtVersion) Refresh();
        if (!enabled) return n;
        int channels = source.Channels;
        for (int i = 0; i < n; i++)
        {
            int ch = i % channels;
            float s = buffer[offset + i];
            foreach (int b in activeBands) s = filters[ch, b].Transform(s);
            buffer[offset + i] = s * level;
        }
        return n;
    }
}
