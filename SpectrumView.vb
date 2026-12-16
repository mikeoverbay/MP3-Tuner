' Live spectrum visualizer (FFT) with a note grid, so you can see where the pitch sits.

Public Class SpectrumView
    Inherits Control

    Private Const FftLength = 4096
    Private Const MinHz = 40.0, MaxHz = 8000.0
    Private Const FloorDb = -80.0

    Private levels As Double() = Array.Empty(Of Double)()   ' smoothed dB per pixel column
    Private peakText As String = ""

    Public Sub New()
        DoubleBuffered = True
        ResizeRedraw = True
        BackColor = Color.FromArgb(22, 24, 30)
        Font = New Font("Segoe UI", 8.5F)
    End Sub

    Private Function HzToX(hz As Double) As Single
        Return CSng(Math.Log(hz / MinHz) / Math.Log(MaxHz / MinHz) * (Width - 1))
    End Function

    Private Function XToHz(x As Double) As Double
        Return MinHz * Math.Pow(MaxHz / MinHz, x / Math.Max(1, Width - 1))
    End Function

    ''' <summary>Feed the latest samples (or Nothing when silent) ~25 times a second.</summary>
    Public Sub Feed(samples As Single(), sampleRate As Integer)
        If levels.Length <> Width Then levels = Enumerable.Repeat(FloorDb, Math.Max(0, Width)).ToArray()
        If samples Is Nothing OrElse samples.Length < FftLength Then
            For i = 0 To levels.Length - 1
                levels(i) = Math.Max(FloorDb, levels(i) - 3)    ' fall away when stopped
            Next
            peakText = ""
            Invalidate()
            Return
        End If

        Dim fftSize = FftLength * 2
        Dim mag = Dsp.MagnitudeSpectrum(samples, samples.Length - FftLength, FftLength, fftSize)
        Dim binHz = sampleRate / CDbl(fftSize)
        Dim norm = FftLength / 4.0                              ' full-scale sine with Hann window
        For x = 0 To levels.Length - 1
            Dim a = Math.Max(1, CInt(XToHz(x) / binHz)), b = Math.Max(a, CInt(XToHz(x + 1) / binHz))
            Dim m = 0.0
            For k = a To Math.Min(b, mag.Length - 1)
                m = Math.Max(m, mag(k))
            Next
            Dim db = Math.Max(FloorDb, 20 * Math.Log10(m / norm + 0.000000001))
            levels(x) = If(db > levels(x), db, Math.Max(db, levels(x) - 2.5))
        Next

        ' Loudest peak in the singing range, refined with parabolic interpolation.
        Dim lo = CInt(70 / binHz), hi = CInt(1500 / binHz), best = lo
        For k = lo To hi
            If mag(k) > mag(best) Then best = k
        Next
        If 20 * Math.Log10(mag(best) / norm + 0.000000001) > -50 Then
            Dim y0 = Math.Log(mag(best - 1) + 0.000000001), y1 = Math.Log(mag(best) + 0.000000001), y2 = Math.Log(mag(best + 1) + 0.000000001)
            Dim d = 0.5 * (y0 - y2) / (y0 - 2 * y1 + y2)
            Dim hz = (best + d) * binHz
            peakText = $"Loudest note: {Tuner.NoteName(hz)}  ({hz:F1} Hz)"
        Else
            peakText = ""
        End If
        Invalidate()
    End Sub

    Public Sub Clear()
        levels = Array.Empty(Of Double)()
        peakText = ""
        Invalidate()
    End Sub

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim g = e.Graphics
        g.Clear(BackColor)
        Dim plotH = Height - 18

        ' note grid: every C, plus A4
        Using p As New Pen(Color.FromArgb(45, 255, 255, 255))
            For octave = 1 To 8
                Dim hz = 440 * Math.Pow(2, (octave * 12 + 0 - 57) / 12.0)   ' C of this octave
                If hz < MinHz OrElse hz > MaxHz Then Continue For
                Dim x = HzToX(hz)
                g.DrawLine(p, x, 0, x, plotH)
                TextRenderer.DrawText(g, $"C{octave}", Font, New Point(CInt(x) + 2, plotH + 2), Color.Gray)
            Next
        End Using
        Using p As New Pen(Color.FromArgb(110, 255, 170, 0))
            Dim x = HzToX(440)
            g.DrawLine(p, x, 0, x, plotH)
            TextRenderer.DrawText(g, "A4", Font, New Point(CInt(x) + 2, 2), Color.Orange)
        End Using

        If levels.Length = Width AndAlso Width > 1 Then
            Dim pts As New List(Of PointF) From {New PointF(0, plotH)}
            For x = 0 To levels.Length - 1
                Dim y = CSng(plotH - (levels(x) - FloorDb) / -FloorDb * plotH)
                pts.Add(New PointF(x, y))
            Next
            pts.Add(New PointF(Width - 1, plotH))
            Using b As New Drawing2D.LinearGradientBrush(New Rectangle(0, 0, Width, Math.Max(1, plotH)),
                                                          Color.FromArgb(220, 80, 210, 255), Color.FromArgb(60, 40, 90, 200), 90.0F)
                g.FillPolygon(b, pts.ToArray())
            End Using
        End If

        TextRenderer.DrawText(g, "Spectrum", Font, New Point(6, 4), Color.White)
        If peakText <> "" Then
            Dim sz = TextRenderer.MeasureText(peakText, Font)
            TextRenderer.DrawText(g, peakText, Font, New Point(Width - sz.Width - 6, 4), Color.White)
        End If
    End Sub

End Class
