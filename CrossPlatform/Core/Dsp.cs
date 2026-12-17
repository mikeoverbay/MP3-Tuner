// FFT helpers shared by the spectrum visualizer and the accuracy self-test.

namespace Mp3Tuner.Core;

public static class Dsp
{
    /// <summary>In-place radix-2 FFT. Length must be a power of two.</summary>
    public static void Fft(double[] re, double[] im)
    {
        int n = re.Length;
        if (n != im.Length || (n & (n - 1)) != 0) throw new ArgumentException("FFT length must be a power of two.");
        for (int i = 1, j = 0; i < n; i++)               // bit-reversal permutation
        {
            int bit = n >> 1;
            while ((j & bit) != 0) { j ^= bit; bit >>= 1; }
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (int size = 2; size <= n; size <<= 1)        // butterflies
        {
            int half = size / 2;
            double ang = -2 * Math.PI / size;
            for (int k = 0; k < half; k++)
            {
                double wr = Math.Cos(ang * k), wi = Math.Sin(ang * k);
                for (int start = 0; start < n; start += size)
                {
                    int a = start + k, b = a + half;
                    double tr = re[b] * wr - im[b] * wi;
                    double ti = re[b] * wi + im[b] * wr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                }
            }
        }
    }

    public static int NextPowerOfTwo(int n)
    {
        int p = 1;
        while (p < n) p <<= 1;
        return p;
    }

    /// <summary>Hann-windowed magnitude spectrum, zero-padded to fftSize.</summary>
    public static double[] MagnitudeSpectrum(IList<float> x, int start, int count, int fftSize)
    {
        var re = new double[fftSize];
        var im = new double[fftSize];
        for (int i = 0; i < count; i++)
            re[i] = x[start + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (count - 1)));
        Fft(re, im);
        var mag = new double[fftSize / 2 + 1];
        for (int i = 0; i <= fftSize / 2; i++) mag[i] = Math.Sqrt(re[i] * re[i] + im[i] * im[i]);
        return mag;
    }

    /// <summary>
    /// Precise frequency of the strongest peak between loHz and hiHz:
    /// FFT to find the peak bin, then a fine DTFT scan around it for sub-bin accuracy.
    /// </summary>
    public static double PeakFrequency(float[] x, int start, int count, int sampleRate, double loHz, double hiHz) =>
        PeakWithPower(x, start, count, sampleRate, loHz, hiHz).Hz;

    public static (double Hz, double Power) PeakWithPower(float[] x, int start, int count, int sampleRate, double loHz, double hiHz)
    {
        int fftSize = NextPowerOfTwo(count * 4);
        var mag = MagnitudeSpectrum(x, start, count, fftSize);
        double binHz = sampleRate / (double)fftSize;
        int lo = Math.Max(1, (int)Math.Floor(loHz / binHz)), hi = Math.Min(mag.Length - 2, (int)Math.Ceiling(hiHz / binHz));
        int best = lo;
        for (int i = lo; i <= hi; i++) if (mag[i] > mag[best]) best = i;
        var w = new double[count];
        for (int i = 0; i < count; i++) w[i] = x[start + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (count - 1)));
        double f0 = best * binHz, power = 0, span = 1.5 * binHz;
        for (int pass = 1; pass <= 3; pass++)            // coarse -> fine
        {
            const int steps = 40;
            double bestF = f0, bestP = -1;
            for (int s = -steps; s <= steps; s++)
            {
                double f = f0 + span * s / steps;
                double p = DtftPower(w, f, sampleRate);
                if (p > bestP) { bestP = p; bestF = f; }
            }
            f0 = bestF;
            power = bestP;
            span /= steps / 2.0;
        }
        return (f0, power);
    }

    private static double DtftPower(double[] w, double f, int sampleRate)
    {
        double ang = -2 * Math.PI * f / sampleRate;
        double cr = Math.Cos(ang), ci = Math.Sin(ang);
        double zr = 1, zi = 0, ar = 0, ai = 0;
        for (int n = 0; n < w.Length; n++)
        {
            ar += w[n] * zr; ai += w[n] * zi;
            double t = zr * cr - zi * ci;
            zi = zr * ci + zi * cr;
            zr = t;
        }
        return ar * ar + ai * ai;
    }
}
