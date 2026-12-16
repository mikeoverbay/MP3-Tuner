' Playback through NAudio: a single file, or two same-length clips with instant A/B switching.
' Everything played goes through the live equalizer and a "tap" that feeds the spectrum view.

Imports NAudio.CoreAudioApi
Imports NAudio.Wave

Public Class Player
    Implements IDisposable

    Private Class Session
        Public Output As IWavePlayer
        Public ReadOnly Readers As New List(Of AudioFileReader)
        Public AB As ABSampleProvider
        Public Tap As TapSampleProvider
        Public SongOffset As Double      ' song time where playback started
        Public LaneFile As String        ' which song/file the playhead belongs to (Nothing for tone test)

        Public Sub Dispose()
            Output?.Dispose()
            For Each r In Readers
                r.Dispose()
            Next
        End Sub
    End Class

    Private ReadOnly eq As EqualizerSettings
    Private current As Session
    Private ReadOnly stopping As New List(Of Session)

    ''' <summary>Raised (on the UI thread) when playback reaches the end by itself.</summary>
    Public Event Finished As EventHandler

    Public Sub New(eq As EqualizerSettings)
        Me.eq = eq
    End Sub

    ''' <summary>Output device ID (from ListOutputDevices), or Nothing for the Windows default device.</summary>
    Public Property DeviceId As String

    ''' <summary>Active playback devices: (ID, full name).</summary>
    Public Shared Function ListOutputDevices() As List(Of (Id As String, Name As String))
        Dim list As New List(Of (Id As String, Name As String))
        Try
            Using enumerator As New MMDeviceEnumerator()
                For Each d In enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
                    list.Add((d.ID, d.FriendlyName))
                Next
            End Using
        Catch ex As Exception When TypeOf ex Is Runtime.InteropServices.COMException OrElse TypeOf ex Is InvalidOperationException
            ' no audio service / devices: the list just stays empty
        End Try
        Return list
    End Function

    ''' <summary>
    ''' Windows default -> WaveOutEvent on the "wave mapper", which follows whatever Windows is set to.
    ''' A chosen device -> WASAPI shared mode on that device (falls back to the default if it's gone).
    ''' </summary>
    Private Function CreateOutput() As IWavePlayer
        If Not String.IsNullOrEmpty(DeviceId) Then
            Try
                Using enumerator As New MMDeviceEnumerator()
                    Dim device = enumerator.GetDevice(DeviceId)
                    If device.State = DeviceState.Active Then
                        Return New WasapiOut(device, AudioClientShareMode.Shared, True, 120)
                    End If
                End Using
            Catch ex As Exception When TypeOf ex Is Runtime.InteropServices.COMException OrElse TypeOf ex Is ArgumentException
                ' device unplugged or unavailable: use the default instead
            End Try
        End If
        Return New WaveOutEvent With {.DesiredLatency = 150, .DeviceNumber = -1}
    End Function

    Public ReadOnly Property IsPlaying As Boolean
        Get
            Return current IsNot Nothing AndAlso current.Output.PlaybackState = PlaybackState.Playing
        End Get
    End Property

    Public ReadOnly Property IsAB As Boolean
        Get
            Return current?.AB IsNot Nothing
        End Get
    End Property

    ''' <summary>The file whose waveform lane the playhead should follow.</summary>
    Public ReadOnly Property LaneFile As String
        Get
            Return current?.LaneFile
        End Get
    End Property

    Public Property UseB As Boolean
        Get
            Return current?.AB IsNot Nothing AndAlso current.AB.UseB
        End Get
        Set(value As Boolean)
            If current?.AB IsNot Nothing Then current.AB.UseB = value
        End Set
    End Property

    ''' <summary>Seconds into the song (for A/B clips: clip start + elapsed). -1 when stopped.</summary>
    Public ReadOnly Property Position As Double
        Get
            If current Is Nothing Then Return -1
            Dim pos = TryCast(current.Output, IWavePosition)
            If pos Is Nothing Then Return current.SongOffset
            Return current.SongOffset + pos.GetPosition() / CDbl(pos.OutputWaveFormat.AverageBytesPerSecond)
        End Get
    End Property

    Public ReadOnly Property SampleRate As Integer
        Get
            Return If(current?.Tap?.WaveFormat.SampleRate, 44100)
        End Get
    End Property

    Public Sub PlayFile(path As String, startSec As Double)
        StopPlayback()
        Dim s As New Session With {.LaneFile = path}
        Try
            Dim r As New AudioFileReader(path)
            s.Readers.Add(r)
            startSec = Math.Clamp(startSec, 0, Math.Max(0, r.TotalTime.TotalSeconds - 0.05))
            r.CurrentTime = TimeSpan.FromSeconds(startSec)
            s.SongOffset = startSec
            Start(s, r)
        Catch
            s.Dispose()
            Throw
        End Try
    End Sub

    Public Sub PlayAB(fileA As String, fileB As String, clipStartInSong As Double, laneFile As String, useB As Boolean)
        StopPlayback()
        Dim s As New Session With {.LaneFile = laneFile, .SongOffset = clipStartInSong}
        Try
            Dim ra As New AudioFileReader(fileA), rb As New AudioFileReader(fileB)
            s.Readers.Add(ra)
            s.Readers.Add(rb)
            s.AB = New ABSampleProvider(ra, rb) With {.UseB = useB}
            Start(s, s.AB)
        Catch
            s.Dispose()
            Throw
        End Try
    End Sub

    Private Sub Start(s As Session, source As ISampleProvider)
        s.Tap = New TapSampleProvider(New EqualizerSampleProvider(source, eq))
        s.Output = CreateOutput()
        AddHandler s.Output.PlaybackStopped, AddressOf OnPlaybackStopped
        s.Output.Init(s.Tap)
        current = s
        s.Output.Play()
    End Sub

    Public Sub StopPlayback()
        If current Is Nothing Then Return
        Dim s = current
        current = Nothing
        stopping.Add(s)          ' disposed once its playback thread has really stopped
        s.Output.Stop()
    End Sub

    ''' <summary>Why playback last stopped by itself, if it was an error (shown in the status bar).</summary>
    Public Property LastError As Exception

    Private Sub OnPlaybackStopped(sender As Object, e As StoppedEventArgs)
        If e.Exception IsNot Nothing Then LastError = e.Exception
        Dim old = stopping.FirstOrDefault(Function(x) x.Output Is sender)
        If old IsNot Nothing Then
            stopping.Remove(old)
            old.Dispose()
            Return
        End If
        If current IsNot Nothing AndAlso current.Output Is sender Then
            current.Dispose()
            current = Nothing
            RaiseEvent Finished(Me, EventArgs.Empty)
        End If
    End Sub

    ''' <summary>The most recent mono samples heard (for the spectrum), or Nothing.</summary>
    Public Function RecentSamples(count As Integer) As Single()
        If current Is Nothing OrElse Not IsPlaying Then Return Nothing
        Return current.Tap.Snapshot(count)
    End Function

    Public Sub Dispose() Implements IDisposable.Dispose
        StopPlayback()
        For Each s In stopping
            s.Dispose()
        Next
        stopping.Clear()
    End Sub

End Class

''' <summary>Reads two clips in lockstep and outputs one of them, so A/B switching is instant and in sync.</summary>
Public Class ABSampleProvider
    Implements ISampleProvider

    Private ReadOnly a As ISampleProvider, b As ISampleProvider
    Private scratch As Single() = Array.Empty(Of Single)()
    Public Property UseB As Boolean

    Public Sub New(a As ISampleProvider, b As ISampleProvider)
        If a.WaveFormat.SampleRate <> b.WaveFormat.SampleRate OrElse a.WaveFormat.Channels <> b.WaveFormat.Channels Then
            Throw New ArgumentException("A and B clips must have the same format.")
        End If
        Me.a = a
        Me.b = b
    End Sub

    Public ReadOnly Property WaveFormat As WaveFormat Implements ISampleProvider.WaveFormat
        Get
            Return a.WaveFormat
        End Get
    End Property

    Public Function Read(buffer As Single(), offset As Integer, count As Integer) As Integer Implements ISampleProvider.Read
        If scratch.Length < count Then scratch = New Single(count - 1) {}
        Dim na = ReadFull(a, buffer, offset, count)
        Dim nb = ReadFull(b, scratch, 0, count)
        Dim n = Math.Max(na, nb)
        ' Plain loops on purpose: NAudio may pass a byte buffer viewed as floats (WaveBuffer),
        ' which Array.Copy / Array.Clear reject at run time.
        If UseB Then
            For i = 0 To n - 1
                buffer(offset + i) = If(i < nb, scratch(i), 0.0F)
            Next
        Else
            For i = na To n - 1
                buffer(offset + i) = 0.0F
            Next
        End If
        Return n
    End Function

    Private Shared Function ReadFull(src As ISampleProvider, buf As Single(), offset As Integer, count As Integer) As Integer
        Dim total = 0
        While total < count
            Dim got = src.Read(buf, offset + total, count - total)
            If got = 0 Then Exit While
            total += got
        End While
        Return total
    End Function

End Class

''' <summary>Passes audio through unchanged and keeps the latest mono samples for the spectrum view.</summary>
Public Class TapSampleProvider
    Implements ISampleProvider

    Private Const RingSize = 16384
    Private ReadOnly source As ISampleProvider
    Private ReadOnly ring(RingSize - 1) As Single
    Private writePos As Integer
    Private ReadOnly gate As New Object()

    Public Sub New(source As ISampleProvider)
        Me.source = source
    End Sub

    Public ReadOnly Property WaveFormat As WaveFormat Implements ISampleProvider.WaveFormat
        Get
            Return source.WaveFormat
        End Get
    End Property

    Public Function Read(buffer As Single(), offset As Integer, count As Integer) As Integer Implements ISampleProvider.Read
        Dim n = source.Read(buffer, offset, count)
        Dim ch = source.WaveFormat.Channels
        SyncLock gate
            For i = 0 To n - ch Step ch
                Dim sum = 0.0F
                For c = 0 To ch - 1
                    sum += buffer(offset + i + c)
                Next
                ring(writePos) = sum / ch
                writePos = (writePos + 1) Mod RingSize
            Next
        End SyncLock
        Return n
    End Function

    Public Function Snapshot(count As Integer) As Single()
        count = Math.Min(count, RingSize)
        Dim result(count - 1) As Single
        SyncLock gate
            Dim start = (writePos - count + RingSize) Mod RingSize
            For i = 0 To count - 1
                result(i) = ring((start + i) Mod RingSize)
            Next
        End SyncLock
        Return result
    End Function

End Class
