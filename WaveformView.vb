' Waveform visualizer: one lane per file (original, shifted), a playhead, and click-to-jump.

Public Class WaveformView
    Inherits Control

    Public Class Lane
        Public Property Title As String
        Public Property FilePath As String
        Public Property Peaks As Single()       ' min/max pairs from Tuner.ReadPeaks
        Public Property Duration As Double
        Public Property Color As Color
    End Class

    Public ReadOnly Property Lanes As New List(Of Lane)

    ' Runtime-only state: hidden from the Visual Studio designer.
    Private Const Hidden As ComponentModel.DesignerSerializationVisibility = ComponentModel.DesignerSerializationVisibility.Hidden

    ''' <summary>Text shown when there is nothing to draw ("Loading…" etc.).</summary>
    <ComponentModel.DesignerSerializationVisibility(Hidden)>
    Public Property Message As String = "Select a song to see its waveform"

    ''' <summary>Where Play will start (seconds).</summary>
    <ComponentModel.DesignerSerializationVisibility(Hidden)>
    Public Property CursorTime As Double

    ''' <summary>Live playhead: which lane and where (-1 = not playing).</summary>
    <ComponentModel.DesignerSerializationVisibility(Hidden)>
    Public Property PlayLane As Integer = -1
    <ComponentModel.DesignerSerializationVisibility(Hidden)>
    Public Property PlayTime As Double = -1

    ''' <summary>Shaded region, used to show the A/B clip.</summary>
    <ComponentModel.DesignerSerializationVisibility(Hidden)>
    Public Property HighlightStart As Double = -1
    <ComponentModel.DesignerSerializationVisibility(Hidden)>
    Public Property HighlightLength As Double

    ''' <summary>The user clicked a lane at a time position.</summary>
    Public Event SeekRequested(lane As Integer, seconds As Double)

    Private Const AxisHeight = 20

    Public Sub New()
        DoubleBuffered = True
        ResizeRedraw = True
        BackColor = Color.FromArgb(22, 24, 30)
        ForeColor = Color.Gainsboro
        Font = New Font("Segoe UI", 8.5F)
        Cursor = Cursors.Hand
    End Sub

    Private ReadOnly Property MaxDuration As Double
        Get
            Return If(Lanes.Count = 0, 0, Lanes.Max(Function(l) l.Duration))
        End Get
    End Property

    Private Function TimeToX(t As Double) As Single
        Dim d = MaxDuration
        Return If(d <= 0, 0, CSng(t / d * (Width - 1)))
    End Function

    Private Function LaneRect(i As Integer) As Rectangle
        Dim h = (Height - AxisHeight) \ Math.Max(1, Lanes.Count)
        Return New Rectangle(0, i * h, Width, h)
    End Function

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        Dim g = e.Graphics
        g.Clear(BackColor)
        If Lanes.Count = 0 Then
            TextRenderer.DrawText(g, If(Message, ""), Font, ClientRectangle, Color.Gray,
                                  TextFormatFlags.HorizontalCenter Or TextFormatFlags.VerticalCenter)
            Return
        End If

        ' A/B clip region
        If HighlightStart >= 0 AndAlso HighlightLength > 0 Then
            Dim x1 = TimeToX(HighlightStart), x2 = TimeToX(HighlightStart + HighlightLength)
            Using b As New SolidBrush(Color.FromArgb(40, 255, 200, 0))
                g.FillRectangle(b, x1, 0, Math.Max(2, x2 - x1), Height - AxisHeight)
            End Using
        End If

        For i = 0 To Lanes.Count - 1
            DrawLane(g, Lanes(i), LaneRect(i))
        Next
        DrawAxis(g)

        ' cursor (where Play starts)
        Using p As New Pen(Color.FromArgb(160, 255, 255, 255)) With {.DashStyle = Drawing2D.DashStyle.Dash}
            Dim x = TimeToX(CursorTime)
            g.DrawLine(p, x, 0, x, Height - AxisHeight)
        End Using
        ' playhead
        If PlayLane >= 0 AndAlso PlayLane < Lanes.Count AndAlso PlayTime >= 0 Then
            Dim r = LaneRect(PlayLane)
            Dim x = TimeToX(PlayTime)
            Using p As New Pen(Color.OrangeRed, 2)
                g.DrawLine(p, x, r.Top, x, r.Bottom)
            End Using
        End If
    End Sub

    Private Sub DrawLane(g As Graphics, lane As Lane, r As Rectangle)
        Dim mid = r.Top + r.Height / 2.0F
        Dim half = r.Height / 2.0F - 4
        Using p As New Pen(Color.FromArgb(50, 255, 255, 255))
            g.DrawLine(p, 0, mid, r.Width, mid)
            g.DrawLine(p, 0, r.Bottom - 1, r.Width, r.Bottom - 1)
        End Using
        Dim bins = If(lane.Peaks Is Nothing, 0, lane.Peaks.Length \ 2)
        Dim laneWidth = CInt(TimeToX(lane.Duration))
        If bins > 0 AndAlso laneWidth > 0 Then
            Using p As New Pen(lane.Color)
                For x = 0 To laneWidth - 1
                    Dim a = CInt(CLng(x) * bins \ laneWidth)
                    Dim b = Math.Max(a + 1, CInt(CLng(x + 1) * bins \ laneWidth))
                    Dim lo = 0.0F, hi = 0.0F
                    For k = a To Math.Min(b, bins) - 1
                        lo = Math.Min(lo, lane.Peaks(2 * k))
                        hi = Math.Max(hi, lane.Peaks(2 * k + 1))
                    Next
                    g.DrawLine(p, x, mid - hi * half, x, mid - lo * half + 1)
                Next
            End Using
        End If
        TextRenderer.DrawText(g, lane.Title, Font, New Point(6, r.Top + 4), Color.White)
    End Sub

    Private Sub DrawAxis(g As Graphics)
        Dim d = MaxDuration
        If d <= 0 Then Return
        Dim steps = {1, 2, 5, 10, 15, 30, 60, 120, 300, 600}
        Dim stepSec = steps.FirstOrDefault(Function(s) d / s <= Math.Max(2, Width \ 90), 600)
        Dim y = Height - AxisHeight
        Using p As New Pen(Color.FromArgb(90, 255, 255, 255))
            For t = 0 To CInt(d) Step stepSec
                Dim x = TimeToX(t)
                g.DrawLine(p, x, y, x, y + 4)
                TextRenderer.DrawText(g, MainForm.FormatTime(t), Font, New Point(CInt(x) + 2, y + 3), Color.Gray)
            Next
        End Using
    End Sub

    Protected Overrides Sub OnMouseDown(e As MouseEventArgs)
        MyBase.OnMouseDown(e)
        If e.Button <> MouseButtons.Left OrElse Lanes.Count = 0 OrElse e.Y >= Height - AxisHeight Then Return
        Dim lane = Math.Min(Lanes.Count - 1, e.Y \ Math.Max(1, (Height - AxisHeight) \ Lanes.Count))
        Dim t = Math.Clamp(e.X / CDbl(Math.Max(1, Width - 1)) * MaxDuration, 0, Lanes(lane).Duration)
        RaiseEvent SeekRequested(lane, t)
    End Sub

End Class
