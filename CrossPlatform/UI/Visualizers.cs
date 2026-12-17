// Waveform (one lane per file, playhead, click-to-jump) and live spectrum (FFT with a note grid).

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Mp3Tuner.Core;

namespace Mp3Tuner.UI;

internal static class Draw
{
    public static readonly Typeface Face = new(FontFamily.Default);

    public static FormattedText Text(string s, Color c, double size = 11.5) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size, new SolidColorBrush(c));

    public static string FormatTime(double seconds)
    {
        int s = Math.Max(0, (int)Math.Floor(seconds));
        return $"{s / 60}:{s % 60:00}";
    }
}

public sealed class WaveformView : Control
{
    public sealed class Lane
    {
        public string Title { get; init; } = "";
        public string FilePath { get; init; } = "";
        public float[] Peaks { get; init; } = [];        // min/max pairs from Tuner.ReadPeaks
        public double Duration { get; init; }
        public Color Color { get; init; }
    }

    public List<Lane> Lanes { get; } = [];
    /// <summary>Text shown when there is nothing to draw ("Loading…" etc.).</summary>
    public string? Message { get; set; } = "Select a song to see its waveform";
    /// <summary>Where Play will start (seconds).</summary>
    public double CursorTime { get; set; }
    /// <summary>Live playhead: which lane and where (-1 = not playing).</summary>
    public int PlayLane { get; set; } = -1;
    public double PlayTime { get; set; } = -1;
    /// <summary>Shaded region, used to show the A/B clip.</summary>
    public double HighlightStart { get; set; } = -1;
    public double HighlightLength { get; set; }

    /// <summary>The user clicked a lane at a time position.</summary>
    public event Action<int, double>? SeekRequested;

    private const double AxisHeight = 20;

    public WaveformView()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
        ClipToBounds = true;
    }

    private double MaxDuration => Lanes.Count == 0 ? 0 : Lanes.Max(l => l.Duration);
    private double W => Bounds.Width;
    private double H => Bounds.Height;

    private double TimeToX(double t)
    {
        double d = MaxDuration;
        return d <= 0 ? 0 : t / d * (W - 1);
    }

    private Rect LaneRect(int i)
    {
        double h = Math.Floor((H - AxisHeight) / Math.Max(1, Lanes.Count));
        return new Rect(0, i * h, W, h);
    }

    public override void Render(DrawingContext g)
    {
        g.FillRectangle(new SolidColorBrush(Palette.VisualBack), new Rect(Bounds.Size));
        if (Lanes.Count == 0)
        {
            var t = Draw.Text(Message ?? "", Colors.Gray, 13);
            g.DrawText(t, new Point((W - t.Width) / 2, (H - t.Height) / 2));
            return;
        }
        if (HighlightStart >= 0 && HighlightLength > 0)       // A/B clip region
        {
            double x1 = TimeToX(HighlightStart), x2 = TimeToX(HighlightStart + HighlightLength);
            g.FillRectangle(new SolidColorBrush(Color.FromArgb(40, 255, 200, 0)), new Rect(x1, 0, Math.Max(2, x2 - x1), H - AxisHeight));
        }
        for (int i = 0; i < Lanes.Count; i++) DrawLane(g, Lanes[i], LaneRect(i));
        DrawAxis(g);

        double cx = TimeToX(CursorTime);                      // cursor (where Play starts)
        g.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(160, 255, 255, 255)), 1, new DashStyle([4, 3], 0)),
                   new Point(cx, 0), new Point(cx, H - AxisHeight));
        if (PlayLane >= 0 && PlayLane < Lanes.Count && PlayTime >= 0)    // playhead
        {
            var r = LaneRect(PlayLane);
            double x = TimeToX(PlayTime);
            g.DrawLine(new Pen(Brushes.OrangeRed, 2), new Point(x, r.Top), new Point(x, r.Bottom));
        }
    }

    private void DrawLane(DrawingContext g, Lane lane, Rect r)
    {
        double mid = r.Top + r.Height / 2, half = r.Height / 2 - 4;
        var grid = new Pen(new SolidColorBrush(Color.FromArgb(50, 255, 255, 255)), 1);
        g.DrawLine(grid, new Point(0, mid), new Point(r.Width, mid));
        g.DrawLine(grid, new Point(0, r.Bottom - 0.5), new Point(r.Width, r.Bottom - 0.5));
        int bins = lane.Peaks.Length / 2;
        int laneWidth = (int)TimeToX(lane.Duration);
        if (bins > 0 && laneWidth > 0)
        {
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                for (int x = 0; x < laneWidth; x++)
                {
                    int a = (int)((long)x * bins / laneWidth);
                    int b = Math.Max(a + 1, (int)((long)(x + 1) * bins / laneWidth));
                    float lo = 0, hi = 0;
                    for (int k = a; k < Math.Min(b, bins); k++)
                    {
                        lo = Math.Min(lo, lane.Peaks[2 * k]);
                        hi = Math.Max(hi, lane.Peaks[2 * k + 1]);
                    }
                    ctx.BeginFigure(new Point(x + 0.5, mid - hi * half), false);
                    ctx.LineTo(new Point(x + 0.5, mid - lo * half + 1));
                    ctx.EndFigure(false);
                }
            }
            g.DrawGeometry(null, new Pen(new SolidColorBrush(lane.Color), 1), geo);
        }
        g.DrawText(Draw.Text(lane.Title, Colors.White), new Point(6, r.Top + 4));
    }

    private void DrawAxis(DrawingContext g)
    {
        double d = MaxDuration;
        if (d <= 0) return;
        int[] steps = [1, 2, 5, 10, 15, 30, 60, 120, 300, 600];
        int stepSec = steps.FirstOrDefault(s => d / s <= Math.Max(2, (int)W / 90), 600);
        double y = H - AxisHeight;
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), 1);
        for (int t = 0; t <= (int)d; t += stepSec)
        {
            double x = TimeToX(t);
            g.DrawLine(pen, new Point(x, y), new Point(x, y + 4));
            g.DrawText(Draw.Text(Draw.FormatTime(t), Colors.Gray), new Point(x + 2, y + 3));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = e.GetCurrentPoint(this);
        if (!p.Properties.IsLeftButtonPressed || Lanes.Count == 0 || p.Position.Y >= H - AxisHeight) return;
        int lane = Math.Min(Lanes.Count - 1, (int)(p.Position.Y / Math.Max(1, Math.Floor((H - AxisHeight) / Lanes.Count))));
        double t = Math.Clamp(p.Position.X / Math.Max(1, W - 1) * MaxDuration, 0, Lanes[lane].Duration);
        SeekRequested?.Invoke(lane, t);
    }
}

public sealed class SpectrumView : Control
{
    private const int FftLength = 4096;
    private const double MinHz = 40, MaxHz = 8000, FloorDb = -80;
    private double[] levels = [];          // smoothed dB per pixel column
    private string peakText = "";

    public SpectrumView() => ClipToBounds = true;

    private int Columns => Math.Max(0, (int)Bounds.Width);
    private double HzToX(double hz) => Math.Log(hz / MinHz) / Math.Log(MaxHz / MinHz) * (Bounds.Width - 1);
    private double XToHz(double x) => MinHz * Math.Pow(MaxHz / MinHz, x / Math.Max(1, Bounds.Width - 1));

    /// <summary>Feed the latest samples (or null when silent) ~25 times a second.</summary>
    public void Feed(float[]? samples, int sampleRate)
    {
        if (levels.Length != Columns) levels = Enumerable.Repeat(FloorDb, Columns).ToArray();
        if (samples == null || samples.Length < FftLength)
        {
            bool changed = false;
            for (int i = 0; i < levels.Length; i++)
            {
                double v = Math.Max(FloorDb, levels[i] - 3);     // fall away when stopped
                changed |= v != levels[i];
                levels[i] = v;
            }
            if (changed || peakText != "") { peakText = ""; InvalidateVisual(); }
            return;
        }
        int fftSize = FftLength * 2;
        var mag = Dsp.MagnitudeSpectrum(samples, samples.Length - FftLength, FftLength, fftSize);
        double binHz = sampleRate / (double)fftSize, norm = FftLength / 4.0;   // full-scale sine with Hann window
        for (int x = 0; x < levels.Length; x++)
        {
            int a = Math.Max(1, (int)(XToHz(x) / binHz)), b = Math.Max(a, (int)(XToHz(x + 1) / binHz));
            double m = 0;
            for (int k = a; k <= Math.Min(b, mag.Length - 1); k++) m = Math.Max(m, mag[k]);
            double db = Math.Max(FloorDb, 20 * Math.Log10(m / norm + 1e-9));
            levels[x] = db > levels[x] ? db : Math.Max(db, levels[x] - 2.5);
        }
        // Loudest peak in the singing range, refined with parabolic interpolation.
        int lo = (int)(70 / binHz), hi = (int)(1500 / binHz), best = lo;
        for (int k = lo; k <= hi; k++) if (mag[k] > mag[best]) best = k;
        if (20 * Math.Log10(mag[best] / norm + 1e-9) > -50)
        {
            double y0 = Math.Log(mag[best - 1] + 1e-9), y1 = Math.Log(mag[best] + 1e-9), y2 = Math.Log(mag[best + 1] + 1e-9);
            double d = 0.5 * (y0 - y2) / (y0 - 2 * y1 + y2);
            double hz = (best + d) * binHz;
            peakText = $"Loudest note: {Tuner.NoteName(hz)}  ({hz:F1} Hz)";
        }
        else peakText = "";
        InvalidateVisual();
    }

    public void Clear()
    {
        levels = [];
        peakText = "";
        InvalidateVisual();
    }

    public override void Render(DrawingContext g)
    {
        double w = Bounds.Width, plotH = Bounds.Height - 18;
        g.FillRectangle(new SolidColorBrush(Palette.VisualBack), new Rect(Bounds.Size));
        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)), 1);
        for (int octave = 1; octave <= 8; octave++)          // note grid: every C, plus A4
        {
            double hz = 440 * Math.Pow(2, (octave * 12 - 57) / 12.0);
            if (hz < MinHz || hz > MaxHz) continue;
            double x = HzToX(hz);
            g.DrawLine(gridPen, new Point(x, 0), new Point(x, plotH));
            g.DrawText(Draw.Text($"C{octave}", Colors.Gray), new Point(x + 2, plotH + 2));
        }
        double ax = HzToX(440);
        g.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(110, 255, 170, 0)), 1), new Point(ax, 0), new Point(ax, plotH));
        g.DrawText(Draw.Text("A4", Colors.Orange), new Point(ax + 2, 2));

        if (levels.Length == Columns && w > 1 && plotH > 1)
        {
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(0, plotH), true);
                for (int x = 0; x < levels.Length; x++)
                    ctx.LineTo(new Point(x, plotH - (levels[x] - FloorDb) / -FloorDb * plotH));
                ctx.LineTo(new Point(w - 1, plotH));
                ctx.EndFigure(true);
            }
            var fill = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.FromArgb(220, 80, 210, 255), 0), new GradientStop(Color.FromArgb(60, 40, 90, 200), 1) },
            };
            g.DrawGeometry(fill, null, geo);
        }
        g.DrawText(Draw.Text("Spectrum", Colors.White), new Point(6, 4));
        if (peakText != "")
        {
            var t = Draw.Text(peakText, Colors.White);
            g.DrawText(t, new Point(w - t.Width - 6, 4));
        }
    }
}
