' FFT helpers shared by the spectrum visualizer and the accuracy self-test.

Public Module Dsp

    ''' <summary>In-place radix-2 FFT. Length must be a power of two.</summary>
    Public Sub Fft(re As Double(), im As Double())
        Dim n = re.Length
        If n <> im.Length OrElse (n And (n - 1)) <> 0 Then Throw New ArgumentException("FFT length must be a power of two.")
        ' bit-reversal permutation
        Dim j = 0
        For i = 1 To n - 1
            Dim bit = n >> 1
            While (j And bit) <> 0
                j = j Xor bit
                bit >>= 1
            End While
            j = j Xor bit
            If i < j Then
                Dim t = re(i) : re(i) = re(j) : re(j) = t
                t = im(i) : im(i) = im(j) : im(j) = t
            End If
        Next
        ' butterflies
        Dim size = 2
        While size <= n
            Dim half = size \ 2
            Dim ang = -2 * Math.PI / size
            For k = 0 To half - 1
                Dim wr = Math.Cos(ang * k), wi = Math.Sin(ang * k)
                For start = 0 To n - 1 Step size
                    Dim a = start + k, b = a + half
                    Dim tr = re(b) * wr - im(b) * wi
                    Dim ti = re(b) * wi + im(b) * wr
                    re(b) = re(a) - tr : im(b) = im(a) - ti
                    re(a) += tr : im(a) += ti
                Next
            Next
            size <<= 1
        End While
    End Sub

    Public Function NextPowerOfTwo(n As Integer) As Integer
        Dim p = 1
        While p < n
            p <<= 1
        End While
        Return p
    End Function

    ''' <summary>Hann-windowed magnitude spectrum, zero-padded to fftSize.</summary>
    Public Function MagnitudeSpectrum(x As IList(Of Single), start As Integer, count As Integer, fftSize As Integer) As Double()
        Dim re(fftSize - 1) As Double, im(fftSize - 1) As Double
        For i = 0 To count - 1
            Dim w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (count - 1))
            re(i) = x(start + i) * w
        Next
        Fft(re, im)
        Dim mag(fftSize \ 2) As Double
        For i = 0 To fftSize \ 2
            mag(i) = Math.Sqrt(re(i) * re(i) + im(i) * im(i))
        Next
        Return mag
    End Function

    ''' <summary>
    ''' Precise frequency of the strongest peak between loHz and hiHz:
    ''' FFT to find the peak bin, then a fine DTFT scan around it for sub-bin accuracy.
    ''' </summary>
    Public Function PeakFrequency(x As Single(), start As Integer, count As Integer, sampleRate As Integer,
                                  loHz As Double, hiHz As Double) As Double
        Return PeakWithPower(x, start, count, sampleRate, loHz, hiHz).Hz
    End Function

    ''' <summary>Like PeakFrequency, also returning the peak's strength (to compare harmonics).</summary>
    Public Function PeakWithPower(x As Single(), start As Integer, count As Integer, sampleRate As Integer,
                                  loHz As Double, hiHz As Double) As (Hz As Double, Power As Double)
        Dim fftSize = NextPowerOfTwo(count * 4)
        Dim mag = MagnitudeSpectrum(x, start, count, fftSize)
        Dim binHz = sampleRate / CDbl(fftSize)
        Dim lo = Math.Max(1, CInt(Math.Floor(loHz / binHz))), hi = Math.Min(mag.Length - 2, CInt(Math.Ceiling(hiHz / binHz)))
        Dim best = lo
        For i = lo To hi
            If mag(i) > mag(best) Then best = i
        Next
        ' windowed copy for the DTFT refinement
        Dim w(count - 1) As Double
        For i = 0 To count - 1
            w(i) = x(start + i) * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (count - 1)))
        Next
        Dim f0 = best * binHz, power = 0.0
        Dim span = 1.5 * binHz
        For pass = 1 To 3                         ' coarse -> fine
            Dim steps = 40
            Dim bestF = f0, bestP = -1.0
            For s = -steps To steps
                Dim f = f0 + span * s / steps
                Dim p = DtftPower(w, f, sampleRate)
                If p > bestP Then bestP = p : bestF = f
            Next
            f0 = bestF
            power = bestP
            span /= steps / 2.0
        Next
        Return (f0, power)
    End Function

    Private Function DtftPower(w As Double(), f As Double, sampleRate As Integer) As Double
        Dim ang = -2 * Math.PI * f / sampleRate
        Dim cr = Math.Cos(ang), ci = Math.Sin(ang)
        Dim zr = 1.0, zi = 0.0, ar = 0.0, ai = 0.0
        For n = 0 To w.Length - 1
            ar += w(n) * zr : ai += w(n) * zi
            Dim t = zr * cr - zi * ci
            zi = zr * ci + zi * cr
            zr = t
        Next
        Return ar * ar + ai * ai
    End Function

End Module
